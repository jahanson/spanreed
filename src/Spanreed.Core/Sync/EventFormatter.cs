using System.Globalization;
using System.Text.Json;

namespace Spanreed.Core.Sync;

public readonly record struct EventText(string Title, string Detail, string Glyph);

/// <summary>Turns events into the one-line text the feed shows. Glyphs are Segoe Fluent Icons code points.</summary>
public static class EventFormatter
{
    public static EventText Describe(SpanreedEvent e) => e.Kind switch
    {
        "login" => new("Logged in", Join($"Level {e.Number("level")}", e.Text("zone"), Money(e.Number("money"))), ""),
        "logout" => new("Logged out", Join(e.Text("zone"), Money(e.Number("money"))), ""),
        "reload" => new(e.Data.TryGetProperty("sync", out var sync) && sync.ValueKind == JsonValueKind.True ? "Synced" : "Reloaded the UI", Join(e.Text("zone"), Money(e.Number("money"))), ""),
        "money" => new(SignedMoney(e.Number("delta") ?? 0), $"Now {Money(e.Number("money"))}", ""),
        "zone" => new($"Entered {e.Text("zone") ?? "a new zone"}", e.Number("map") is long map ? $"Map {map}" : "", ""),
        "level" => new($"Reached level {e.Number("level")}", "", ""),
        "quest_accepted" => new($"Accepted {Quest(e)}", "", ""),
        "quest_done" => new($"Turned in {Quest(e)}", Join(e.Number("xp") is long xp and > 0 ? $"{xp:N0} XP" : null, e.Number("reward") is long r and > 0 ? Money(r) : null), ""),
        "loot" => new($"Looted {e.Text("name") ?? $"item {e.Number("item")}"}{(e.Number("count") is long c and > 1 ? $" x{c}" : "")}", "", ""),
        "death" => new("Died", e.Text("zone") ?? "", ""),
        "probe" => Probe(e),
        _ => new(e.Kind, "", ""),
    };

    // The addon's record of which game APIs this client has; the world catalog is built around it.
    private static EventText Probe(SpanreedEvent e)
    {
        if (!e.Data.TryGetProperty("apis", out var apis) || apis.ValueKind != JsonValueKind.Object) return new("Game API check", "", "");
        int present = 0, total = 0;
        var missing = new List<string>();
        foreach (var api in apis.EnumerateObject())
        {
            total++;
            if (api.Value.ValueKind == JsonValueKind.True) present++;
            else missing.Add(api.Name);
        }
        missing.Sort(StringComparer.Ordinal);
        string title = string.Create(CultureInfo.InvariantCulture, $"Game API check: {present} of {total} present");
        return new(title, missing.Count == 0 ? "Missing: none" : "Missing: " + string.Join(", ", missing), "");
    }

    private static string Quest(SpanreedEvent e)
    {
        string? title = e.Text("title");
        if (e.Number("quest") is long id and > 0)
            return string.IsNullOrWhiteSpace(title) ? $"quest {id}" : $"{title} (#{id})";
        return string.IsNullOrWhiteSpace(title) ? "quest" : title;
    }

    public static string Money(long? copper)
    {
        if (copper is not long c) return "";
        c = Math.Abs(c);
        long gold = c / 10000, silver = c / 100 % 100, cop = c % 100;
        if (gold > 0) return string.Create(CultureInfo.InvariantCulture, $"{gold:N0}g {silver}s {cop}c");
        if (silver > 0) return string.Create(CultureInfo.InvariantCulture, $"{silver}s {cop}c");
        return string.Create(CultureInfo.InvariantCulture, $"{cop}c");
    }

    private static string SignedMoney(long delta) => (delta >= 0 ? "+" : "−") + Money(delta);

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
}
