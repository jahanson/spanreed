using System.Globalization;
using System.Text.Json;

namespace Spanreed.Core.Sync;

/// <summary>
/// A feed line's text. <see cref="More"/> ("2 more") belongs after <see cref="Detail"/> when a run's list was
/// capped; the app keeps it visible and shortens the list instead.
/// </summary>
public readonly record struct EventText(string Title, string Detail, string Glyph, string More = "");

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

    /// <summary>
    /// The summary row for a collapsed run of same-kind events (see <see cref="FeedGrouping"/>), given newest
    /// first as the feed lists them.
    /// </summary>
    public static EventText DescribeRun(IReadOnlyList<SpanreedEvent> newestFirst)
    {
        var newest = newestFirst[0];
        int n = newestFirst.Count;
        string glyph = Describe(newest).Glyph;
        string count = n.ToString("N0", CultureInfo.InvariantCulture);
        return newest.Kind switch
        {
            "money" => MoneyRun(newestFirst, count, glyph),
            "loot" => Listed($"Looted {count} times", Tally(newestFirst), glyph),
            "zone" => Listed($"Changed zones {count} times", FirstSeen(newestFirst, e => e.Text("zone")), glyph),
            "quest_accepted" => Listed($"Accepted {count} quests", FirstSeen(newestFirst, Quest), glyph),
            "quest_done" => new($"Turned in {count} quests", Join(
                Sum(newestFirst, "xp") is long xp and > 0 ? string.Create(CultureInfo.InvariantCulture, $"{xp:N0} XP") : null,
                Sum(newestFirst, "reward") is long r and > 0 ? Money(r) : null), glyph),
            "death" => Listed($"Died {count} times", FirstSeen(newestFirst, e => e.Text("zone")), glyph),
            "reload" => ReloadRun(newestFirst, count, glyph),
            _ => new($"{count} {newest.Kind} events", $"Latest: {Describe(newest).Title}", glyph),
        };
    }

    // Net change over the run, and the balance before its first change and after its last.
    private static EventText MoneyRun(IReadOnlyList<SpanreedEvent> newestFirst, string count, string glyph)
    {
        var oldest = newestFirst[^1];
        string range = oldest.Number("money") is long last && oldest.Number("delta") is long firstDelta
            && newestFirst[0].Number("money") is long now
            ? $"{Money(last - firstDelta)} → {Money(now)}"
            : "";
        return new($"{count} gold changes, net {SignedMoney(Sum(newestFirst, "delta"))}", range, glyph);
    }

    private static EventText ReloadRun(IReadOnlyList<SpanreedEvent> newestFirst, string count, string glyph)
    {
        int synced = newestFirst.Count(e => e.Data.TryGetProperty("sync", out var s) && s.ValueKind == JsonValueKind.True);
        var newest = newestFirst[0];
        string place = Join(newest.Text("zone"), Money(newest.Number("money")));
        if (synced == newestFirst.Count) return new($"Synced {count} times", place, glyph);
        string from = synced > 0 ? string.Create(CultureInfo.InvariantCulture, $"{synced} from /spanreed sync") : "";
        return new($"Reloaded the UI {count} times", Join(from, place), glyph);
    }

    private static EventText Listed(string title, (string List, string More) items, string glyph) => new(title, items.List, glyph, items.More);

    private static long Sum(IReadOnlyList<SpanreedEvent> events, string field)
    {
        long total = 0;
        foreach (var e in events) total += e.Number(field) ?? 0;
        return total;
    }

    private const int RunListLimit = 3;

    // Item totals across the run, largest first; ties keep the order they were first looted.
    private static (string List, string More) Tally(IReadOnlyList<SpanreedEvent> newestFirst)
    {
        var items = newestFirst.Reverse().GroupBy(e =>
        {
            long? id = e.Number("item");
            return (Id: id, LegacyName: id is null ? e.Text("name") : null);
        });
        var totals = items.Select(item =>
        {
            string name = item.Select(e => e.Text("name")).FirstOrDefault(n => !string.IsNullOrEmpty(n))
                ?? $"item {item.Key.Id}";
            long count = item.Sum(e => e.Number("count") is long c and > 0 ? c : 1);
            return (item.Key.Id, Name: name, Count: count);
        }).ToList();
        var sharedNames = totals.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var ranked = totals.OrderByDescending(t => t.Count).Select(t =>
        {
            string label = t.Id is long id && sharedNames.Contains(t.Name)
                ? string.Create(CultureInfo.InvariantCulture, $"{t.Name} (#{id})") : t.Name;
            return t.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $"{label} x{t.Count}") : label;
        });
        return Capped(ranked.ToList());
    }

    // Distinct values in the order they first appeared (oldest first).
    private static (string List, string More) FirstSeen(IReadOnlyList<SpanreedEvent> newestFirst, Func<SpanreedEvent, string?> value)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        for (int i = newestFirst.Count - 1; i >= 0; i--)
        {
            if (value(newestFirst[i]) is { Length: > 0 } v && seen.Add(v)) list.Add(v);
        }
        return Capped(list);
    }

    private static (string List, string More) Capped(List<string> items) => items.Count <= RunListLimit
        ? (Join([.. items]), "")
        : (Join([.. items.Take(RunListLimit)]), string.Create(CultureInfo.InvariantCulture, $"{items.Count - RunListLimit} more"));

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
