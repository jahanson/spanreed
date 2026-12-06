using System.Text.Json.Serialization;
using Spanreed.Core.Sync;

namespace Spanreed.Core.Items;

/// <summary>
/// Every item the addon has seen, where each one is now, and how its counts changed. It is built from the
/// addon's inventory snapshots and the journal's loot events, and saved as items.json beside the journal.
/// A newer snapshot of a place replaces the older one; the difference between the two becomes history.
/// </summary>
public sealed class ItemDatabase
{
    /// <summary>The most history entries kept per item; the oldest are dropped first.</summary>
    public const int HistoryLimit = 100;

    public int Schema { get; set; } = 1;
    public Dictionary<long, ItemRecord> Items { get; set; } = [];
    /// <summary>Keyed by <see cref="CharacterKey"/> or <see cref="WarbandKey"/>.</summary>
    public Dictionary<string, HolderRecord> Holders { get; set; } = [];
    /// <summary>Older files may still report a first-name-only holder the addon has since retired.</summary>
    public HashSet<string> RetiredHolders { get; set; } = [];
    /// <summary>
    /// The highest event sequence number read for loot, per addon install id. It is saved with the data, so
    /// a crash can never count a loot event twice or skip it.
    /// </summary>
    public Dictionary<string, long> LootMerged { get; set; } = [];

    public static string CharacterKey(string flavor, string character) => flavor + "|" + character;

    /// <summary>
    /// The warband bank belongs to the Battle.net account, which WTF names its account folders after
    /// ("ID#1", "ID#2" for each game license), so every license's addon reports the same bank.
    /// </summary>
    public static string WarbandKey(string flavor, string account)
    {
        int hash = account.IndexOf('#', StringComparison.Ordinal);
        return flavor + "|" + InventoryScan.Warband + "|" + (hash > 0 ? account[..hash] : account);
    }

    // Set by any change to saved state, including ones that change no item: a new or empty snapshot, a newer
    // scan with the same counts, or a loot watermark moved past other events.
    private bool _modified;

    /// <summary>Merges one addon file's inventory snapshots, item details and loot events.</summary>
    /// <returns>
    /// How many items changed (new details, new counts or new loot), and whether anything that items.json
    /// keeps changed, which can be true with no item changed.
    /// </returns>
    public ItemMerge Merge(string source, string account, string flavor, InventoryScan scan, IEnumerable<SpanreedEvent> events)
    {
        _modified = false;
        var changed = new HashSet<long>();
        MergeDetails(scan.Items, changed);
        foreach (var character in scan.RetiredCharacters)
        {
            var key = CharacterKey(flavor, character);
            _modified |= RetiredHolders.Add(key);
            if (Holders.Remove(key, out var retired))
            {
                foreach (var place in retired.Places.Values) changed.UnionWith(place.Items.Keys);
            }
        }
        foreach (var place in scan.Places)
        {
            var key = place.Place == InventoryScan.Warband ? WarbandKey(flavor, account) : CharacterKey(flavor, place.Character);
            if (!RetiredHolders.Contains(key)) MergePlace(key, flavor, place, changed);
        }
        MergeLoot(events, changed, source);
        return new ItemMerge(changed.Count, _modified || changed.Count > 0);
    }

    /// <summary>
    /// Reads loot from journal events that were recorded before this database existed. Events of an addon
    /// install already merged are skipped, so this may run with any mix of old and new events, and an event
    /// the journal holds twice counts once.
    /// </summary>
    public ItemMerge MergeLoot(IEnumerable<SpanreedEvent> events)
    {
        _modified = false;
        var changed = new HashSet<long>();
        MergeLoot(events, changed);
        return new ItemMerge(changed.Count, _modified || changed.Count > 0);
    }

    private void MergeDetails(IReadOnlyList<ItemInfo> items, HashSet<long> changed)
    {
        foreach (var info in items)
        {
            var record = Record(info.Id);
            _modified |= record.Seen(info.Time);
            var known = record.Details;
            // Full details replace anything older; a bag slot's partial view only stands in until then.
            bool newer = known is null
                || (info.Full && (!known.Full || info.Time > known.Time))
                || (!known.Full && !info.Full && info.Time > known.Time && info.Name is not null);
            if (!newer) continue;
            record.Details = info;
            _modified = true;
            changed.Add(info.Id);
        }
    }

    private void MergePlace(string key, string flavor, PlaceScan scan, HashSet<long> changed)
    {
        if (!Holders.TryGetValue(key, out var holder))
        {
            _modified = true;
            Holders[key] = holder = new HolderRecord
            {
                Name = scan.Place == InventoryScan.Warband ? "Warband bank" : scan.Character,
                Flavor = flavor,
                Warband = scan.Place == InventoryScan.Warband,
            };
        }
        holder.Places.TryGetValue(scan.Place, out var previous);
        if (previous is not null && scan.Time <= previous.Time) return;

        foreach (var (id, count) in scan.Counts)
        {
            var record = Record(id);
            record.Seen(scan.Time);
            long before = previous?.Items.GetValueOrDefault(id) ?? 0;
            if (count == before) continue;
            changed.Add(id);
            // The first scan of a place is its starting point, not a change.
            if (previous is not null) record.Add(new ItemChange(scan.Time, key, scan.Place, count - before, count));
        }
        if (previous is not null)
        {
            foreach (var (id, before) in previous.Items)
            {
                if (scan.Counts.ContainsKey(id)) continue;
                Record(id).Add(new ItemChange(scan.Time, key, scan.Place, -before, 0));
                changed.Add(id);
            }
        }
        holder.Places[scan.Place] = new PlaceRecord(scan.Time, new Dictionary<long, long>(scan.Counts), scan.By);
        _modified = true;
    }

