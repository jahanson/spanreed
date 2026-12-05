using System.Diagnostics;
using System.IO.Compression;
using System.Text;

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
        if (root is null || !name.StartsWith('v') || !SemVersion.TryParse(name[1..], out var version)) return null;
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

public static class AppUpdater
{
    public const string ExpectedPublisher = "Joseph Hanson";
    private static readonly string[] SignedFiles = ["Spanreed.exe", "Spanreed.dll", "Spanreed.Core.dll"];

    /// <summary>
    /// Installs an app release beside the running one, the way the installer does: download, check the
    /// SHA-256, unpack into a staging folder, check each of Spanreed's binaries is signed by the expected
    /// publisher and reports the release's version, then rename into InstallRoot\v&lt;version&gt; and point the
    /// spanreed command at it. An existing version folder is never overwritten.
    /// </summary>
    /// <param name="publisherOf">Returns a file's verified Authenticode publisher, or null when it isn't validly signed.</param>
    /// <returns>The new version's folder.</returns>
    public static async Task<string> InstallAsync(ReleaseFeed feed, ReleaseInfo release, AppInstallLayout layout,
        Func<string, string?> publisherOf, CancellationToken ct = default)
    {
        if (release.Product != ReleaseProduct.App) throw new ArgumentException("Not an app release.", nameof(release));
        var destination = layout.VersionDirectory(release.Version);
        if (File.Exists(Path.Combine(destination, "Spanreed.exe"))) return destination;
        if (Directory.Exists(destination)) throw new InvalidOperationException($"{destination} exists but holds no Spanreed.exe; remove it to update.");

        var stage = Path.Combine(layout.Root, ".update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var zip = Path.Combine(stage, "app.zip");
            await feed.DownloadPayloadAsync(release, zip, ct).ConfigureAwait(false);
            var payload = Path.Combine(stage, "payload");
            ZipFile.ExtractToDirectory(zip, payload);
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

    /// <summary>Points InstallRoot\bin\spanreed.cmd at a version, as the installer writes it, if the installer made one.</summary>
    public static void WriteLauncher(string root, SemVersion version)
    {
        var bin = Path.Combine(root, "bin");
        var command = Path.Combine(bin, "spanreed.cmd");
        if (!File.Exists(command)) return;
        var folder = "v" + version;
        var text = $"@echo off\r\nrem Written by Spanreed {version}'s updater. Starts that version and returns.\r\n"
            + $"start \"\" /D \"%~dp0..\\{folder}\" \"%~dp0..\\{folder}\\Spanreed.exe\" %*\r\n";
        var pending = Path.Combine(bin, ".spanreed-" + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(pending, text, Encoding.ASCII);
        File.Move(pending, command, overwrite: true);
    }
}
