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

    public static bool SameRun(SpanreedEvent a, SpanreedEvent b) =>
        string.Equals(a.Kind, b.Kind, StringComparison.Ordinal) && string.Equals(a.Character, b.Character, StringComparison.Ordinal);
}
