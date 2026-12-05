using System.IO.Compression;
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
        var addon = Path.Combine(folder, AddonFiles.AddonName);
        if (TocVersion(addon) == release.Version) return addon;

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
            var found = TocVersion(Path.Combine(payload, AddonFiles.AddonName));
            if (found != release.Version)
                throw new InvalidOperationException($"{release.Tag}'s TOC says {found?.ToString() ?? "nothing"}, not {release.Version}.");
            // Another fetch of this version may have published it meanwhile, and its caller may be copying
            // from it: reuse a checked folder, and only clear one that fails the check.
            if (TocVersion(addon) == release.Version) return addon;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            try
            {
                Directory.Move(payload, folder);
            }
            catch (IOException) when (TocVersion(addon) == release.Version)
            {
                // Lost the race to publish; the other fetch's folder is just as good.
            }
            return addon;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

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
