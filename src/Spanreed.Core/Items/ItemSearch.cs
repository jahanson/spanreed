using System.Globalization;
using Spanreed.Core.Catalog;

namespace Spanreed.Core.Items;

/// <summary>One search result.</summary>
/// <param name="Held">How many every character and the warband bank have now.</param>
public sealed record ItemHit(long Id, string Name, bool Named, long? Quality, string? Type, string? Subtype, long Held, long LastSeen);

public sealed record ItemSearchResult(IReadOnlyList<ItemHit> Hits, int Total);

/// <summary>Where some of an item is now.</summary>
/// <param name="Time">When that place was scanned, in Unix seconds.</param>
public sealed record ItemLocation(string Holder, string Place, long Count, long Time);

/// <summary>A history entry with the holder's display name.</summary>
public sealed record ItemHistoryEntry(long Time, string Holder, string Place, long Delta, long? Count);

/// <summary>Where the world catalog saw the item: a loot source or a vendor.</summary>
/// <param name="Rate">For loot, the share of opens that dropped it; null for vendors.</param>
/// <param name="Price">For vendors, the price in copper; null for loot.</param>
public sealed record ItemSource(string Kind, string Name, long Count, double? Rate, long? Price);

/// <summary>Everything known about one item, copied so it can be read on any thread.</summary>
public sealed record ItemView(
    ItemHit Hit,
    ItemInfo? Details,
    long FirstSeen,
    long Looted,
    IReadOnlyList<ItemLocation> Locations,
    IReadOnlyList<ItemHistoryEntry> History,
    IReadOnlyList<ItemSource> Sources);

/// <summary>Searches the item database by name, ID ("2589" or "#2589"), type or subtype.</summary>
public static class ItemSearch
{
    public const int DefaultLimit = 200;
    private static readonly char[] WordBreaks = [' ', '-', '\'', ':', ',', '(', ')', '"'];

    /// <summary>
    /// With an empty query, every item, most recently seen first. Otherwise every item whose name, type or
    /// subtype contains each word of the query, best match first: the exact name, then names that start with
    /// the query, then names with a word starting with each query word, then names containing them, then type
    /// matches; ties go to the item held in the largest number, then by name.
    /// </summary>
    public static ItemSearchResult Search(ItemDatabase db, string? query, bool heldOnly = false, int limit = DefaultLimit)
    {
        var held = db.HeldCounts();
        var text = Normalize(query);
        var matches = new List<(int Rank, ItemHit Hit)>();

        if (ParseIdQuery(text) is long wanted)
        {
            if (db.Items.TryGetValue(wanted, out var record) && Hit(record, held) is { } hit && (!heldOnly || hit.Held > 0))
                matches.Add((0, hit));
        }
        else
        {
            var words = text.Length == 0 ? [] : text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var record in db.Items.Values)
            {
                var hit = Hit(record, held);
                if (heldOnly && hit.Held <= 0) continue;
                int rank = words.Length == 0 ? 0 : Rank(hit, text, words);
                if (rank >= 0) matches.Add((rank, hit));
            }
        }

