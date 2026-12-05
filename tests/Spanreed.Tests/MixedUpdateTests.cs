using System.Text;
using System.Text.Json.Nodes;
using Spanreed.Core.Sync;
using Spanreed.Core.Updates;
using Spanreed.Core.Wow;

internal static class MixedUpdateTests
{
    private enum Failure { Copy, Checksum, ReadToc, StalledBody }

    internal static async Task RunAsync(Action<string, bool> check, ReleaseHandler fixtures, ReleaseInfo app, ReleaseInfo addon)
    {
        const string listing = "https://api.github.com/repos/jahanson/spanreed/releases?per_page=100&page=1";
        var all = JsonNode.Parse(fixtures.Files[listing])!.AsArray();
        foreach (var failure in Enum.GetValues<Failure>())
        {
            if (failure == Failure.ReadToc && !OperatingSystem.IsWindows()) continue;
            using var handler = new ReleaseHandler();
            foreach (var file in fixtures.Files) handler.Files.Add(file.Key, file.Value);
            var addonEntry = all.Single(r => (string?)r!["tag_name"] == addon.Tag)!.DeepClone();
            if (failure == Failure.Checksum) addonEntry["assets"]![0]!["digest"] = "sha256:" + new string('0', 64);
            var appEntry = all.Single(r => (string?)r!["tag_name"] == app.Tag)!.DeepClone();
            handler.Files[listing] = Encoding.UTF8.GetBytes(new JsonArray(appEntry, addonEntry).ToJsonString());
            using var http = new HttpClient(handler);
            if (failure == Failure.StalledBody)
            {
                http.Timeout = TimeSpan.FromSeconds(1);
                handler.ContentFor = url => url == addon.Payload!.Url.AbsoluteUri ? new StreamContent(new StalledStream()) : null;
            }
            var temp = Directory.CreateTempSubdirectory("spanreed-mixed-update-");
            try
            {
                var paths = new SpanreedPaths(Path.Combine(temp.FullName, "state"));
                using var engine = new SyncEngine(paths);
                var checkUpdates = new UpdateCheck(new ReleaseFeed(http), engine, Path.Combine(paths.Root, "updates"));
                var first = CreateOldAddon(temp, "first");
                var second = CreateOldAddon(temp, "second");
                // A directory at the file destination forces a real copy failure on Windows and Unix.
                var addonFolder = Path.Combine(first.AddOnsPath, "Spanreed");
                var blockedFile = Path.Combine(addonFolder, "Spanreed.lua");
                if (failure == Failure.Copy) Directory.CreateDirectory(blockedFile);
                var layout = new AppInstallLayout(temp.CreateSubdirectory("programs").FullName, SemVersion.Parse("0.0.1"));
                var launcher = Path.Combine(Directory.CreateDirectory(Path.Combine(layout.Root, "bin")).FullName, "spanreed.cmd");
                File.WriteAllText(launcher, "old launcher");

                UpdateCheckResult result;
                using (var tocLock = failure == Failure.ReadToc
                    ? File.Open(Path.Combine(addonFolder, "Spanreed.toc"), FileMode.Open, FileAccess.Read, FileShare.None) : null)
                    result = await checkUpdates.RunAsync([first, second], layout, layout.Current, _ => AppUpdater.ExpectedPublisher, manual: false);
                var ready = layout.VersionDirectory(app.Version);
                check($"mixed update: addon {failure} failure preserves the installed app and restart action",
                    File.Exists(Path.Combine(ready, "Spanreed.exe")) && result.RestartFolder == ready
                    && File.ReadAllText(launcher).Contains($@"v{app.Version}\Spanreed.exe", StringComparison.Ordinal));
                if (failure is Failure.Checksum or Failure.StalledBody)
                {
                    var message = failure == Failure.Checksum ? "Checksum mismatch" : "timed out";
                    check($"mixed update: {failure} is reported once, cleans up the download and leaves both folders ready to retry",
                        result.Errors is [var error] && error.Contains(message, StringComparison.Ordinal)
                        && result.UpdatedInstalls.Count == 0 && AddonUpdater.NeedsUpdate(first, addon.Version) && AddonUpdater.NeedsUpdate(second, addon.Version)
                        && !Directory.EnumerateFileSystemEntries(Path.Combine(paths.Root, "updates")).Any());
                }
                else
                {
                    check("mixed update: the failed folder is identified and the next folder is updated",
                        result.Errors is [var error] && error.Contains(first.FlavorPath, StringComparison.Ordinal)
                        && result.UpdatedInstalls.SequenceEqual([second]) && AddonFiles.GetStatus(second).Version == addon.Version.ToString());
                    if (failure == Failure.Copy) Directory.Delete(blockedFile);
                    var retry = await checkUpdates.RunAsync([first, second], layout, layout.Current, _ => AppUpdater.ExpectedPublisher, manual: true);
                    check("mixed update: fixing the folder lets a manual check complete the addon and offer the already-installed app",
                        retry.Errors.Count == 0 && retry.UpdatedInstalls.SequenceEqual([first]) && File.Exists(blockedFile) && retry.RestartFolder == ready);
                }
            }
            finally { temp.Delete(recursive: true); }
        }
    }

    private sealed class StalledStream : MemoryStream
    {
        private bool _sentFirstByte;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentFirstByte)
            {
                _sentFirstByte = true;
                buffer.Span[0] = 1;
                return 1;
            }
            // Bound the regression test even if the updater stops forwarding its deadline.
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            throw new IOException("The test stream reached its safety timeout.");
        }
    }

    private static WowInstall CreateOldAddon(DirectoryInfo root, string name)
    {
        var install = new WowInstall(Path.Combine(root.FullName, name), "_forever_", "1.60.1.71309");
        var folder = Directory.CreateDirectory(Path.Combine(install.AddOnsPath, "Spanreed"));
        File.WriteAllText(Path.Combine(folder.FullName, "Spanreed.toc"), "## Version: 0.0.1\n");
        return install;
    }
}
