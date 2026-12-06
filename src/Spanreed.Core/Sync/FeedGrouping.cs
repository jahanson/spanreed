namespace Spanreed.Core.Sync;

/// <summary>One live-feed row: <see cref="Count"/> events starting at <see cref="Start"/>, newest first.</summary>
public readonly record struct FeedRange(int Start, int Count)
{
    /// <summary>True for a collapsed run, which the feed shows as one summary row.</summary>
    public bool IsRun => Count > 1;
}

/// <summary>
/// Display-only grouping for the live feed. A run of more than <see cref="RunThreshold"/> consecutive events of
/// the same kind for the same character shows as one summary row that expands to every line. The journal and
/// the upload keep each event; nothing here drops data.
/// </summary>
public static class FeedGrouping
{
    /// <summary>Runs longer than this collapse; a run of exactly this many stays as separate rows.</summary>
    public const int RunThreshold = 5;

    /// <summary>Splits events, newest first, into rows. Every event lands in exactly one row, in order.</summary>
    public static List<FeedRange> Group(IReadOnlyList<SpanreedEvent> newestFirst)
    {
        var rows = new List<FeedRange>();
        int start = 0;
        while (start < newestFirst.Count)
        {
            int end = start + 1;
            while (end < newestFirst.Count && SameRun(newestFirst[start], newestFirst[end])) end++;
            int length = end - start;
            if (length > RunThreshold) rows.Add(new FeedRange(start, length));
            else
            {
                for (int i = start; i < end; i++) rows.Add(new FeedRange(i, 1));
            }
            start = end;
        }
        return rows;
    }

    /// <summary>
    /// Same kind, same character and the same addon source: a character name alone can repeat across game
    /// flavors or accounts, and a gold run's balances must come from one stream.
    /// </summary>
    public static bool SameRun(SpanreedEvent a, SpanreedEvent b) =>
        string.Equals(a.Kind, b.Kind, StringComparison.Ordinal)
        && string.Equals(a.Character, b.Character, StringComparison.Ordinal)
        && string.Equals(a.Source, b.Source, StringComparison.Ordinal);

    /// <summary>An event's identity: its addon source and sequence number.</summary>
    public static string KeyOf(SpanreedEvent e) => $"{e.Source}:{e.Seq}";
}

/// <summary>
/// Gives each feed row a key that lasts. A single event's key is its own. A collapsed run keeps the key it was
/// first given while new events join it at the top and the feed limit drops its oldest events at the bottom,
/// so the app keeps the run's row, and whether it is expanded, across refreshes.
/// </summary>
public sealed class FeedRunKeys
{
    private Dictionary<string, string> _runOf = new(StringComparer.Ordinal);

    /// <summary>Carry the tail run's key forward even when one ingest batch evicts every previously visible event.</summary>
    public void OnEvicted(SpanreedEvent evicted, SpanreedEvent oldestRetained)
    {
        if (_runOf.Remove(FeedGrouping.KeyOf(evicted), out var key) && FeedGrouping.SameRun(evicted, oldestRetained))
            _runOf[FeedGrouping.KeyOf(oldestRetained)] = key;
    }

    /// <summary>Keys for <paramref name="rows"/> (from <see cref="FeedGrouping.Group"/>), in the same order.</summary>
    public string[] Assign(IReadOnlyList<SpanreedEvent> newestFirst, IReadOnlyList<FeedRange> rows)
    {
        var keys = new string[rows.Count];
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            if (!row.IsRun)
            {
                keys[r] = FeedGrouping.KeyOf(newestFirst[row.Start]);
                continue;
            }
            // The oldest member carries the previous row key while the run continues.
            string oldest = FeedGrouping.KeyOf(newestFirst[row.Start + row.Count - 1]);
            string key = _runOf.TryGetValue(oldest, out var earlier) && taken.Add(earlier) ? earlier : "run:" + oldest;
            taken.Add(key);
            keys[r] = key;
            for (int i = row.Start; i < row.Start + row.Count; i++) next[FeedGrouping.KeyOf(newestFirst[i])] = key;
        }
        _runOf = next;
        return keys;
    }
}