        matches.Sort(text.Length == 0 ? CompareRecent : CompareRelevance);
        var hits = new List<ItemHit>(Math.Min(limit, matches.Count));
        for (int i = 0; i < matches.Count && i < limit; i++) hits.Add(matches[i].Hit);
        return new ItemSearchResult(hits, matches.Count);
    }

    /// <summary>Everything known about one item, or null if it was never seen.</summary>
    public static ItemView? View(ItemDatabase db, long id, WorldCatalog? catalog = null)
    {
        if (!db.Items.TryGetValue(id, out var record)) return null;
        var hit = Hit(record, db.HeldCounts());

        var locations = new List<ItemLocation>();
        foreach (var holder in db.Holders.Values)
        {
            foreach (var (place, snapshot) in holder.Places)
            {
                if (snapshot.Items.TryGetValue(id, out long count) && count > 0)
                    locations.Add(new ItemLocation(holder.Name, place, count, snapshot.Time));
            }
        }
        locations.Sort(static (a, b) =>
        {
            int byCount = b.Count.CompareTo(a.Count);
            return byCount != 0 ? byCount : string.Compare(a.Holder, b.Holder, StringComparison.OrdinalIgnoreCase);
        });

        var history = new List<ItemHistoryEntry>(record.History.Count);
        for (int i = record.History.Count - 1; i >= 0; i--)
        {
            var change = record.History[i];
            history.Add(new ItemHistoryEntry(change.Time, HolderName(db, change.Holder), change.Place, change.Delta, change.Count));
        }

        return new ItemView(hit, record.Details, record.FirstSeen, record.Looted, locations, history, Sources(catalog, id));
    }

    private static List<ItemSource> Sources(WorldCatalog? catalog, long id)
    {
        var sources = new List<ItemSource>();
        if (catalog is null) return sources;
        var key = id.ToString(CultureInfo.InvariantCulture);
        foreach (var (lootKey, loot) in catalog.Loot)
        {
            if (!loot.Items.TryGetValue(key, out var drop) || drop.Drops <= 0) continue;
            double? rate = loot.Opens > 0 ? Math.Min(1, (double)drop.Drops / loot.Opens) : null;
            sources.Add(new ItemSource("loot", LootSourceName(catalog, lootKey), drop.Total, rate, null));
        }
        foreach (var (npcId, vendor) in catalog.Vendors)
        {
            if (vendor.Items.TryGetValue(key, out var sold))
                sources.Add(new ItemSource("vendor", NpcName(catalog, npcId), sold.Stack ?? 1, null, sold.ExtendedCost ? null : sold.Price));
        }
        sources.Sort(static (a, b) =>
        {
            int byKind = string.CompareOrdinal(a.Kind, b.Kind);
            if (byKind != 0) return byKind;
            int byRate = (b.Rate ?? 0).CompareTo(a.Rate ?? 0);
            return byRate != 0 ? byRate : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return sources;
    }

    /// <summary>"npc:299" is the NPC's name, "object:1617" an object, and "|Skinning" names the opening spell.</summary>
    internal static string LootSourceName(WorldCatalog catalog, string key)
    {
        int bar = key.IndexOf('|', StringComparison.Ordinal);
        var target = bar >= 0 ? key[..bar] : key;
        var spell = bar >= 0 ? key[(bar + 1)..] : null;
        int colon = target.IndexOf(':', StringComparison.Ordinal);
        var kind = colon > 0 ? target[..colon] : target;
        var id = colon > 0 ? target[(colon + 1)..] : "";
        var name = kind switch
        {
            "npc" => NpcName(catalog, id),
            "object" => "Object " + id,
            _ => target,
        };
        return spell is { Length: > 0 } ? $"{name} ({spell})" : name;
    }

    private static string NpcName(WorldCatalog catalog, string id) =>
        catalog.Npcs.TryGetValue(id, out var npc) && npc.Name is { Length: > 0 } name ? name : "NPC " + id;

    private static string HolderName(ItemDatabase db, string key) =>
        db.Holders.TryGetValue(key, out var holder) ? holder.Name
        : key.LastIndexOf('|') is int bar and >= 0 ? key[(bar + 1)..] : key;

    private static ItemHit Hit(ItemRecord record, Dictionary<long, long> held)
    {
        var details = record.Details;
        bool named = details?.Name is { Length: > 0 };
        return new ItemHit(record.Id, named ? details!.Name! : "Item " + record.Id.ToString(CultureInfo.InvariantCulture), named,
            details?.Quality, details?.Type, details?.Subtype, held.GetValueOrDefault(record.Id), record.LastSeen);
    }

    /// <summary>0 = exact name, 1 = name prefix, 2 = word prefixes, 3 = name contains, 4 = type or subtype, -1 = no match.</summary>
    private static int Rank(ItemHit hit, string text, string[] words)
    {
        var name = hit.Named ? hit.Name : "";
        if (name.Equals(text, StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 1;
        var nameWords = name.Split(WordBreaks, StringSplitOptions.RemoveEmptyEntries);
        if (words.All(w => nameWords.Any(n => n.StartsWith(w, StringComparison.OrdinalIgnoreCase)))) return 2;
        if (words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) return 3;
        var all = string.Join(' ', name, hit.Type ?? "", hit.Subtype ?? "");
        return words.All(w => all.Contains(w, StringComparison.OrdinalIgnoreCase)) ? 4 : -1;
    }

    private static int CompareRelevance((int Rank, ItemHit Hit) a, (int Rank, ItemHit Hit) b)
    {
        int c = a.Rank.CompareTo(b.Rank);
        if (c == 0) c = b.Hit.Held.CompareTo(a.Hit.Held);
        return c != 0 ? c : CompareName(a.Hit, b.Hit);
    }

    private static int CompareRecent((int Rank, ItemHit Hit) a, (int Rank, ItemHit Hit) b)
    {
        int c = b.Hit.LastSeen.CompareTo(a.Hit.LastSeen);
        return c != 0 ? c : CompareName(a.Hit, b.Hit);
    }

    private static int CompareName(ItemHit a, ItemHit b)
    {
        int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }

    private static string Normalize(string? query) =>
        string.Join(' ', (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static long? ParseIdQuery(string text)
    {
        var digits = text.StartsWith('#') ? text[1..] : text;
        return digits.Length is > 0 and <= 10 && digits.All(char.IsAsciiDigit)
            && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0 ? id : null;
    }
}
