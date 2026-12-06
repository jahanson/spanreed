using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

namespace Spanreed.App;

/// <summary>
/// One focusable list item: a single event, a run summary, or an event under an expanded summary.
/// </summary>
public sealed class FeedRow : INotifyPropertyChanged
{
    private SpanreedEvent[] _events = [];

    public FeedRow(string key, SpanreedEvent[] newestFirst, FeedRow? parent = null)
    {
        Key = key;
        IsGroup = newestFirst.Length > 1;
        Glyph = EventFormatter.Describe(newestFirst[0]).Glyph;
        GlyphBrush = (Brush)Application.Current.Resources[newestFirst[0].Kind switch
        {
            "death" => "SrRuby",
            "money" or "level" or "quest_done" => "SrGood",
            "loot" => "SrWarn",
            _ => "SrMuted",
        }];
        Update(newestFirst, parent);
    }

    public string Key { get; }
    public FeedRow? Parent { get; private set; }
    public bool ShowIcon => Parent is null;
    public bool ShowRail => Parent is not null;
    public double TitleSize => Parent is null ? 14 : 13;
    public Thickness TextMargin => Parent is null ? new Thickness(0, 9, 0, 9) : new Thickness(0, 5, 0, 5);
    public bool IsGroup { get; }
    public string Glyph { get; }
    public Brush GlyphBrush { get; }
    public string Title { get; private set => Set(ref field, value); } = "";
    public string Detail { get; private set => Set(ref field, value); } = "";
    public string DetailTail { get; private set => Set(ref field, value); } = "";
    public string TimeText { get; private set => Set(ref field, value); } = "";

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
    public void Update(SpanreedEvent[] newestFirst, FeedRow? parent)
    {
        if (Parent != parent)
        {
            Parent = parent;
            // The icon, rail, title size and margins all follow the event's place in the list.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
        if (_events.Length == newestFirst.Length && _events.Length > 0
            && ReferenceEquals(_events[0], newestFirst[0]) && ReferenceEquals(_events[^1], newestFirst[^1])) return;
        _events = newestFirst;
        var newest = newestFirst[0];
        var text = IsGroup ? EventFormatter.DescribeRun(newestFirst) : EventFormatter.Describe(newest);
        Title = text.Title;
        Detail = text.Detail;
        DetailTail = Tail(text, newest.Character);
        TimeText = IsGroup ? $"{Clock(newestFirst[^1].Time)}–{Clock(newest.Time)}" : Clock(newest.Time);
    }

    public void Toggle()
    {
        if (!IsGroup) return;
        IsExpanded = !IsExpanded;
    }

    private static string Clock(DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    // The capped list's "2 more" and the character stay visible as the detail shortens.
    private static string Tail(EventText text, string character)
    {
        string more = text.More.Length > 0 ? $" · {text.More}" : "";
        if (character.Length == 0) return more;
        return text.Detail.Length > 0 || more.Length > 0 ? $"{more}  ·  {character}" : character;
    }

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
    /// A summary keeps its run key. An event keeps its own row even when its run shrinks to individual events.
    /// Children share the outer ListView's keyboard navigation and virtualization with their summaries.
    /// </summary>
    public static void Refresh(ObservableCollection<FeedRow> rows, List<SpanreedEvent> newestFirst, FeedRunKeys runKeys)
    {
        var ranges = FeedGrouping.Group(newestFirst);
        var keys = runKeys.Assign(newestFirst, ranges);
        var present = rows.ToDictionary(row => (row.IsGroup, row.Key));
        int index = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
            SpanreedEvent[] events = newestFirst.GetRange(range.Start, range.Count).ToArray();
            var header = Place(keys[i], events, null);
            if (header.IsExpanded)
            {
                foreach (var e in events) Place(FeedGrouping.KeyOf(e), [e], header);
            }
        }
        while (rows.Count > index) rows.RemoveAt(rows.Count - 1);

        FeedRow Place(string key, SpanreedEvent[] events, FeedRow? parent)
        {
            if (present.TryGetValue((events.Length > 1, key), out var row))
            {
                // Retained events stay in order. Drop obsolete rows before the next match.
                while (rows[index] != row)
                {
                    present.Remove((rows[index].IsGroup, rows[index].Key));
                    rows.RemoveAt(index);
                }
                row.Update(events, parent);
            }
            else
            {
                row = new FeedRow(key, events, parent);
                rows.Insert(index, row);
            }
            index++;
            return row;
        }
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
