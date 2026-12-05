using System.Globalization;

namespace Spanreed.Core.Sync;

public readonly record struct EventText(string Title, string Detail, string Glyph);

/// <summary>Turns events into the one-line text the feed shows. Glyphs are Segoe Fluent Icons code points.</summary>
public static class EventFormatter
{
    public static EventText Describe(SpanreedEvent e) => e.Kind switch
    {
        "login" => new("Logged in", Join($"Level {e.Number("level")}", e.Text("zone"), Money(e.Number("money"))), ""),
        "logout" => new("Logged out", Join(e.Text("zone"), Money(e.Number("money"))), ""),
        "money" => new(SignedMoney(e.Number("delta") ?? 0), $"Now {Money(e.Number("money"))}", ""),
        "zone" => new($"Entered {e.Text("zone") ?? "a new zone"}", e.Number("map") is long map ? $"Map {map}" : "", ""),
        "level" => new($"Reached level {e.Number("level")}", "", ""),
        "quest_accepted" => new($"Accepted {Quest(e)}", "", ""),
        "quest_done" => new($"Turned in {Quest(e)}", Join(e.Number("xp") is long xp and > 0 ? $"{xp:N0} XP" : null, e.Number("reward") is long r and > 0 ? Money(r) : null), ""),
        "loot" => new($"Looted {e.Text("name") ?? $"item {e.Number("item")}"}{(e.Number("count") is long c and > 1 ? $" x{c}" : "")}", "", ""),
        "death" => new("Died", e.Text("zone") ?? "", ""),
        _ => new(e.Kind, "", ""),
    };

    private static string Quest(SpanreedEvent e) => e.Text("title") ?? $"quest {e.Number("quest")}";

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
