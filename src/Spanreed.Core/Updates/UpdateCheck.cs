using System.Text.Json;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

namespace Spanreed.Core.Updates;

public sealed record UpdateCheckResult(IReadOnlyList<WowInstall> UpdatedInstalls, IReadOnlyList<string> Notes,
    IReadOnlyList<string> Errors, string? RestartFolder);

/// <summary>Checks both products from one release listing, preserving each install's outcome.</summary>
public sealed class UpdateCheck(ReleaseFeed feed, SyncEngine engine, string cacheRoot)
{
    public static bool IsUpdateFailure(Exception ex) => ex is HttpRequestException or IOException or UnauthorizedAccessException
        or InvalidOperationException or InvalidDataException or TaskCanceledException or JsonException;

    public async Task<UpdateCheckResult> RunAsync(IReadOnlyList<WowInstall> installs, AppInstallLayout? layout,
        SemVersion running, Func<string, string?> publisherOf, bool manual)
    {
        var releases = await feed.ListAsync().ConfigureAwait(false);
        var notes = new List<string>();
        var errors = new List<string>();
        var updated = new List<WowInstall>();
        if (ReleaseFeed.Latest(releases, ReleaseProduct.Addon) is { } addon)
        {
            try
            {
                await UpdateAddonAsync(addon, installs, updated, errors).ConfigureAwait(false);
                if (updated.Count > 0)
                    notes.Add($"Addon {addon.Version} installed in {updated.Count} game folder{(updated.Count == 1 ? "" : "s")}; /reload in game to load it.");
            }
            catch (Exception ex) when (IsUpdateFailure(ex))
            {
                errors.Add($"Addon {addon.Version}: {ex.Message}");
            }
        }

        string? readyFolder = null;
        if (ReleaseFeed.Latest(releases, ReleaseProduct.App) is { } app)
        {
            try
            {
                if (layout is not null)
                    app = await feed.ResolvePayloadDigestAsync(app).ConfigureAwait(false);
                if (app.Version > running && layout is null)
                {
                    notes.Add($"Spanreed {app.Version} is out ({app.Page}). This copy wasn't installed by Install-Spanreed.ps1, so it can't update itself.");
                }
                else if (layout is not null && layout.NewestInstalled(app) is { } newest && newest >= app.Version)
                {
                    if (newest > running)
                    {
                        readyFolder = layout.VersionDirectory(newest);
                        if (manual || errors.Count > 0 || notes.Count > 0)
                            notes.Add($"Spanreed {newest} is installed and starts the next time you open Spanreed.");
                    }
                    // The version directory may have been committed before a locked launcher could be replaced.
                    AppUpdater.ReconcileLauncher(layout);
                }
                else if (layout is not null && app.Version >= running)
                {
                    var installed = await AppUpdater.InstallAsync(feed, app, layout, publisherOf).ConfigureAwait(false);
                    if (app.Version > running)
                    {
                        readyFolder = installed;
                        notes.Add($"Spanreed {app.Version} is installed and starts the next time you open Spanreed.");
                    }
                    else
                    {
                        notes.Add($"Verified the installed files for Spanreed {app.Version} against the release.");
                    }
                }
            }
            catch (Exception ex) when (IsUpdateFailure(ex))
            {
                errors.Add($"Spanreed {app.Version}: {ex.Message}");
            }
        }
        return new UpdateCheckResult(updated, notes, errors, readyFolder);
    }

    private async Task UpdateAddonAsync(ReleaseInfo addon, IReadOnlyList<WowInstall> installs, List<WowInstall> updated, List<string> errors)
    {
        var targets = new List<WowInstall>();
        foreach (var install in installs)
        {
            try
            {
                if (AddonUpdater.NeedsUpdate(install, addon.Version)) targets.Add(install);
            }
            catch (Exception ex) when (IsUpdateFailure(ex))
            {
                errors.Add($"Addon in {install.FlavorPath}: {ex.Message}");
            }
        }
        if (targets.Count == 0) return;

        var folder = await AddonUpdater.FetchAsync(feed, addon, cacheRoot).ConfigureAwait(false);
        foreach (var install in targets)
        {
            try
            {
                // Eligibility was checked before the download; another Spanreed process may have installed a
                // newer addon since, so check again under the install lock and never replace it with an older one.
                if (await engine.InstallAddonAsync(install, folder, () => AddonUpdater.NeedsUpdate(install, addon.Version)).ConfigureAwait(false))
                    updated.Add(install);
            }
            catch (Exception ex) when (IsUpdateFailure(ex))
            {
                errors.Add($"Addon in {install.FlavorPath}: {ex.Message}");
            }
        }
    }
}
