using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Spanreed.Core.Items;
using Spanreed.Core.Sync;
using Windows.UI;

namespace Spanreed.App;

internal static class ItemBrushes
{
    // The game's item quality colors, so names look the way they do in bags and tooltips. The game's rare
    // (#0070DD) and epic (#A335EE) are below 4.5:1 on the card, so those two keep their hue and saturation
    // and gain just enough lightness to pass on a hovered or selected row (#2A2A2E) as well.
    private static readonly Dictionary<long, Brush> Qualities = new()
    {
        [0] = Solid(0x9D, 0x9D, 0x9D),
        [1] = Solid(0xFF, 0xFF, 0xFF),
        [2] = Solid(0x1E, 0xFF, 0x00),
        [3] = Solid(0x23, 0x92, 0xFF),
        [4] = Solid(0xBD, 0x6D, 0xF3),
        [5] = Solid(0xFF, 0x80, 0x00),
        [6] = Solid(0xE6, 0xCC, 0x80),
        [7] = Solid(0x00, 0xCC, 0xFF),
    };

    public static Brush Quality(long? quality) =>
        quality is long q && Qualities.TryGetValue(q, out var brush) ? brush : Resource("SrForeground");

    public static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    private static SolidColorBrush Solid(byte r, byte g, byte b) => new(Color.FromArgb(0xFF, r, g, b));
}

internal static class ItemTimes
{
    /// <summary>"14:02" today, "Dec 4, 14:02" this year, "Dec 4, 2025" before.</summary>
    public static string When(long unixSeconds)
    {
        if (unixSeconds <= 0) return "";
        var time = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime();
        var culture = CultureInfo.CurrentCulture;
        if (time.Date == DateTime.Today) return time.ToString("HH:mm", culture);
        return time.Year == DateTime.Today.Year ? time.ToString("MMM d, HH:mm", culture) : time.ToString("MMM d, yyyy", culture);
    }
}

/// <summary>One search result in the item list.</summary>
public sealed class ItemRow(ItemHit hit)
{
    public ItemHit Hit { get; } = hit;
    public long Id => Hit.Id;
    public string Name => Hit.Name;
    public Brush NameBrush => Hit.Named ? ItemBrushes.Quality(Hit.Quality) : ItemBrushes.Resource("SrMuted");
    public string Subtitle => string.Join(" · ", new[] { Hit.Type, Hit.Subtype }.Where(s => !string.IsNullOrEmpty(s))) is { Length: > 0 } kind
        ? kind : $"#{Hit.Id.ToString(CultureInfo.InvariantCulture)}";
    public string HeldText => Hit.Held > 0 ? Hit.Held.ToString("N0", CultureInfo.CurrentCulture) : "0";
    public Brush HeldBrush => ItemBrushes.Resource(Hit.Held > 0 ? "SrForeground" : "SrMuted");

    // Screen readers read a list item's ToString().
    public override string ToString() => $"{Name}, {Subtitle}, {Hit.Held} held";
}

/// <summary>A row in the item details: a place, a source or a history entry.</summary>
public sealed class ItemLine(string primary, string secondary, string value, Brush? primaryBrush = null)
{
    public string Primary { get; } = primary;
    public string Secondary { get; } = secondary;
    public string Value { get; } = value;
    public Brush PrimaryBrush { get; } = primaryBrush ?? ItemBrushes.Resource("SrForeground");

    public override string ToString() => $"{Primary}, {Secondary}, {Value}";
}

public sealed class ItemFact(string label, string value)
{
    public string Label { get; } = label;
    public string Value { get; } = value;

    public override string ToString() => $"{Label}: {Value}";
}

