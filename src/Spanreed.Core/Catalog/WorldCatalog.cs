using System.Text.Json.Serialization;
using Spanreed.Core.Lua;

namespace Spanreed.Core.Catalog;

/// <summary>One saved session of the addon's world catalog (SpanreedDB.catalog.gens[n]).</summary>
public sealed record CatalogGeneration(long Number, LuaTable Data);

/// <summary>
/// Facts about the world that the addon collected, merged across every session and every account. Each
/// generation the addon saves is a delta: counts add up, level ranges widen, services accumulate, and the
/// newest vendor and trainer snapshots win.
/// </summary>
public sealed class WorldCatalog
{
    public int Schema { get; set; } = 1;
    public Dictionary<string, NpcRecord> Npcs { get; set; } = [];
    public Dictionary<string, VendorRecord> Vendors { get; set; } = [];
    public Dictionary<string, TrainerRecord> Trainers { get; set; } = [];
    /// <summary>Keyed "npc:ID" or "object:ID", plus "|Spell" when a spell such as Skinning opened it.</summary>
    public Dictionary<string, LootRecord> Loot { get; set; } = [];
    /// <summary>
    /// The highest generation merged, per addon install id. It is saved in the same file as the data, so a
    /// crash can never leave a generation counted twice or not at all.
    /// </summary>
    public Dictionary<string, long> Merged { get; set; } = [];

    /// <summary>Merges the generations of one addon install that are newer than its watermark.</summary>
    /// <returns>How many generations were merged.</returns>
    public int MergeFrom(string source, IEnumerable<CatalogGeneration> generations)
    {
        long merged = Merged.GetValueOrDefault(source);
        int count = 0;
        foreach (var generation in generations.Where(g => g.Number > merged).OrderBy(g => g.Number))
        {
            Merge(generation.Data);
            Merged[source] = generation.Number;
            count++;
        }
        return count;
    }

    public void Merge(LuaTable generation)
    {
        long sessionStart = generation["t"].AsInt64;
        foreach (var (id, value) in Entries(generation["npc"].AsTable))
            if (value.AsTable is { } npc) MergeNpc(id, npc);
        foreach (var (id, value) in Entries(generation["vendor"].AsTable))
            if (value.AsTable is { } vendor) MergeVendor(id, vendor, sessionStart);
        foreach (var (id, value) in Entries(generation["trainer"].AsTable))
            if (value.AsTable is { } trainer) MergeTrainer(id, trainer, sessionStart);
        foreach (var (key, value) in Entries(generation["loot"].AsTable))
            if (value.AsTable is { } loot) MergeLoot(key, loot);
    }

    private void MergeNpc(string id, LuaTable n)
    {
        if (!Npcs.TryGetValue(id, out var record)) Npcs[id] = record = new NpcRecord();
        record.Name = n["name"].AsString ?? record.Name;
        if (Long(n["minLevel"]) is long min) record.MinLevel = record.MinLevel is long m ? Math.Min(m, min) : min;
        if (Long(n["maxLevel"]) is long max) record.MaxLevel = record.MaxLevel is long m ? Math.Max(m, max) : max;
        record.Classification = n["class"].AsString ?? record.Classification;
        record.CreatureType = n["type"].AsString ?? record.CreatureType;
        record.Reaction = Long(n["reaction"]) ?? record.Reaction;
        foreach (var (service, flag) in Entries(n["services"].AsTable))
        {
            if (flag.AsBoolean && !record.Services.Contains(service, StringComparer.Ordinal)) record.Services.Add(service);
        }
        record.Services.Sort(StringComparer.Ordinal);
        foreach (var (cell, count) in Entries(n["seen"].AsTable))
            record.Seen[cell] = record.Seen.GetValueOrDefault(cell) + count.AsInt64;
        record.LastSeen = Math.Max(record.LastSeen, n["t"].AsInt64);
    }

    private void MergeVendor(string id, LuaTable v, long sessionStart)
    {
        long seenAt = Long(v["t"]) ?? sessionStart;
        Vendors.TryGetValue(id, out var existing);
        if (existing is not null && existing.SeenAt > seenAt) return;
        var record = new VendorRecord { SeenAt = seenAt };
        foreach (var (itemId, value) in Entries(v["items"].AsTable))
        {
            if (value.AsTable is not { } item) continue;
            long? limit = Long(item["limit"]);
            // A limited item's stock limit is the most ever seen; buying copies only lowers "available".
            if (limit is >= 0 && existing?.Items.GetValueOrDefault(itemId)?.Limit is long before && before > limit) limit = before;
            record.Items[itemId] = new VendorItem
            {
                Price = Long(item["price"]),
                Stack = Long(item["stack"]),
                Limit = limit,
                Available = Long(item["available"]) ?? Long(item["limit"]),
                ExtendedCost = item["extended"].AsBoolean,
            };
        }
        Vendors[id] = record;
    }

