using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Spanreed.Core.Updates;

/// <summary>
/// Where Install-Spanreed.ps1 put the app: one folder per version, InstallRoot\v&lt;version&gt;, beside
/// InstallRoot\bin\spanreed.cmd. Only an app running from such a folder updates itself.
/// </summary>
public sealed record AppInstallLayout(string Root, SemVersion Current)
{
    public static AppInstallLayout? Detect(string appDirectory)
    {
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
        var name = Path.GetFileName(dir);
        var root = Path.GetDirectoryName(dir);
        if (root is null || !name.StartsWith('v') || !SemVersion.TryParse(name[1..], out var version)
            || !File.Exists(Path.Combine(root, "bin", "spanreed.cmd"))) return null;
        return new AppInstallLayout(root, version);
    }

    public string VersionDirectory(SemVersion version) => Path.Combine(Root, "v" + version);

    /// <summary>The newest version folder that holds Spanreed.exe, prereleases included.</summary>
    public SemVersion? NewestInstalled()
    {
        SemVersion? newest = null;
        foreach (var dir in Directory.EnumerateDirectories(Root, "v*"))
        {
            if (SemVersion.TryParse(Path.GetFileName(dir)[1..], out var v) && File.Exists(Path.Combine(dir, "Spanreed.exe"))
                && (newest is null || v > newest.Value))
                newest = v;
        }
        return newest;
    }
}

public static partial class AppUpdater
{
    public const string ExpectedPublisher = "Joseph Hanson";
    public const string InstallerName = "Install-Spanreed.ps1";
    private static readonly string[] SignedFiles = ["Spanreed.exe", "Spanreed.dll", "Spanreed.Core.dll"];

