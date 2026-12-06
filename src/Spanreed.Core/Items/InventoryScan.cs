using System.Globalization;
using Spanreed.Core.Catalog;
using Spanreed.Core.Lua;
using Spanreed.Core.Sync;

namespace Spanreed.Core.Items;

/// <summary>An item's details as the game reported them (C_Item.GetItemInfo), or the bag slot's partial view.</summary>
/// <param name="Full">False when only the bag slot's name, quality and icon were known.</param>
/// <param name="Time">When the addon read the details, in Unix seconds.</param>
public sealed record ItemInfo(
    long Id,
    string? Name,
    long? Quality = null,
    long? Level = null,
    long? MinLevel = null,
    string? Type = null,
    string? Subtype = null,
    long? Stack = null,
    string? Equip = null,
    long? Icon = null,
    long? Price = null,
    long? Class = null,
    long? Subclass = null,
    long? Bind = null,
    bool Full = false,
    long Time = 0);

/// <summary>
/// One place's contents when the addon last scanned it: a character's "bags", "bank" or "equipped", or the
/// account's "warband" bank (with an empty <see cref="Character"/> and the scanning character in
/// <see cref="By"/>).
/// </summary>
public sealed record PlaceScan(string Character, string Place, long Time, IReadOnlyDictionary<long, long> Counts, string? By = null);

/// <summary>What one Spanreed.lua says about items: SpanreedDB.inventory, .warband and .items.</summary>
public sealed record InventoryScan(IReadOnlyList<PlaceScan> Places, IReadOnlyList<ItemInfo> Items)
{
    public static InventoryScan Empty { get; } = new([], []);
    /// <summary>Ambiguous character keys the addon retired after observing a full Forever name.</summary>
    public IReadOnlyList<string> RetiredCharacters { get; init; } = [];

    public const string Warband = "warband";

    internal static InventoryScan Read(LuaTable db)
    {
        var places = new List<PlaceScan>();
        foreach (var (character, value) in WorldCatalog.Entries(db["inventory"].AsTable))
        {
            if (value.AsTable is not { } holdings) continue;
            var name = SpanreedEvent.CharacterName(character);
            if (name.Length == 0) continue;
            foreach (var (place, snapshot) in WorldCatalog.Entries(holdings))
            {
                if (place != Warband && ReadPlace(name, place, snapshot) is { } scan) places.Add(scan);
            }
        }
        if (ReadPlace("", Warband, db[Warband]) is { } warband)
            places.Add(warband with { By = SpanreedEvent.CharacterName(db[Warband].AsTable!["by"].AsString) });

        var items = new List<ItemInfo>();
        foreach (var (key, value) in WorldCatalog.Entries(db["items"].AsTable))
        {
            if (value.AsTable is not { } i || ParseId(key) is not long id) continue;
            items.Add(new ItemInfo(id, NonEmpty(i["name"].AsString), Long(i["quality"]), Long(i["level"]),
                Long(i["minLevel"]), NonEmpty(i["type"].AsString), NonEmpty(i["subtype"].AsString), Long(i["stack"]),
                NonEmpty(i["equip"].AsString), Long(i["icon"]), Long(i["price"]), Long(i["class"]),
                Long(i["subclass"]), Long(i["bind"]), i["full"].AsBoolean, i["t"].AsInt64));
        }
        var retired = WorldCatalog.Entries(db["retiredInventory"].AsTable)
            .Where(entry => entry.Value.AsBoolean)
            .Select(entry => SpanreedEvent.CharacterName(entry.Key))
            .Where(name => name.Length > 0).ToArray();
        return places.Count == 0 && items.Count == 0 && retired.Length == 0
            ? Empty : new InventoryScan(places, items) { RetiredCharacters = retired };
    }

    private static PlaceScan? ReadPlace(string character, string place, LuaValue value)
    {
        if (value.AsTable is not { } snapshot || snapshot["t"].AsInt64 <= 0) return null;
        var counts = new Dictionary<long, long>();
        foreach (var (key, count) in WorldCatalog.Entries(snapshot["items"].AsTable))
        {
            if (ParseId(key) is long id && count.AsInt64 > 0) counts[id] = count.AsInt64;
        }
        return new PlaceScan(character, place, snapshot["t"].AsInt64, counts);
    }

    internal static long? ParseId(string key) =>
        long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0 ? id : null;

    private static long? Long(LuaValue v) => v.Kind == LuaKind.Number ? v.AsInt64 : null;

    private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
