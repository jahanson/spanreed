using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Spanreed.Core.Wow;

namespace Spanreed.Core.Updates;

/// <summary>
/// Fetches addon releases into a local cache and copies them into installs. Only installs that already have
/// the addon are updated; installing it into a new game folder stays the user's choice.
/// </summary>
public static class AddonUpdater
{
    /// <summary>
    /// Downloads and checks an addon release once, into <c>cacheRoot\addon-&lt;version&gt;\Spanreed</c>, and
    /// returns that folder. The zip must hold only the Spanreed folder, with a TOC of the release's version.
    /// A published folder is never replaced while it checks out, so a caller can copy from it safely.
    /// </summary>
    public static async Task<string> FetchAsync(ReleaseFeed feed, ReleaseInfo release, string cacheRoot, CancellationToken ct = default)
    {
        if (release.Product != ReleaseProduct.Addon) throw new ArgumentException("Not an addon release.", nameof(release));
        var folder = Path.Combine(cacheRoot, "addon-" + release.Version);
        if (FindOrPublish(folder, release.Version) is { } existing) return existing;

        Directory.CreateDirectory(cacheRoot);
        var stage = Path.Combine(cacheRoot, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var zip = Path.Combine(stage, "addon.zip");
            await feed.DownloadPayloadAsync(release, zip, ct).ConfigureAwait(false);
            var payload = Path.Combine(stage, "payload");
            // ExtractToDirectory refuses entries that would land outside the folder.
            ZipFile.ExtractToDirectory(zip, payload);
            var entries = Directory.EnumerateFileSystemEntries(payload).Select(Path.GetFileName).ToList();
            if (entries.Count != 1 || !string.Equals(entries[0], AddonFiles.AddonName, StringComparison.Ordinal))
                throw new InvalidOperationException($"{release.Tag}'s zip must hold only the {AddonFiles.AddonName} folder.");
            var stagedAddon = Path.Combine(payload, AddonFiles.AddonName);
            var found = TocVersion(stagedAddon);
            if (found != release.Version)
                throw new InvalidOperationException($"{release.Tag}'s TOC says {found?.ToString() ?? "nothing"}, not {release.Version}.");
            File.WriteAllText(Path.Combine(payload, "contents.txt"), Inventory(stagedAddon));
            return FindOrPublish(folder, release.Version, payload)!;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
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
            var manifest = Path.Combine(folder, "contents.txt");
            if (File.Exists(manifest) && TocVersion(addon) == version && File.ReadAllText(manifest) == Inventory(addon))
                return addon;
            if (payload is null) return null;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(payload, folder);
            return addon;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    // Record the files from the verified zip outside the addon, so a matching TOC alone cannot
    // conceal a missing or truncated cached file. File sizes keep the cache-hit check inexpensive.
    private static string Inventory(string addon) =>
        string.Join('\n', new DirectoryInfo(addon).EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(file => file.FullName, StringComparer.Ordinal)
            .Select(file => FormattableString.Invariant($"{file.Length} {Path.GetRelativePath(addon, file.FullName)}")));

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
