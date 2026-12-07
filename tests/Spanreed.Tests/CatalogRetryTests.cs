using Spanreed.Core.Lua;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

internal static class CatalogRetryTests
{
    public static async Task RunAsync(string temp, string sourceAddon, Action<string, bool> check)
    {
        var root = Path.Combine(temp, "catalog-retry");
        var paths = new SpanreedPaths(Path.Combine(root, "home"));
        var install = new WowInstall(root, "_demo_", "1.60.1.71309");
        var account = Directory.CreateDirectory(Path.Combine(install.AccountsPath, "ACCOUNT", "SavedVariables"));
        var file = Path.Combine(account.FullName, SyncEngine.FileName);
        var link = Path.Combine(install.AddOnsPath, AddonFiles.LinkName, "Link.lua");
        const string source = "catalog-test";
        long CatalogAck() => SavedVariablesParser.Parse(File.ReadAllBytes(link))["SpanreedLink"].AsTable!["catalog"].AsTable![source].AsInt64;

        using (var first = new SyncEngine(paths))
        {
            await first.InstallAddonAsync(install, sourceAddon);
            File.WriteAllText(file, """
                SpanreedDB = { id = "catalog-test", catalog = { v = 1, gen = 1, gens = {
                    [1] = { loot = { ["npc:299"] = { opens = 1 } } }
                } } }
                """);
            await first.IngestFileAsync(install, file);
            check("catalog retry: generation 1 is saved and acknowledged",
                paths.LoadCatalog().Merged.GetValueOrDefault(source) == 1 && CatalogAck() == 1);
        }

        File.WriteAllText(file, """
            SpanreedDB = { id = "catalog-test", catalog = { v = 1, gen = 2, gens = {
                [2] = { vendor = { [1250] = { items = { [2672] = { price = 25 } } } },
                        loot = { ["npc:299"] = { opens = 2 } } }
            } } }
            """);
        using (var engine = new SyncEngine(paths))
        {
            // A directory at the staging path blocks only the catalog write on every platform.
            var obstacle = Directory.CreateDirectory(paths.CatalogFile + ".tmp");
            bool failed = false;
            try { await engine.IngestFileAsync(install, file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
            check("catalog retry: a failed save leaves the file and link at generation 1",
                failed && paths.LoadCatalog().Merged.GetValueOrDefault(source) == 1 && CatalogAck() == 1);

            bool installed = await engine.InstallAddonAsync(install, sourceAddon);
            check("catalog retry: reinstall only acknowledges the last saved generation", installed && CatalogAck() == 1);

            obstacle.Delete();
            await engine.IngestFileAsync(install, file);
            var saved = paths.LoadCatalog();
            check("catalog retry: retrying the unchanged save persists the vendor row before acknowledging generation 2",
                CatalogAck() == 2 && saved.Merged.GetValueOrDefault(source) == 2
                && saved.Vendors.GetValueOrDefault("1250")?.Items.GetValueOrDefault("2672")?.Price == 25);
        }

        // The addon has accepted the acknowledgement and started its next session without the old generations.
        File.WriteAllText(file, """
            SpanreedDB = { id = "catalog-test", catalog = { v = 1, gen = 3, gens = {
                [3] = { npc = {}, vendor = {}, trainer = {}, loot = {} }
            } } }
            """);
        using var restarted = new SyncEngine(paths);
        await restarted.IngestFileAsync(install, file);
        check("catalog retry: the vendor row and exactly three loot opens survive pruning and restart",
            restarted.Catalog.Vendors.GetValueOrDefault("1250")?.Items.GetValueOrDefault("2672")?.Price == 25
            && restarted.Catalog.Loot.GetValueOrDefault("npc:299")?.Opens == 3);
    }
}