    private void MergeLoot(IEnumerable<SpanreedEvent> events, HashSet<long> changed, string? fileSource = null)
    {
        // Journal days may interleave installs and contain older sequences after newer ones. Keep only
        // sequence numbers during replay so each parsed event and its JSON can be released immediately.
        var sources = new Dictionary<string, LootSequences>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            string source = fileSource ?? e.Source;
            if (e.Seq <= LootMerged.GetValueOrDefault(source)) continue;
            if (!sources.TryGetValue(source, out var sequences)) sources[source] = sequences = new();
            if (!sequences.Add(e.Seq)) continue;
            if (e.Kind != "loot" || e.Number("item") is not long id || id <= 0) continue;
            long count = e.Number("count") is long n && n > 0 ? n : 1;
            long time = e.Time.ToUnixTimeSeconds();
            var record = Record(id);
            record.Looted += count;
            record.Seen(time);
            if (record.Details is null && e.Text("name") is { Length: > 0 } name)
                record.Details = new ItemInfo(id, name, Time: time);
            record.Add(new ItemChange(time, CharacterKey(e.Flavor, e.Character), ItemChange.Loot, count, null));
            changed.Add(id);
        }
        foreach (var (source, sequences) in sources)
        {
            LootMerged[source] = sequences.Highest;
            _modified = true;
        }
    }

    // Save one bit per sequence in a block of 64. Gaps (including those before the first journal entry)
    // need no storage, and a duplicate in any file is recognized regardless of the replay order.
    private sealed class LootSequences
    {
        private readonly Dictionary<long, ulong> _blocks = [];
        public long Highest { get; private set; }

        public bool Add(long sequence)
        {
            long block = sequence / 64;
            ulong bit = 1UL << (int)(sequence % 64);
            ulong seen = _blocks.GetValueOrDefault(block);
            if ((seen & bit) != 0) return false;
            _blocks[block] = seen | bit;
            Highest = Math.Max(Highest, sequence);
            return true;
        }
    }

    private ItemRecord Record(long id)
    {
        if (!Items.TryGetValue(id, out var record)) Items[id] = record = new ItemRecord { Id = id };
        return record;
    }

    /// <summary>How many of each item every holder has now, summed over their places.</summary>
    public Dictionary<long, long> HeldCounts()
    {
        var held = new Dictionary<long, long>();
        foreach (var holder in Holders.Values)
        {
            foreach (var place in holder.Places.Values)
            {
                foreach (var (id, count) in place.Items) held[id] = held.GetValueOrDefault(id) + count;
            }
        }
        return held;
    }
}

/// <param name="Items">How many items changed: new details, new counts or new loot.</param>
/// <param name="Modified">Whether anything items.json keeps changed, even with no item changed.</param>
public readonly record struct ItemMerge(int Items, bool Modified);

public sealed class ItemRecord : IJsonOnDeserialized
{
    public long Id { get; set; }
    public ItemInfo? Details { get; set; }
    /// <summary>The first and latest observation in item details, inventory or loot, in Unix seconds.</summary>
    public long FirstSeen { get; set; }
    public long LastSeen { get; set; }
    /// <summary>The total count looted, from the journal's loot events.</summary>
    public long Looted { get; set; }
    /// <summary>Oldest first, at most <see cref="ItemDatabase.HistoryLimit"/> entries.</summary>
    public List<ItemChange> History { get; set; } = [];

    // Older items.json files did not include the metadata observation in their first/last seen dates.
    void IJsonOnDeserialized.OnDeserialized() => Seen(Details?.Time ?? 0);

    internal bool Seen(long time)
    {
        if (time <= 0 || (FirstSeen > 0 && FirstSeen <= time && time <= LastSeen)) return false;
        FirstSeen = FirstSeen == 0 ? time : Math.Min(FirstSeen, time);
        LastSeen = Math.Max(LastSeen, time);
        return true;
    }

    internal void Add(ItemChange change)
    {
        // Loot events and scans arrive in separate batches, so insert by time rather than append.
        int index = History.Count;
        while (index > 0 && History[index - 1].Time > change.Time) index--;
        History.Insert(index, change);
        if (History.Count > ItemDatabase.HistoryLimit) History.RemoveRange(0, History.Count - ItemDatabase.HistoryLimit);
    }
}

/// <summary>A change to an item: a place's count moved by <see cref="Delta"/> to <see cref="Count"/>, or a loot.</summary>
/// <param name="Holder">The holder's key in <see cref="ItemDatabase.Holders"/>.</param>
/// <param name="Place">"bags", "bank", "equipped", "warband" or <see cref="Loot"/>.</param>
/// <param name="Count">The place's count after the change; null for loot.</param>
public sealed record ItemChange(long Time, string Holder, string Place, long Delta, long? Count)
{
    public const string Loot = "loot";
}

public sealed class HolderRecord
{
    /// <summary>The character's name, or "Warband bank".</summary>
    public string Name { get; set; } = "";
    public string Flavor { get; set; } = "";
    public bool Warband { get; set; }
    /// <summary>The latest snapshot of each place: "bags", "bank", "equipped" or "warband".</summary>
    public Dictionary<string, PlaceRecord> Places { get; set; } = [];
}

/// <param name="By">For the warband bank, the character who had the bank open.</param>
public sealed record PlaceRecord(long Time, Dictionary<long, long> Items, string? By = null);

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ItemDatabase))]
internal sealed partial class ItemsJson : JsonSerializerContext;
