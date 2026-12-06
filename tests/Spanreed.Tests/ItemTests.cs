using System.Text;
using Spanreed.Core.Catalog;
using Spanreed.Core.Items;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

/// <summary>The item database: reading the addon's inventory, merging snapshots and loot, and searching.</summary>
internal static class ItemTests
{
    private const string Flavor = "_forever_";

    internal static async Task RunAsync(Action<string, bool> check, string fixture)
    {
        ReadsTheAddonOutput(check, fixture);
        MergesSnapshots(check);
        MergesLoot(check);
        MergesSyntheticWarbandFolders(check);
        KeepsTheBestDetails(check);
        DatesItemsGoneBeforeTheNextSave(check);
        Searches(check);
        ListsSources(check);
        await PersistsAndBackfillsAsync(check, fixture);
        await ItemsPersistenceTests.RunAsync(check);
        check("text: an equip code the client doesn't name reads as words, and counts sign with a real minus",
            ItemText.EquipSlot("INVTYPE_PROFESSION_TOOL") == "Profession Tool" && ItemText.EquipSlot("INVTYPE_ROBE") == "Chest"
            && ItemText.Signed(-1200) == "\u22121,200" && ItemText.Signed(3) == "+3" && ItemText.Place("warband") == "Warband bank");
    }

    // The fixture is what the Lua test's stubbed game wrote: its bags, bank and gear are set in addon_test.lua.
    private static void ReadsTheAddonOutput(Action<string, bool> check, string fixture)
    {
        var file = EventReader.Read(File.ReadAllBytes(fixture), "ACCOUNT", Flavor, "1.60.1.71309")!;
        var places = file.Inventory.Places.ToDictionary(p => p.Character + "/" + p.Place);
        check("items: the addon output has bags, bank and gear for its character and the warband bank",
            places.Count == 4
            && Same(places["Veriwind-Horizon/bags"].Counts, new() { [2589] = 20, [6948] = 1 })
            && Same(places["Veriwind-Horizon/bank"].Counts, new() { [2589] = 20 })
            && Same(places["Veriwind-Horizon/equipped"].Counts, new() { [2489] = 1, [2580] = 1, [4245] = 1 })
            && Same(places["/warband"].Counts, new() { [2592] = 10 }) && places["/warband"].By == "Veriwind-Horizon");
        var items = file.Inventory.Items.ToDictionary(i => i.Id);
        check("items: full details from the game and a bag slot's partial view are both read",
            items[2589] is { Name: "Linen Cloth", Full: true, Quality: 1, Stack: 200, Price: 13, Type: "Tradeskill", Subtype: "Cloth" }
            && items[2580] is { Equip: "INVTYPE_CHEST", Level: 12, MinLevel: 7, Quality: 2 }
            && items[6948] is { Name: "Hearthstone", Full: false, Price: null });
    }

