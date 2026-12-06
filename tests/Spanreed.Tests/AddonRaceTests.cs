using System.Text;
using System.Text.Json.Nodes;
using Spanreed.Core;
using Spanreed.Core.Sync;
using Spanreed.Core.Updates;
using Spanreed.Core.Wow;

internal static class AddonRaceTests
{
    // Another Spanreed process installs a newer addon while this one is still downloading an older release.
    // The older release was eligible when the check began, but it must not replace the newer addon.
    internal static async Task RunAsync(Action<string, bool> check, ReleaseHandler fixtures, ReleaseInfo addon)
    {
        const string listing = "https://api.github.com/repos/jahanson/spanreed/releases?per_page=100&page=1";
        var all = JsonNode.Parse(fixtures.Files[listing])!.AsArray();
        using var handler = new ReleaseHandler();
        foreach (var file in fixtures.Files) handler.Files.Add(file.Key, file.Value);
        var addonEntry = all.Single(r => (string?)r!["tag_name"] == addon.Tag)!.DeepClone();
        handler.Files[listing] = Encoding.UTF8.GetBytes(new JsonArray(addonEntry).ToJsonString());
        using var http = new HttpClient(handler);
        var temp = Directory.CreateTempSubdirectory("spanreed-addon-race-");
        try
        {
            var paths = new SpanreedPaths(Path.Combine(temp.FullName, "state"));
            using var engine = new SyncEngine(paths);
            var checkUpdates = new UpdateCheck(new ReleaseFeed(http), engine, Path.Combine(paths.Root, "updates"));

            var install = new WowInstall(Path.Combine(temp.FullName, "wow"), "_forever_", "1.60.1.71309");
            var installed = Directory.CreateDirectory(Path.Combine(install.AddOnsPath, "Spanreed"));
            File.WriteAllText(Path.Combine(installed.FullName, "Spanreed.toc"), "## Version: 0.0.1\nPrevious.lua\n");
            File.WriteAllText(Path.Combine(installed.FullName, "Previous.lua"), "old contents");

            // Newer than any fixture release, so the check's own release is the older one.
            var newer = Directory.CreateDirectory(Path.Combine(temp.FullName, "newer", "Spanreed"));
            File.WriteAllText(Path.Combine(newer.FullName, "Spanreed.toc"), "## Version: 99.0.0\nNewer.lua\n");
            File.WriteAllText(Path.Combine(newer.FullName, "Newer.lua"), "newer contents");
            bool raced = false;
            handler.BeforeResponse = url =>
            {
                if (raced || url != addon.Payload!.Url.AbsoluteUri) return;
                raced = true;
                AddonFiles.Install(install, newer.FullName, new Dictionary<string, long>());
            };

            var result = await checkUpdates.RunAsync([install], null, SemVersion.Parse(SpanreedVersion.Value), _ => null, manual: false);
            var toc = File.ReadAllText(Path.Combine(installed.FullName, "Spanreed.toc"));
            check("addon race: an older release does not replace a newer addon installed during its download",
                raced && result.Errors.Count == 0 && result.UpdatedInstalls.Count == 0
                && toc.Contains("## Version: 99.0.0", StringComparison.Ordinal)
                && File.ReadAllText(Path.Combine(installed.FullName, "Newer.lua")) == "newer contents"
                && !File.Exists(Path.Combine(installed.FullName, "Spanreed.lua")));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