    /// <summary>
    /// Installs an app release beside the running one. The release's signed Install-Spanreed.ps1 carries the
    /// app zip's SHA-256, stamped before signing, so its signature covers every file in the zip, not only the
    /// signed binaries. Steps: download the zip and the installer, check the installer is signed by the
    /// expected publisher and names this version and this zip's hash, unpack into a staging folder, check
    /// Spanreed's own binaries are signed and report the release's version, then rename into
    /// InstallRoot\v&lt;version&gt; and point the spanreed command at it. An existing version folder is never
    /// overwritten.
    /// </summary>
    /// <param name="publisherOf">Returns a file's verified Authenticode publisher, or null when it isn't validly signed.</param>
    /// <returns>The new version's folder.</returns>
    public static async Task<string> InstallAsync(ReleaseFeed feed, ReleaseInfo release, AppInstallLayout layout,
        Func<string, string?> publisherOf, CancellationToken ct = default)
    {
        if (release.Product != ReleaseProduct.App) throw new ArgumentException("Not an app release.", nameof(release));
        var destination = layout.VersionDirectory(release.Version);
        if (File.Exists(Path.Combine(destination, "Spanreed.exe")))
        {
            WriteLauncher(layout.Root, release.Version);
            return destination;
        }
        if (Directory.Exists(destination)) throw new InvalidOperationException($"{destination} exists but holds no Spanreed.exe; remove it to update.");

        var stage = Path.Combine(layout.Root, ".update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var zip = Path.Combine(stage, "app.zip");
            await feed.DownloadPayloadAsync(release, zip, ct).ConfigureAwait(false);
            var installer = Path.Combine(stage, InstallerName);
            await feed.DownloadAssetAsync(release, release.Asset(InstallerName)
                ?? throw new InvalidOperationException($"{release.Tag} has no {InstallerName}, which vouches for the zip."), installer, ct).ConfigureAwait(false);
            var (stampedVersion, stampedSha256) = ReadSignedStamp(installer, release.Tag, publisherOf);
            if (!string.Equals(stampedVersion, release.Version.ToString(), StringComparison.Ordinal))
                throw new InvalidOperationException($"{InstallerName} in {release.Tag} is for version {stampedVersion ?? "none"}.");
            var payload = Path.Combine(stage, "payload");
            // Keep the same read handle from verifying the signed digest through extraction.
            using (var archive = File.OpenRead(zip))
            {
                var zipSha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(archive, ct).ConfigureAwait(false));
                if (!string.Equals(stampedSha256, zipSha256, StringComparison.Ordinal))
                    throw new InvalidOperationException($"The app zip in {release.Tag} is not the one its signed {InstallerName} names.");
                archive.Position = 0;
                ZipFile.ExtractToDirectory(archive, payload);
            }
            foreach (var name in SignedFiles)
            {
                var publisher = publisherOf(Path.Combine(payload, name));
                if (!string.Equals(publisher, ExpectedPublisher, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{name} in {release.Tag} is not signed by {ExpectedPublisher} ({publisher ?? "no valid signature"}).");
            }
            var reported = FileVersionInfo.GetVersionInfo(Path.Combine(payload, "Spanreed.dll")).ProductVersion?.Split('+')[0];
            if (!string.Equals(reported, release.Version.ToString(), StringComparison.Ordinal))
                throw new InvalidOperationException($"Spanreed.dll in {release.Tag} reports {reported ?? "no version"}.");
            Directory.Move(payload, destination);
            WriteLauncher(layout.Root, release.Version);
            return destination;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static (string? Version, string? Sha256) ReadSignedStamp(string installer, string tag, Func<string, string?> publisherOf)
    {
        // WinVerifyTrust opens the path separately. Deny writes and replacement while verifying and reading it.
        using var script = File.OpenRead(installer);
        if (script.Length > 256 * 1024) throw new InvalidDataException($"{InstallerName} is larger than expected.");
        var publisher = publisherOf(installer);
        if (!string.Equals(publisher, ExpectedPublisher, StringComparison.Ordinal))
            throw new InvalidOperationException($"{InstallerName} in {tag} is not signed by {ExpectedPublisher} ({publisher ?? "no valid signature"}).");
        using var reader = new StreamReader(script, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
        var text = reader.ReadToEnd();
        if (text.Any(c => (c < ' ' && c is not ('\r' or '\n' or '\t')) || c > '~'))
            throw new InvalidDataException($"{InstallerName} must be an ASCII PowerShell script.");
        var marker = text.IndexOf("# SIG # Begin signature block", StringComparison.Ordinal);
        if (marker < 0) throw new InvalidDataException($"{InstallerName} has no PowerShell signature block.");
        return ReadStamp(text[..marker]);
    }

    /// <summary>The version and zip SHA-256 the release workflow stamped into the script body, each only when it appears exactly once.</summary>
    internal static (string? Version, string? Sha256) ReadStamp(string installer)
    {
        var versions = StampedVersion().Matches(installer);
        var hashes = StampedSha256().Matches(installer);
        return (versions.Count == 1 ? versions[0].Groups[1].Value : null, hashes.Count == 1 ? hashes[0].Groups[1].Value : null);
    }

    [GeneratedRegex(@"^\$releaseVersion = '([^'\r\n]+)'\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StampedVersion();

    [GeneratedRegex(@"^\$zipSha256 = '([0-9a-f]{64})'\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StampedSha256();

    /// <summary>Points InstallRoot\bin\spanreed.cmd at a version, as the installer writes it, if the installer made one.</summary>
    public static void WriteLauncher(string root, SemVersion version)
    {
        var bin = Path.Combine(root, "bin");
        var command = Path.Combine(bin, "spanreed.cmd");
        if (!File.Exists(command)) return;
        var folder = "v" + version;
        var start = $"start \"\" /D \"%~dp0..\\{folder}\" \"%~dp0..\\{folder}\\Spanreed.exe\" %*";
        // The installer and updater use different comments for the same launcher.
        if (File.ReadAllLines(command) is ["@echo off", var comment, var target]
            && comment.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) && target == start) return;
        var text = $"@echo off\r\nrem Written by Spanreed {version}'s updater. Starts that version and returns.\r\n{start}\r\n";
        var pending = Path.Combine(bin, ".spanreed-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(pending, text, Encoding.ASCII);
            File.Move(pending, command, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
