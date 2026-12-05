using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Spanreed.Core.Updates;

/// <summary>The local record of every regular file extracted from a publisher-verified app ZIP.</summary>
internal sealed class AppPackageInventory(SemVersion version, string zipDigest, Dictionary<string, string> hashes)
{
    internal const string FileName = ".spanreed-package.sha256";
    private const string Format = "Spanreed-Inventory-v1";
    private const int MaxReceiptBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    internal static async Task<AppPackageInventory> ExtractAsync(Stream verifiedZip, string folder, SemVersion version,
        string digest, CancellationToken ct)
    {
        using var archive = new ZipArchive(verifiedZip, ZipArchiveMode.Read, leaveOpen: true);
        Directory.CreateDirectory(folder);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        var paths = new PackagePaths();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            bool directory = entry.FullName.EndsWith('/');
            var relative = directory ? entry.FullName[..^1] : entry.FullName;
            var type = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 || (type != 0 && type != (directory ? 0x4000 : 0x8000)))
                throw new InvalidDataException($"Unsupported app package entry: {entry.FullName}.");
            paths.Add(relative, directory);
            // PackagePaths already refuses "..", rooted and drive paths; this second check keeps every
            // write inside the folder even if that validation changes.
            var path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(root, StringComparison.Ordinal))
                throw new InvalidDataException($"App package entry leaves the install folder: {entry.FullName}.");
            if (directory)
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var hasher = SHA256.Create();
            await using var source = entry.Open();
            using var checkedSource = new CryptoStream(source, hasher, CryptoStreamMode.Read, leaveOpen: true);
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            await checkedSource.CopyToAsync(target, ct).ConfigureAwait(false);
            hashes.Add(relative, Convert.ToHexStringLower(hasher.Hash!));
        }
        return new AppPackageInventory(version, digest, hashes);
    }

    internal void WriteNew(string folder)
    {
        var body = string.Concat(hashes.Select(entry => $"{entry.Value}  {entry.Key}\n").Order(StringComparer.Ordinal));
        var header = FormattableString.Invariant($"{Format}\t{version}\t{hashes.Count}\t{zipDigest}\t{BodyDigest(body)}\n");
        var bytes = Utf8.GetBytes(header + body);
        if (bytes.Length > MaxReceiptBytes) throw new InvalidDataException("The app package inventory is too large.");
        using var output = new FileStream(Path.Combine(folder, FileName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
    }

    internal static bool IsReady(string folder, SemVersion version, string? expectedZip = null)
    {
        try
        {
            RejectLink(folder);
            var path = Path.Combine(folder, FileName);
            RejectLink(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is 0 or > MaxReceiptBytes) return false;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            var inventory = Read(Utf8.GetString(bytes), version, expectedZip);
            return inventory.MissingFiles(folder).Count == 0 && AppInstallLayout.HasLaunchFiles(folder, version);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return false;
        }
    }

    private static AppPackageInventory Read(string text, SemVersion version, string? expectedZip)
    {
        var end = text.IndexOf('\n');
        if (end < 0 || !text.EndsWith('\n')) throw new InvalidDataException("Incomplete app package inventory.");
        var header = text[..end].Split('\t');
        var body = text[(end + 1)..];
        if (body.Length == 0 || header.Length != 5 || header[0] != Format || header[1] != version.ToString()
            || !int.TryParse(header[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= 0
            || count.ToString(CultureInfo.InvariantCulture) != header[2]
            || !IsDigest(header[3]) || (expectedZip is not null && expectedZip != header[3]) || header[4] != BodyDigest(body))
            throw new InvalidDataException("Invalid app package inventory header.");
        var paths = new PackagePaths();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in body[..^1].Split('\n'))
        {
            if (line.Length < 67 || line[64..66] != "  " || !IsDigest(line[..64]))
                throw new InvalidDataException("Invalid app package inventory record.");
            var relative = line[66..];
            paths.Add(relative, directory: false);
            hashes.Add(relative, line[..64]);
        }
        if (hashes.Count != count || !AppInstallLayout.IncludesLaunchFiles(hashes))
            throw new InvalidDataException("Incomplete app package inventory.");
        return new AppPackageInventory(version, header[3], hashes);
    }

    // Walk the physical tree without following links. Compare existing package bytes before a
    // repair writes anything; only unrelated personal text files can coexist with a verified app.
    internal List<string> MissingFiles(string folder, bool allowPersonalFiles = true)
    {
        RejectLink(folder);
        var remaining = new HashSet<string>(hashes.Keys, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", AllEntries))
            {
                var relative = Path.GetRelativePath(folder, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (!seen.Add(relative) || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Ambiguous or linked app installation path: {entry.FullName}.");
                if (relative.Equals(FileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (entry is not FileInfo || relative != FileName) throw new IOException($"Invalid inventory path: {entry.FullName}.");
                    continue;
                }
                if (entry is DirectoryInfo child)
                {
                    if (hashes.ContainsKey(relative)) throw new IOException($"A directory occupies a package file path: {entry.FullName}.");
                    pending.Push(child);
                    continue;
                }
                if (!hashes.TryGetValue(relative, out var expected))
                {
                    var ext = Path.GetExtension(relative);
                    if (allowPersonalFiles && (ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) || ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".log", StringComparison.OrdinalIgnoreCase))
                        && !hashes.Keys.Any(file => file.StartsWith(relative + "/", StringComparison.OrdinalIgnoreCase))) continue;
                    throw new IOException($"Unexpected file in the app installation: {entry.FullName}. Move it aside and retry.");
                }
                using var file = File.OpenRead(entry.FullName);
                if (Convert.ToHexStringLower(SHA256.HashData(file)) != expected)
                    throw new IOException($"{entry.FullName} differs from the verified release. Move the damaged version folder aside and retry.");
                remaining.Remove(relative);
            }
        }
        return [.. remaining];
    }

    private static string BodyDigest(string body) => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(body)));
    private static bool IsDigest(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitLower);
    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot verify a linked app installation path: {path}.");
    }

    private sealed class PackagePaths
    {
        private readonly Dictionary<string, (string Spelling, bool Directory)> _seen = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(string relative, bool directory)
        {
            var parts = relative.Split('/');
            if (parts[0].Equals(FileName, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Reserved app package path: {relative}.");
            string prefix = "";
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl)
                    || part.AsSpan().IndexOfAny("<>:\"\\|?*") >= 0 || IsDevice(part))
                    throw new InvalidDataException($"Invalid app package path: {relative}.");
                prefix = i == 0 ? part : prefix + "/" + part;
                bool isDirectory = i < parts.Length - 1 || directory;
                if (_seen.TryGetValue(prefix, out var seen) && (!isDirectory || !seen.Directory || seen.Spelling != prefix))
                    throw new InvalidDataException($"Conflicting app package paths: {relative}.");
                _seen[prefix] = (prefix, isDirectory);
            }
        }

        private static bool IsDevice(string part)
        {
            var name = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            return name is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$"
                || (name.Length == 4 && (name[..3] is "COM" or "LPT") && "123456789¹²³".Contains(name[3]));
        }
    }
}
