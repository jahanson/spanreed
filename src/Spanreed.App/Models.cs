using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

namespace Spanreed.App;

/// <summary>One event as a line: a single feed row, or one line of an expanded run.</summary>
public sealed class FeedItem
{
    public FeedItem(SpanreedEvent e)
    {
        var text = EventFormatter.Describe(e);
        Title = text.Title;
        Glyph = text.Glyph;
        Detail = text.Detail;
        DetailTail = Tail(text, e.Character);
        TimeText = Clock(e.Time);
        Key = KeyOf(e);
        GlyphBrush = BrushFor(e.Kind);
    }

    public string Key { get; }
    public string Title { get; }
    public string Detail { get; }
    public string DetailTail { get; }
    public string TimeText { get; }
    public string Glyph { get; }
    public Brush GlyphBrush { get; }

    public static string KeyOf(SpanreedEvent e) => FeedGrouping.KeyOf(e);

    internal static string Clock(DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    // What follows the detail and must stay visible: a capped list's "2 more", then the character. The detail
    // itself shortens first when the row is narrow.
    internal static string Tail(EventText text, string character)
    {
        string more = text.More.Length > 0 ? $" · {text.More}" : "";
        if (character.Length == 0) return more;
        return text.Detail.Length > 0 || more.Length > 0 ? $"{more}  ·  {character}" : character;
    }

    internal static Brush BrushFor(string kind) => (Brush)Application.Current.Resources[kind switch
    {
        "death" => "SrRuby",
        "money" or "level" or "quest_done" => "SrGood",
        "loot" => "SrWarn",
        _ => "SrMuted",
    }];
}

/// <summary>
/// A live-feed row: one event, or a collapsed run of same-kind events (<see cref="FeedGrouping"/>) that
/// expands to every line. Grouping is display-only; the journal keeps each event.
/// </summary>
public sealed class FeedRow : INotifyPropertyChanged
{
    private SpanreedEvent[] _events = [];

    public FeedRow(string key, SpanreedEvent[] newestFirst)
    {
        Key = key;
        IsGroup = newestFirst.Length > 1;
        Glyph = EventFormatter.Describe(newestFirst[0]).Glyph;
        GlyphBrush = FeedItem.BrushFor(newestFirst[0].Kind);
        Update(newestFirst);
    }

    public string Key { get; }
    public bool IsGroup { get; }
    public string Glyph { get; }
    public Brush GlyphBrush { get; }
    public string Title { get; private set => Set(ref field, value); } = "";
    public string Detail { get; private set => Set(ref field, value); } = "";
    public string DetailTail { get; private set => Set(ref field, value); } = "";
    public string TimeText { get; private set => Set(ref field, value); } = "";
    public ObservableCollection<FeedItem> Lines { get; } = [];

    public bool IsExpanded
    {
        get;
        private set
        {
            if (!Set(ref field, value)) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChevronGlyph)));
        }
    }

    public string ChevronGlyph => IsExpanded ? "\uE70E" : "\uE70D";

    /// <summary>Takes the row's events again, newest first; a run grows at the top as new events arrive.</summary>
    public void Update(SpanreedEvent[] newestFirst)
    {
        if (_events.Length == newestFirst.Length && _events.Length > 0
            && ReferenceEquals(_events[0], newestFirst[0]) && ReferenceEquals(_events[^1], newestFirst[^1])) return;
        _events = newestFirst;
        var newest = newestFirst[0];
        if (IsGroup)
        {
            var text = EventFormatter.DescribeRun(newestFirst);
            Title = text.Title;
            Detail = text.Detail;
            DetailTail = FeedItem.Tail(text, newest.Character);
            TimeText = $"{FeedItem.Clock(newestFirst[^1].Time)}–{FeedItem.Clock(newest.Time)}";
            if (IsExpanded) SyncLines();
        }
        else
        {
            var line = new FeedItem(newest);
            Title = line.Title;
            Detail = line.Detail;
            DetailTail = line.DetailTail;
            TimeText = line.TimeText;
        }
    }

    public void Toggle()
    {
        if (!IsGroup) return;
        IsExpanded = !IsExpanded;
        if (IsExpanded) SyncLines();
        else Lines.Clear();
    }

    private void SyncLines() => FeedRows.Reconcile(Lines, _events, FeedItem.KeyOf, line => line.Key, e => new FeedItem(e), static (_, _) => { });

    // Screen readers read a list item's ToString().
    public override string ToString() => IsGroup
        ? $"{Title}, {Detail}{DetailTail}, {TimeText}, {(IsExpanded ? "expanded" : "collapsed")}"
        : $"{Title}, {Detail}{DetailTail}, {TimeText}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T storage, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

internal static class FeedRows
{
    /// <summary>
    /// Makes <paramref name="rows"/> match <paramref name="desired"/> by key, keeping the row objects (and an
    /// expanded run's state) that are still wanted, so the list animates only what changed.
    /// </summary>
    public static void Reconcile<TRow, TSource>(ObservableCollection<TRow> rows, IReadOnlyList<TSource> desired,
        Func<TSource, string> keyOf, Func<TRow, string> rowKey, Func<TSource, TRow> create, Action<TRow, TSource> update)
    {
        var present = new HashSet<string>(rows.Select(rowKey), StringComparer.Ordinal);
        for (int i = 0; i < desired.Count; i++)
        {
            string key = keyOf(desired[i]);
            if (!present.Contains(key))
            {
                rows.Insert(i, create(desired[i]));
                continue;
            }
            // Rows ahead of the match are no longer wanted here; one that is wanted later is created again.
            while (!string.Equals(rowKey(rows[i]), key, StringComparison.Ordinal))
            {
                present.Remove(rowKey(rows[i]));
                rows.RemoveAt(i);
            }
            update(rows[i], desired[i]);
        }
        while (rows.Count > desired.Count) rows.RemoveAt(rows.Count - 1);
    }
}

public sealed class InstallItem(WowInstall install) : INotifyPropertyChanged
{
    public WowInstall Install { get; } = install;
    public string Name => Install.DisplayName;
    public string Path => Install.FlavorPath;
    public string VersionText => Install.Version.Length > 0 ? $"{Install.Version}  ·  interface {Install.InterfaceVersion}" : "version unknown";

    public string StatusText { get; private set => Set(ref field, value); } = "";
    public string ButtonText { get; private set => Set(ref field, value); } = "Install addon";
    public Brush StatusBrush { get; private set => Set(ref field, value); } = (Brush)Application.Current.Resources["SrMuted"];

    public void Refresh()
    {
        AddonStatus status;
        try { status = AddonFiles.GetStatus(Install); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't read addon: {ex.Message}";
            ButtonText = "Install addon";
            StatusBrush = (Brush)Application.Current.Resources["SrWarn"];
            return;
        }
        if (status.Installed)
        {
            StatusText = $"Addon {status.Version ?? "installed"}";
            ButtonText = "Reinstall";
            StatusBrush = (Brush)Application.Current.Resources["SrGood"];
        }
        else
        {
            StatusText = "Addon not installed";
            ButtonText = "Install addon";
            StatusBrush = (Brush)Application.Current.Resources["SrWarn"];
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T storage, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