/// <summary>Everything the details pane shows for one item.</summary>
public sealed class ItemDetailModel
{
    public ItemDetailModel(ItemView view)
    {
        var hit = view.Hit;
        var details = view.Details;
        var culture = CultureInfo.CurrentCulture;
        Id = hit.Id;
        Name = hit.Name;
        NameBrush = hit.Named ? ItemBrushes.Quality(hit.Quality) : ItemBrushes.Resource("SrMuted");
        Subtitle = Join(ItemText.Quality(hit.Quality), hit.Type, hit.Subtype, ItemText.EquipSlot(details?.Equip),
            $"#{hit.Id.ToString(CultureInfo.InvariantCulture)}");
        HeldText = hit.Held.ToString("N0", culture);
        LootedText = view.Looted.ToString("N0", culture);
        PriceText = details?.Price is > 0 ? EventFormatter.Money(details.Price) : details is { Full: true, Price: 0 } ? "No sale" : "Unknown";
        WowheadUri = new Uri($"https://www.wowhead.com/forever/item={hit.Id.ToString(CultureInfo.InvariantCulture)}");

        foreach (var location in view.Locations)
        {
            var place = ItemText.Place(location.Place);
            bool warband = location.Place == InventoryScan.Warband;
            Locations.Add(new ItemLine(warband ? place : location.Holder,
                warband ? $"Scanned {ItemTimes.When(location.Time)}" : $"{place} · scanned {ItemTimes.When(location.Time)}",
                location.Count.ToString("N0", culture)));
        }

        if (details is not null)
        {
            if (details.Level is > 0) Facts.Add(new ItemFact("Item level", details.Level.Value.ToString(culture)));
            if (details.MinLevel is > 0) Facts.Add(new ItemFact("Requires level", details.MinLevel.Value.ToString(culture)));
            if (ItemText.EquipSlot(details.Equip) is { Length: > 0 } slot) Facts.Add(new ItemFact("Equip slot", slot));
            if (details.Stack is > 1) Facts.Add(new ItemFact("Stacks to", details.Stack.Value.ToString("N0", culture)));
            if (ItemText.Bind(details.Bind) is { Length: > 0 } bind) Facts.Add(new ItemFact("Binding", bind));
            if (!details.Full) Facts.Add(new ItemFact("Details", "Waiting for the game to load this item"));
        }
        if (view.FirstSeen > 0) Facts.Add(new ItemFact("First seen", ItemTimes.When(view.FirstSeen)));
        if (hit.LastSeen > 0) Facts.Add(new ItemFact("Last seen", ItemTimes.When(hit.LastSeen)));

        foreach (var source in view.Sources)
        {
            if (source.Kind == "vendor")
            {
                Sources.Add(new ItemLine(source.Name, source.Count > 1 ? $"Vendor · stack of {source.Count}" : "Vendor",
                    source.Price is long price ? EventFormatter.Money(price) : "Special cost"));
            }
            else
            {
                Sources.Add(new ItemLine(source.Name, $"{source.Count.ToString("N0", culture)} looted",
                    source.Rate is double rate ? rate.ToString("P0", culture) : ""));
            }
        }

        foreach (var change in view.History)
        {
            var brush = ItemBrushes.Resource(change.Delta >= 0 ? "SrGood" : "SrRuby");
            var now = $"now {change.Count?.ToString("N0", culture)}";
            var secondary = change.Place switch
            {
                ItemChange.Loot => change.Holder,
                InventoryScan.Warband => now,
                _ => $"{change.Holder} · {now}",
            };
            History.Add(new ItemLine($"{ItemText.Signed(change.Delta)} {ItemText.Place(change.Place)}", secondary, ItemTimes.When(change.Time), brush));
        }
    }

    public long Id { get; }
    public string Name { get; }
    public Brush NameBrush { get; }
    public string Subtitle { get; }
    public string HeldText { get; }
    public string LootedText { get; }
    public string PriceText { get; }
    public Uri WowheadUri { get; }
    public List<ItemLine> Locations { get; } = [];
    public List<ItemFact> Facts { get; } = [];
    public List<ItemLine> Sources { get; } = [];
    public List<ItemLine> History { get; } = [];
    public bool NoLocations => Locations.Count == 0;
    public bool HasSources => Sources.Count > 0;
    public bool NoHistory => History.Count == 0;

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
}