    private void MergeTrainer(string id, LuaTable t, long sessionStart)
    {
        long seenAt = Long(t["t"]) ?? sessionStart;
        if (Trainers.TryGetValue(id, out var existing) && existing.SeenAt > seenAt) return;
        var record = new TrainerRecord { SeenAt = seenAt, Viewer = t["viewer"].AsString };
        foreach (var (_, value) in Entries(t["services"].AsTable))
        {
            if (value.AsTable is not { } s || s["name"].AsString is not { } name) continue;
            record.Services.Add(new TrainerService
            {
                Name = name,
                Rank = s["rank"].AsString,
                Category = s["category"].AsString,
                Step = s["step"].AsBoolean ? true : null,
                Cost = Long(s["cost"]),
                Level = Long(s["level"]),
                Skill = s["skill"].AsString,
                SkillRank = Long(s["skillRank"]),
                Item = Long(s["item"]),
            });
        }
        Trainers[id] = record;
    }

    private void MergeLoot(string key, LuaTable l)
    {
        if (!Loot.TryGetValue(key, out var record)) Loot[key] = record = new LootRecord();
        record.Opens += l["opens"].AsInt64;
        foreach (var (itemId, value) in Entries(l["items"].AsTable))
        {
            if (value.AsTable is not { } item) continue;
            if (!record.Items.TryGetValue(itemId, out var drop)) record.Items[itemId] = drop = new LootItem();
            drop.Drops += item["drops"].AsInt64;
            drop.Total += item["total"].AsInt64;
        }
    }

    private static long? Long(LuaValue v) => v.Kind == LuaKind.Number ? v.AsInt64 : null;

    /// <summary>Every key and value, whether the parser put it in the array part (keys 1..n) or the fields.</summary>
    internal static IEnumerable<(string Key, LuaValue Value)> Entries(LuaTable? table)
    {
        if (table is null) yield break;
        for (int i = 0; i < table.Array.Count; i++)
            yield return ((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), table.Array[i]);
        foreach (var (key, value) in table.Fields) yield return (key, value);
    }
}

public sealed class NpcRecord
{
    public string? Name { get; set; }
    public long? MinLevel { get; set; }
    public long? MaxLevel { get; set; }
    public string? Classification { get; set; }
    public string? CreatureType { get; set; }
    public long? Reaction { get; set; }
    public List<string> Services { get; set; } = [];
    /// <summary>Sightings per "map:x:y" cell, each cell 0.5% of the map.</summary>
    public Dictionary<string, long> Seen { get; set; } = [];
    public long LastSeen { get; set; }
}

public sealed class VendorRecord
{
    public long SeenAt { get; set; }
    public Dictionary<string, VendorItem> Items { get; set; } = [];
}

public sealed class VendorItem
{
    public long? Price { get; set; }
    public long? Stack { get; set; }
    /// <summary>-1 for unlimited stock, otherwise the most copies ever seen in stock.</summary>
    public long? Limit { get; set; }
    public long? Available { get; set; }
    public bool ExtendedCost { get; set; }
}

public sealed class TrainerRecord
{
    public long SeenAt { get; set; }
    /// <summary>The character whose trainer window this was; the window lists what its filters show.</summary>
    public string? Viewer { get; set; }
    public List<TrainerService> Services { get; set; } = [];
}

public sealed class TrainerService
{
    public string Name { get; set; } = "";
    public string? Rank { get; set; }
    public string? Category { get; set; }
    /// <summary>True for the row that teaches a profession's next rank.</summary>
    public bool? Step { get; set; }
    public long? Cost { get; set; }
    public long? Level { get; set; }
    public string? Skill { get; set; }
    public long? SkillRank { get; set; }
    public long? Item { get; set; }
}

public sealed class LootRecord
{
    public long Opens { get; set; }
    public Dictionary<string, LootItem> Items { get; set; } = [];
}

public sealed class LootItem
{
    public long Drops { get; set; }
    public long Total { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorldCatalog))]
internal sealed partial class CatalogJson : JsonSerializerContext;
