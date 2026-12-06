using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;

namespace Spanreed.App;

public sealed class FeedItem
{
    public FeedItem(SpanreedEvent e)
    {
        var text = EventFormatter.Describe(e);
        Title = text.Title;
        Glyph = text.Glyph;
        var detail = text.Detail.Length > 0 ? $"{text.Detail}  ·  " : "";
        Detail = $"{detail}{e.Character}";
        TimeText = e.Time.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture);
        Key = $"{e.Source}:{e.Seq}";
        GlyphBrush = (Brush)Application.Current.Resources[e.Kind switch
        {
            "death" => "SrRuby",
            "money" or "level" or "quest_done" => "SrGood",
            "loot" => "SrWarn",
            _ => "SrMuted",
        }];
    }

    public string Key { get; }
    public string Title { get; }
    public string Detail { get; }
    public string TimeText { get; }
    public string Glyph { get; }
    public Brush GlyphBrush { get; }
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
