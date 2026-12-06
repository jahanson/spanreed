using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spanreed.Core.Wow;

namespace Spanreed.Core.Updates;

/// <summary>
/// Fetches addon releases into a local cache and copies them into installs. Only installs that already have
/// the addon are updated; installing it into a new game folder stays the user's choice.
/// </summary>
public static class AddonUpdater
{
    private const string ManifestName = "contents.sha256.json";

    // The addon is a few Lua files. These bound what an archive may unpack to, counted from the bytes
    // actually written rather than the sizes the ZIP headers claim.
    internal const long MaxExtractedBytes = 64L * 1024 * 1024;
    internal const int MaxEntries = 4096;

    /// <summary>
    /// Downloads and checks an addon release once, into a cache folder keyed by its version and zip SHA-256, and
    /// returns that folder. The zip must hold only the Spanreed folder, with a TOC of the release's version.
    /// A published folder is never replaced while it checks out, so a caller can copy from it safely.
    /// </summary>
    public static async Task<string> FetchAsync(ReleaseFeed feed, ReleaseInfo release, string cacheRoot, CancellationToken ct = default)
    {
        if (release.Product != ReleaseProduct.Addon) throw new ArgumentException("Not an addon release.", nameof(release));
        var asset = release.Payload ?? throw new InvalidOperationException($"{release.Tag} has no addon payload.");
        var expected = await feed.ExpectedSha256Async(release, asset, ct).ConfigureAwait(false);
        if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)) throw new InvalidDataException($"Invalid SHA-256 for {asset.Name}.");
        expected = expected.ToLowerInvariant();
        // Old builds can keep using their size-only cache. A replacement asset at the same version
        // also gets its own folder, so the previous release can still be copied by another caller.
        var folder = Path.Combine(cacheRoot, $"addon-v2-{release.Version}-{expected}");
        if (FindOrPublish(folder, release.Version) is { } existing) return existing;

        Directory.CreateDirectory(cacheRoot);
        var stage = Path.Combine(cacheRoot, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var zip = Path.Combine(stage, "addon.zip");
            await feed.DownloadAssetAsync(release, asset with { Sha256 = expected }, zip, ct).ConfigureAwait(false);
            var payload = Path.Combine(stage, "payload");
            // Hash and extract through the same handle, including if the staging file changed after download.
            using (var archive = File.OpenRead(zip))
            {
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(archive, ct).ConfigureAwait(false)) != expected)
                    throw new InvalidDataException($"Checksum mismatch for staged {asset.Name}.");
                archive.Position = 0;
                await ExtractBoundedAsync(archive, payload, ct).ConfigureAwait(false);
            }
            var entries = Directory.EnumerateFileSystemEntries(payload).Select(Path.GetFileName).ToList();
            if (entries.Count != 1 || !string.Equals(entries[0], AddonFiles.AddonName, StringComparison.Ordinal))
                throw new InvalidOperationException($"{release.Tag}'s zip must hold only the {AddonFiles.AddonName} folder.");
            var stagedAddon = Path.Combine(payload, AddonFiles.AddonName);
            var inventory = Inventory(stagedAddon) ?? throw new InvalidDataException($"The addon in {release.Tag} contains a redirected path.");
            var found = TocVersion(stagedAddon);
            if (found != release.Version)
                throw new InvalidOperationException($"{release.Tag}'s TOC says {found?.ToString() ?? "nothing"}, not {release.Version}.");
            File.WriteAllBytes(Path.Combine(payload, ManifestName), inventory);
            return FindOrPublish(folder, release.Version, payload)!;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    /// <summary>
    /// Unpacks a zip into <paramref name="destination"/> like ZipFile.ExtractToDirectory, but refuses an archive
    /// with more than <see cref="MaxEntries"/> entries or more than <see cref="MaxExtractedBytes"/> of content,
    /// so a small archive cannot fill the drive. Entries outside the destination are refused too.
    /// </summary>
    internal static async Task ExtractBoundedAsync(Stream zip, string destination, CancellationToken ct)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"The addon archive has more than {MaxEntries} entries.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        long budget = MaxExtractedBytes;
        var buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!path.StartsWith(root, StringComparison.Ordinal))
                throw new InvalidDataException($"Addon archive entry leaves the folder: {entry.FullName}.");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var source = entry.Open();
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                budget -= read;
                if (budget < 0) throw new InvalidDataException($"The addon archive unpacks to more than {MaxExtractedBytes / (1024 * 1024)} MiB.");
                await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
        }
    }

    // Hold the lock only during local validation and publication. A fetch that lost the race returns
    // the winner's folder untouched, including when another Spanreed process published it.
    private static string? FindOrPublish(string folder, SemVersion version, string? payload = null)
    {
        var path = Path.GetFullPath(folder);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        var lockName = "Spanreed.AddonCache." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        using var mutex = new Mutex(false, lockName, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* We own the lock and will inspect the actual cache below. */ }
        try
        {
            var addon = Path.Combine(folder, AddonFiles.AddonName);
            var cached = new DirectoryInfo(folder);
            var manifest = new FileInfo(Path.Combine(folder, ManifestName));
            if (cached.Exists && !Redirected(cached) && manifest.Exists && !Redirected(manifest)
                && Inventory(addon) is { } actual && manifest.Length == actual.Length
                && File.ReadAllBytes(manifest.FullName).AsSpan().SequenceEqual(actual) && TocVersion(addon) == version) return addon;
            if (payload is null) return null;
            if (cached.Exists || cached.LinkTarget is not null) cached.Delete(recursive: !Redirected(cached));
            Directory.Move(payload, folder);
            return addon;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    // Generate the same path-to-hash map from the checked download and from the cache. Stored paths
    // are never opened. JSON escapes file names and directory separators are stable across platforms.
    private static byte[]? Inventory(string addon)
    {
        var root = new DirectoryInfo(addon);
        if (!root.Exists || Redirected(root)) return null;
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        if (!WriteDirectory(root)) return null;
        writer.WriteEndObject();
        writer.Flush();
        return buffer.ToArray();

        bool WriteDirectory(DirectoryInfo directory)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (Redirected(entry)) return false;
                var relative = Path.GetRelativePath(root.FullName, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (entry is DirectoryInfo nested)
                {
                    writer.WriteNull(relative + "/");
                    if (!WriteDirectory(nested)) return false;
                }
                else
                {
                    using var file = File.OpenRead(entry.FullName);
                    writer.WriteString(relative, Convert.ToHexStringLower(SHA256.HashData(file)));
                }
            }
            return true;
        }
    }

    private static bool Redirected(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>True when the install has the addon and its version is older than <paramref name="available"/> (or unreadable).</summary>
    public static bool NeedsUpdate(WowInstall install, SemVersion available)
    {
        var status = AddonFiles.GetStatus(install);
        if (!status.Installed) return false;
        return !SemVersion.TryParse(status.Version, out var installed) || installed < available;
    }

    public static SemVersion? TocVersion(string addonFolder)
    {
        var toc = Path.Combine(addonFolder, AddonFiles.AddonName + ".toc");
        if (!File.Exists(toc)) return null;
        foreach (var line in File.ReadLines(toc))
        {
            if (line.StartsWith("## Version:", StringComparison.Ordinal) && SemVersion.TryParse(line["## Version:".Length..], out var version))
                return version;
        }
        return null;
    }
}