    private static void MergesSnapshots(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        int first = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 100, (2589, 20), (2592, 5))), []).Items;
        var linen = db.Items[2589];
        check("items: a place's first scan is its starting point, not history",
            first == 2 && linen.History.Count == 0 && linen.FirstSeen == 100);

        int second = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 200, (2589, 15), (4306, 3))), []).Items;
        check("items: a newer scan records each count that moved, items gone and items new",
            second == 3
            && linen.History.Single() == new ItemChange(200, "_forever_|Anna", "bags", -5, 15)
            && db.Items[2592].History.Single() == new ItemChange(200, "_forever_|Anna", "bags", -5, 0)
            && db.Items[4306].History.Single() == new ItemChange(200, "_forever_|Anna", "bags", 3, 3));
        check("items: held counts come from the newest scan only", db.HeldCounts()[2589] == 15 && !db.HeldCounts().ContainsKey(2592));

        int again = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 200, (2589, 1))), []).Items;
        int older = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 150, (2589, 1))), []).Items;
        check("items: a scan no newer than the saved one changes nothing", again == 0 && older == 0
            && db.HeldCounts()[2589] == 15 && linen.History.Count == 1);

        var empty = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "mail", 205)), []);
        var unchanged = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 206, (2589, 15), (4306, 3))), []);
        var repeated = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "mail", 205)), []);
        check("items: an empty first snapshot or a newer one with the same counts is a change to save, not to an item",
            empty == new ItemMerge(0, true) && unchanged == new ItemMerge(0, true) && repeated == new ItemMerge(0, false)
            && db.Holders["_forever_|Anna"].Places["bags"].Time == 206);

        // Bags and bank are separate places of the same character.
        db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bank", 210, (2589, 30))), []);
        check("items: an item's count is the sum of its places", db.HeldCounts()[2589] == 45 && linen.History.Count == 1);

        var capped = new ItemDatabase();
        for (int i = 1; i <= ItemDatabase.HistoryLimit + 5; i++)
            capped.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", i, (2589, i))), []);
        var history = capped.Items[2589].History;
        check("items: history keeps the newest entries up to the limit", history.Count == ItemDatabase.HistoryLimit
            && history[0].Time == 6 && history[^1].Time == ItemDatabase.HistoryLimit + 5);
    }

    private static void MergesLoot(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 100, (2589, 4))), []);
        var events = Events("s", Loot(1, 150, 2589, 2, "Linen Cloth"), Loot(2, 160, 6948, null, "Hearthstone"), Ev(3, 170, "death"));
        int changed = db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 300, (2589, 6))), events).Items;
        var linen = db.Items[2589].History;
        check("items: loot adds to the looted total and goes into history in time order",
            changed == 2 && db.Items[2589].Looted == 2 && db.Items[6948].Looted == 1
            && linen.Select(c => (c.Time, c.Place, c.Delta)).SequenceEqual([(150L, ItemChange.Loot, 2L), (300L, "bags", 2L)]));
        check("items: a looted item that was never scanned takes its name from the loot",
            db.Items[6948].Details is { Name: "Hearthstone", Full: false } && db.LootMerged["s"] == 3);

        int repeat = db.Merge("s", "A#1", Flavor, InventoryScan.Empty, events).Items;
        int fromJournal = db.MergeLoot(events).Items;
        check("items: loot already merged is not counted again", repeat == 0 && fromJournal == 0 && db.Items[2589].Looted == 2);
        int other = db.MergeLoot(Events("other", Loot(1, 400, 2589, 5, "Linen Cloth"))).Items;
        check("items: each addon install has its own loot watermark", other == 1 && db.Items[2589].Looted == 7);

        // A crash between appending to the journal and saving its watermark writes the same events twice.
        var fresh = new ItemDatabase();
        var twice = Events("dup", Loot(1, 100, 2589, 4, "Linen Cloth"), Loot(2, 110, 2589, 1, "Linen Cloth"));
        var backfill = fresh.MergeLoot([.. twice, .. twice]);
        check("items: an event the journal holds twice counts once", backfill.Items == 1 && fresh.Items[2589].Looted == 5
            && fresh.Items[2589].History.Count == 2 && fresh.LootMerged["dup"] == 2);
    }

    private static void MergesSyntheticWarbandFolders(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        db.Merge("one", "123456#1", Flavor, Scan(Warband(100, "Anna", (2592, 10))), []);
        db.Merge("two", "123456#2", Flavor, Scan(Warband(200, "Joe", (2592, 4))), []);
        db.Merge("one", "123456#1", Flavor, Scan(Warband(150, "Anna", (2592, 99))), []);
        var holder = db.Holders[ItemDatabase.WarbandKey(Flavor, "123456#1")];
        check("items: matching numeric prefixes in synthetic folders use the newest warband snapshot",
            db.Holders.Count == 1 && db.HeldCounts()[2592] == 4 && holder.Places["warband"].By == "Joe" && holder.Name == "Warband bank");
        db.Merge("three", "999#1", Flavor, Scan(Warband(300, "Kel", (2592, 1))), []);
        check("items: distinct numeric prefixes in synthetic folders keep separate warband snapshots",
            db.Holders.Count == 2 && db.HeldCounts()[2592] == 5);
    }

    private static void KeepsTheBestDetails(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        db.Merge("s", "A#1", Flavor, new InventoryScan([], [new ItemInfo(6948, "Hearthstone", Quality: 1, Time: 100)]), []);
        db.Merge("s", "A#1", Flavor, new InventoryScan([], [new ItemInfo(6948, "Hearthstone", Quality: 1, Stack: 1, Price: 0, Full: true, Time: 200)]), []);
        int stale = db.Merge("s", "A#1", Flavor, new InventoryScan([], [new ItemInfo(6948, "Hearthstone (slot)", Time: 300)]), []).Items;
        check("items: full details replace a partial view, and a later partial view does not replace them",
            stale == 0 && db.Items[6948].Details is { Full: true, Stack: 1, Name: "Hearthstone" });
    }

    private static void DatesItemsGoneBeforeTheNextSave(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        var details = new ItemInfo(2589, "Linen Cloth", Full: true, Time: 200);
        // Received in a trade and used before logout: only the cached details survive.
        var scan = new InventoryScan([Place("Anna", "bags", 250, (6948, 1))], [details]);
        db.Merge("one", "A#1", Flavor, scan, []);
        var view = ItemSearch.View(db, 2589);
        check("items: metadata dates an item gone before the first saved snapshot",
            view is { FirstSeen: 200, Hit.LastSeen: 200, Hit.Held: 0, Looted: 0, History.Count: 0 });

        var older = new InventoryScan([], [details with { Time = 100 }]);
        db.Merge("two", "A#2", Flavor, older, []);
        var later = new InventoryScan([], [new ItemInfo(2589, "Linen Cloth", Time: 300)]);
        var advanced = db.Merge("two", "A#2", Flavor, later, []);
        var replay = db.Merge("two", "A#2", Flavor, later, []);
        check("items: out-of-order observations update recency even when the richer details are kept",
            advanced.Modified && !replay.Modified
            && ItemSearch.View(db, 2589) is { FirstSeen: 100, Hit.LastSeen: 300, Details: { Full: true, Time: 200 } }
            && ItemSearch.Search(db, "", limit: 1).Hits.Single().Id == 2589);
    }

    private static void Searches(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        db.Merge("s", "A#1", Flavor, new InventoryScan(
            [Place("Anna", "bags", 100, (2589, 20), (2996, 1), (4306, 7)), Place("Anna", "equipped", 120, (2580, 1), (2489, 1))],
            [
                new ItemInfo(2589, "Linen Cloth", 1, Type: "Tradeskill", Subtype: "Cloth", Full: true, Time: 1),
                new ItemInfo(2996, "Bolt of Linen Cloth", 1, Type: "Tradeskill", Subtype: "Cloth", Full: true, Time: 1),
                new ItemInfo(2580, "Reinforced Linen Cape", 2, Type: "Armor", Subtype: "Cloth", Full: true, Time: 1),
                new ItemInfo(4306, "Silk Cloth", 1, Type: "Tradeskill", Subtype: "Cloth", Full: true, Time: 1),
                new ItemInfo(2592, "Wool Cloth", 1, Type: "Tradeskill", Subtype: "Cloth", Full: true, Time: 1),
            ]), []);

        static string[] Names(ItemSearchResult r) => [.. r.Hits.Select(h => h.Name)];
        check("search: exact name, then name prefix, then word prefix, then contains, then type or subtype",
            Names(ItemSearch.Search(db, "linen cloth")).SequenceEqual(["Linen Cloth", "Bolt of Linen Cloth", "Reinforced Linen Cape"])
            && Names(ItemSearch.Search(db, "LINEN")).SequenceEqual(["Linen Cloth", "Bolt of Linen Cloth", "Reinforced Linen Cape"])
            && Names(ItemSearch.Search(db, "inen")).SequenceEqual(["Linen Cloth", "Bolt of Linen Cloth", "Reinforced Linen Cape"]));
        check("search: words match in any order as word prefixes", Names(ItemSearch.Search(db, "cape  lin")).SequenceEqual(["Reinforced Linen Cape"]));
        check("search: ties go to the item held in the larger number",
            Names(ItemSearch.Search(db, "cloth")).Take(3).SequenceEqual(["Linen Cloth", "Silk Cloth", "Bolt of Linen Cloth"]));
        check("search: type and subtype match after names", Names(ItemSearch.Search(db, "armor")).SequenceEqual(["Reinforced Linen Cape"])
            && Names(ItemSearch.Search(db, "tradeskill silk")).SequenceEqual(["Silk Cloth"]));
        check("search: an ID with or without # finds that item, including one without details",
            ItemSearch.Search(db, "#2589").Hits.Single().Id == 2589 && ItemSearch.Search(db, " 2489 ").Hits.Single() is { Name: "Item 2489", Named: false, Held: 1 }
            && ItemSearch.Search(db, "99999").Total == 0);
        check("search: held only leaves out items nobody has", ItemSearch.Search(db, "cloth").Total == 5
            && Names(ItemSearch.Search(db, "wool")).Length == 1 && ItemSearch.Search(db, "wool", heldOnly: true).Total == 0);
        var recent = ItemSearch.Search(db, "", limit: 2);
        check("search: an empty query lists the most recently seen first, up to the limit",
            recent.Total == 6 && recent.Hits.Count == 2 && recent.Hits.All(h => h.LastSeen == 120)
            && Names(recent).SequenceEqual(["Item 2489", "Reinforced Linen Cape"]));
    }

    private static void ListsSources(Action<string, bool> check)
    {
        var db = new ItemDatabase();
        db.Merge("s", "A#1", Flavor, Scan(Place("Anna", "bags", 100, (2672, 3)), Place("Anna", "bank", 90, (2672, 2))), []);
        var catalog = new WorldCatalog();
        catalog.Npcs["299"] = new NpcRecord { Name = "Diseased Young Wolf" };
        catalog.Npcs["1250"] = new NpcRecord { Name = "Drake Lindgren" };
        catalog.Loot["npc:299"] = new LootRecord { Opens = 4, Items = { ["2672"] = new LootItem { Drops = 1, Total = 2 } } };
        catalog.Loot["npc:299|Skinning"] = new LootRecord { Opens = 2, Items = { ["2672"] = new LootItem { Drops = 2, Total = 2 } } };
        catalog.Loot["object:1617"] = new LootRecord { Opens = 1, Items = { ["2770"] = new LootItem { Drops = 1, Total = 1 } } };
        catalog.Vendors["1250"] = new VendorRecord { Items = { ["2672"] = new VendorItem { Price = 25, Stack = 5 } } };

        var view = ItemSearch.View(db, 2672, catalog)!;
        check("view: locations list each place with its count, largest first",
            view.Locations.Select(l => (l.Holder, l.Place, l.Count)).SequenceEqual([("Anna", "bags", 3L), ("Anna", "bank", 2L)]) && view.Hit.Held == 5);
        check("view: loot sources by drop rate, named from the catalog, then vendors with their price",
            view.Sources.SequenceEqual([
                new ItemSource("loot", "Diseased Young Wolf (Skinning)", 2, 1.0, null),
                new ItemSource("loot", "Diseased Young Wolf", 2, 0.25, null),
                new ItemSource("vendor", "Drake Lindgren", 5, null, 25),
            ]));
        check("view: an unknown item has no view and an unnamed object is named by ID",
            ItemSearch.View(db, 1, catalog) is null && ItemSearch.LootSourceName(catalog, "object:1617") == "Object 1617");
    }

    private static void ReadsPreviewDatabase(Action<string, bool> check, string tempRoot)
    {
        var legacy = new SpanreedPaths(Path.Combine(tempRoot, "legacy"));
        Directory.CreateDirectory(legacy.Root);
        File.WriteAllText(legacy.ItemsFile,
            """{"items":{"2589":{"id":2589,"details":{"id":2589,"name":"Linen Cloth","time":100},"firstSeen":200,"lastSeen":250}}}""");
        check("items: opening an older database recovers known observation dates before the addon saves again",
            legacy.LoadItems()?.Items[2589] is { FirstSeen: 100, LastSeen: 250 });

        // The preview keyed both Anna Vale and Anna Reed by "Anna". Its history cannot be assigned to either.
        var oldScan = Scan(Place("Anna", "bags", 100, (2589, 20)));
        var oldDb = new ItemDatabase();
        oldDb.Merge("s", "A", Flavor, oldScan, Events("s", Loot(1, 100, 2589, 5, "Linen Cloth")));
        var corrected = EventReader.Read("""
            SpanreedDB = { id = "s", retiredInventory = { Anna = true }, inventory = {
              ["Anna Vale"] = { bags = { t = 200, items = { [2589] = 3 } } },
              ["Anna Reed"] = { bags = { t = 300, items = { [2589] = 4 } } }
            } }
            """u8, "A", Flavor, "")!;
        oldDb.Merge("s", "A", Flavor, corrected.Inventory, []);
        legacy.SaveItems(oldDb);
        var restored = legacy.LoadItems()!;
        restored.Merge("s", "A", Flavor, oldScan, []);
        var correctedView = ItemSearch.View(restored, 2589)!;
        check("items: a pre-surname save replayed after restart cannot double-count or reassign the old holder",
            correctedView.Hit.Held == 7 && correctedView.Locations.Select(p => p.Holder).SequenceEqual(["Anna Reed", "Anna Vale"])
            && correctedView.Looted == 5 && correctedView.History is [{ Holder: "Anna", Place: ItemChange.Loot }]);
    }

    private static async Task KeepsPersonalBanksSeparateAsync(Action<string, bool> check, string root)
    {
        var install = new WowInstall(Path.Combine(root, "named-licenses"), Flavor, "1.60.1.71309");
        var paths = new SpanreedPaths(Path.Combine(root, "personal-banks"));
        string WriteBank(string license, string character, int time, int count)
        {
            var dir = Directory.CreateDirectory(Path.Combine(install.AccountsPath, license, "SavedVariables"));
            var file = Path.Combine(dir.FullName, SyncEngine.FileName);
            File.WriteAllText(file, $$$"""
                SpanreedDB = { id = "source-{{{license}}}", inventory = {
                  ["{{{character}}}"] = { bank = { t = {{{time}}}, items = { [2589] = {{{count}}} } } }
                } }
                """);
            return file;
        }

        WriteBank("MAPLE", "Mira Vale", 100, 20);
        WriteBank("CEDAR", "Mira Glen", 110, 7);
        using (var engine = new SyncEngine(paths))
        {
            foreach (var file in SyncEngine.AccountFiles(install))
                await engine.IngestFileAsync(install, file);
            var first = await engine.GetItemAsync(2589);
            check("engine: both named licenses contribute their characters' personal banks",
                first is { Hit.Held: 27, Locations.Count: 2 } && first.Locations.Contains(new ItemLocation("Mira Vale", "bank", 20, 100))
                && first.Locations.Contains(new ItemLocation("Mira Glen", "bank", 7, 110)));
            var updated = WriteBank("MAPLE", "Mira Vale", 200, 3);
            await engine.IngestFileAsync(install, updated);
        }

        using var restarted = new SyncEngine(paths);
        var result = await restarted.GetItemAsync(2589);
        check("engine: replacing one personal bank preserves the other character's count and scan time after restart",
            result is { Hit.Held: 10, Locations.Count: 2, History: [{ Holder: "Mira Vale", Place: "bank", Delta: -17, Count: 3 }] }
            && result.Locations.Contains(new ItemLocation("Mira Vale", "bank", 3, 200))
            && result.Locations.Contains(new ItemLocation("Mira Glen", "bank", 7, 110)));
    }

    private static async Task PersistsAndBackfillsAsync(Action<string, bool> check, string fixture)
    {
        var temp = Directory.CreateTempSubdirectory("spanreed-items-");
        try
        {
            await KeepsPersonalBanksSeparateAsync(check, temp.FullName);
            var install = new WowInstall(Path.Combine(temp.FullName, "World of Warcraft"), Flavor, "1.60.1.71309");
            var svDir = Path.Combine(install.AccountsPath, "123456#1", "SavedVariables");
            Directory.CreateDirectory(svDir);
            var svFile = Path.Combine(svDir, "Spanreed.lua");
            File.Copy(fixture, svFile);
            var paths = new SpanreedPaths(Path.Combine(temp.FullName, "home"));
            ReadsPreviewDatabase(check, temp.FullName);
            using (var engine = new SyncEngine(paths))
            {
                var ingested = await engine.IngestFileAsync(install, svFile);
                var linen = await engine.GetItemAsync(2589);
                check("engine: ingesting the addon output fills the item database",
                    ingested is { ItemChanges: > 0 } && File.Exists(paths.ItemsFile)
                    && linen is { Hit: { Name: "Linen Cloth", Held: 40 }, Looted: 2 } && linen.History.Single().Place == ItemChange.Loot);
                var search = await engine.SearchItemsAsync("linen");
                check("engine: search reads the merged database",
                    search.Hits.Select(h => h.Name).SequenceEqual(["Linen Cloth", "Reinforced Linen Cape"]));
                var again = await engine.IngestFileAsync(install, svFile);
                check("engine: the same file twice changes no item", again is { ItemChanges: 0 });
            }

            using (var engine = new SyncEngine(paths))
            {
                var restarted = await engine.IngestFileAsync(install, svFile);
                var linen = await engine.GetItemAsync(2589);
                check("engine: a restarted client reads items.json and counts nothing twice",
                    restarted is { ItemChanges: 0 } && linen is { Looted: 2, Hit.Held: 40 });
            }

            // An empty bank's first snapshot is saved, so after a restart the first deposit is history, not a baseline.
            var emptyInstall = new WowInstall(Path.Combine(temp.FullName, "Empty"), Flavor, "1.60.1.71309");
            var emptyDir = Path.Combine(emptyInstall.AccountsPath, "999#1", "SavedVariables");
            Directory.CreateDirectory(emptyDir);
            var emptyFile = Path.Combine(emptyDir, "Spanreed.lua");
            var emptyPaths = new SpanreedPaths(Path.Combine(temp.FullName, "empty-home"));
            static string BankFile(long time, string items) =>
                $"SpanreedDB = {{ [\"id\"] = \"bank\", [\"inventory\"] = {{ [\"Anna\"] = {{ [\"bank\"] = {{ [\"t\"] = {time}, [\"items\"] = {{ {items} }} }} }} }} }}";
            File.WriteAllText(emptyFile, BankFile(100, ""));
            using (var engine = new SyncEngine(emptyPaths))
            {
                var first = await engine.IngestFileAsync(emptyInstall, emptyFile);
                check("engine: an empty bank's first snapshot is saved although no item changed",
                    first is { ItemChanges: 0 } && File.Exists(emptyPaths.ItemsFile));
            }
            File.WriteAllText(emptyFile, BankFile(200, "[2589] = 5"));
            using (var engine = new SyncEngine(emptyPaths))
            {
                await engine.IngestFileAsync(emptyInstall, emptyFile);
                var deposit = await engine.GetItemAsync(2589);
                check("engine: after a restart, the first deposit into that bank is recorded as history",
                    deposit is { History: [{ Place: "bank", Delta: 5, Count: 5, Holder: "Anna" }] });
            }

            // Without items.json (a new install of this version, or a file set aside), loot comes back from the journal.
            File.WriteAllText(paths.ItemsFile, "{ not json");
            using (var engine = new SyncEngine(paths))
            {
                var backfilled = await engine.GetItemAsync(2589);
                bool setAside = Directory.GetFiles(paths.Root, "items.json.unreadable-*").Length == 1;
                var reread = await engine.IngestFileAsync(install, svFile);
                var linen = await engine.GetItemAsync(2589);
                check("engine: a new item database starts with the journal's loot and does not count it again",
                    setAside && backfilled is { Looted: 2, Hit.Held: 0 } && linen is { Looted: 2, Hit.Held: 40 } && reread is { ItemChanges: > 0 });
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static PlaceScan Place(string character, string place, long time, params (long Id, long Count)[] items) =>
        new(character, place, time, items.ToDictionary(i => i.Id, i => i.Count));

    private static PlaceScan Warband(long time, string by, params (long Id, long Count)[] items) =>
        Place("", InventoryScan.Warband, time, items) with { By = by };

    private static InventoryScan Scan(params PlaceScan[] places) => new(places, []);

    private static bool Same(IReadOnlyDictionary<long, long> actual, Dictionary<long, long> expected) =>
        actual.Count == expected.Count && expected.All(e => actual.TryGetValue(e.Key, out long v) && v == e.Value);

    private static string Loot(long seq, long time, long item, long? count, string name) =>
        Ev(seq, time, "loot", $", [\"item\"] = {item}, [\"name\"] = \"{name}\"" + (count is long n ? $", [\"count\"] = {n}" : ""));

    private static string Ev(long seq, long time, string kind, string extra = "") =>
        $"{{ [\"seq\"] = {seq}, [\"t\"] = {time}, [\"k\"] = \"{kind}\", [\"c\"] = \"Anna\"{extra} }}, ";

    private static IReadOnlyList<SpanreedEvent> Events(string source, params string[] events) =>
        EventReader.Read(Encoding.UTF8.GetBytes($"SpanreedDB = {{ [\"id\"] = \"{source}\", [\"events\"] = {{ {string.Concat(events)} }} }}"),
            "A#1", Flavor, "1.60.1.71309")!.Events;
}
