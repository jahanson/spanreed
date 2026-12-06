using System.Text.Json;
using Spanreed.Core.Items;
using Spanreed.Core.Lua;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

internal static class ItemsPersistenceTests
{
    internal static async Task RunAsync(Action<string, bool> check)
    {
        StreamsJournalEvents(check);
        var temp = Directory.CreateTempSubdirectory("spanreed-save-retry-");
        try
        {
            await RetriesDeferredBackfillAsync(check, Path.Combine(temp.FullName, "backfill"));
            var install = new WowInstall(Path.Combine(temp.FullName, "game"), "_forever_", "1.60.1.71309");
            var sv = Directory.CreateDirectory(Path.Combine(install.AccountsPath, "123#1", "SavedVariables"));
            Directory.CreateDirectory(Path.Combine(install.AddOnsPath, AddonFiles.AddonName));
            var input = Path.Combine(sv.FullName, SyncEngine.FileName);
            var paths = new SpanreedPaths(Path.Combine(temp.FullName, "home"));
            const string one = """{ seq=1, t=100, k="loot", c="Anna", item=2589, count=1 }""";
            const string two = """{ seq=2, t=200, k="loot", c="Anna", item=2589, count=5 }""";
            void WriteEvents(string events) => File.WriteAllText(input, "SpanreedDB = { id='s', events={ " + events + " } }");

            using (var engine = new SyncEngine(paths))
            {
                WriteEvents(one);
                await engine.IngestFileAsync(install, input);
                WriteEvents(one + "," + two);
                // An existing directory prevents creating the temporary file on every supported OS.
                var blocked = Directory.CreateDirectory(paths.ItemsFile + ".tmp");
                try
                {
                    await engine.IngestFileAsync(install, input);
                    throw new InvalidOperationException("The item save should have failed.");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                check("items: a failed save leaves the ack available to addon installation at the last durable loot",
                    engine.AcksFor(install)["s"] == 1 && paths.LoadItems()!.Items[2589].Looted == 1);
                blocked.Delete();

                var retried = await engine.IngestFileAsync(install, input);
                var link = SavedVariablesParser.Parse(File.ReadAllBytes(Path.Combine(install.AddOnsPath, AddonFiles.LinkName, "Link.lua")));
                check("items: retrying the same save persists the loot, refreshes the view and publishes its ack",
                    retried is { ItemViewChanged: true, Ack: 2 } && paths.LoadItems()!.Items[2589].Looted == 6
                    && link["SpanreedLink"].AsTable!["ack"].AsTable!["s"].AsInt64 == 2);
                var repeated = await engine.IngestFileAsync(install, input);
                check("items: replaying a successful save leaves the item view alone", repeated is { ItemViewChanged: false });
            }

            WriteEvents("");
            using var restarted = new SyncEngine(paths);
            await restarted.IngestFileAsync(install, input);
            check("items: acknowledged loot survives restart after the addon prunes it",
                (await restarted.GetItemAsync(2589))?.Looted == 6 && restarted.Journal.ReadAll().Count() == 2);

            static string Scan(int time) =>
                $$$"""SpanreedDB={ id="s", inventory={ Anna={ bags={ t={{{time}}}, items={ [2589]=1 } } } } }""";
            File.WriteAllText(input, Scan(300));
            await restarted.IngestFileAsync(install, input);
            File.WriteAllText(input, Scan(400));
            var rescan = await restarted.IngestFileAsync(install, input);
            check("items: a newer scan of unchanged inventory refreshes its visible observation time",
                rescan is { ItemViewChanged: true, ItemChanges: 0 } && (await restarted.GetItemAsync(2589))?.Hit.LastSeen == 400);
            File.WriteAllText(input, """
                SpanreedDB={ id="s", catalog={ v=1, gens={ [1]={ vendor={ [42]={ items={ [2589]={ price=30 } } } } } } } }
                """);
            var vendor = await restarted.IngestFileAsync(install, input);
            check("items: a catalog-only save refreshes the changed item source",
                vendor is { ItemViewChanged: true, ItemChanges: 0 }
                && (await restarted.GetItemAsync(2589))?.Sources is [{ Kind: "vendor", Price: 30 }]);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static async Task RetriesDeferredBackfillAsync(Action<string, bool> check, string root)
    {
        var paths = new SpanreedPaths(root);
        Directory.CreateDirectory(paths.JournalDir);
        File.WriteAllText(Path.Combine(paths.JournalDir, "events-2026-12-06.jsonl"),
            """{"source":"s","event":{"seq":1,"t":100,"k":"loot","item":2589,"count":7}}""");
        // A synchronous replay in the constructor would throw before the app could show its window.
        var blocked = Directory.CreateDirectory(paths.ItemsFile + ".tmp");
        using var engine = new SyncEngine(paths);
        try
        {
            await engine.StartAsync();
            throw new InvalidOperationException("Expected the first journal backfill to fail.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        blocked.Delete();

        // The same engine is still usable when the next game save arrives.
        var install = new WowInstall(Path.Combine(root, "game"), "_forever_", "1.60.1.71309");
        var sv = Directory.CreateDirectory(Path.Combine(install.AccountsPath, "123#1", "SavedVariables"));
        var input = Path.Combine(sv.FullName, SyncEngine.FileName);
        File.WriteAllText(input, """SpanreedDB={ id="s", events={ { seq=2, t=200, k="loot", item=2589, count=3 } } }""");
        var retry = await engine.IngestFileAsync(install, input);
        check("items: construction defers a blocked journal replay and the next game save retries it",
            retry?.Ack == 2 && paths.LoadItems()?.Items[2589].Looted == 10);
    }

    private static void StreamsJournalEvents(Action<string, bool> check)
    {
        // Each input row owns its JSON just until enumeration advances to the next row.
        static IEnumerable<SpanreedEvent> Rows()
        {
            (string Source, long Seq, long Count)[] rows =
                [("a", 64, 1), ("b", 64, 2), ("a", 129, 4), ("a", 63, 8), ("b", 1, 16), ("a", 64, 1), ("b", 64, 2)];
            foreach (var (source, seq, count) in rows)
            {
                using var row = JsonDocument.Parse($$$"""{"item":2589,"count":{{{count}}}}""");
                yield return new SpanreedEvent(source, "123#1", "_forever_", "", seq,
                    DateTimeOffset.FromUnixTimeSeconds(seq), "loot", "Anna", row.RootElement);
            }
        }

        var items = new ItemDatabase();
        items.MergeLoot(Rows());
        var again = items.MergeLoot(Rows());
        check("items: streamed out-of-order journal entries count once per source across sequence blocks",
            items.Items[2589].Looted == 31 && items.Items[2589].History.Count == 5
            && items.LootMerged["a"] == 129 && items.LootMerged["b"] == 64 && !again.Modified);
    }
}
