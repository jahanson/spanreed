using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spanreed.Core.Sync;
using Spanreed.Core.Wow;
using Windows.Graphics;

namespace Spanreed.App;

public sealed partial class MainWindow : Window
{
    private const int FeedLimit = 500;
    private readonly SyncEngine _engine;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _clock;
    private readonly HashSet<string> _characters = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastSync;
    private int _today;
    private bool _started;

    public ObservableCollection<FeedItem> Feed { get; } = [];
    public ObservableCollection<InstallItem> Installs { get; } = [];

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // AppWindow sizes are physical pixels; scale the design size by the monitor's DPI once XAML knows it.
        Root.Loaded += (_, _) =>
        {
            double scale = Root.XamlRoot.RasterizationScale;
            AppWindow.Resize(new SizeInt32((int)(1180 * scale), (int)(780 * scale)));
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = (int)(940 * scale);
                presenter.PreferredMinimumHeight = (int)(600 * scale);
            }
        };

        _ui = DispatcherQueue.GetForCurrentThread();
        _engine = new SyncEngine(SpanreedPaths.Default());
        _engine.Ingested += r => _ui.TryEnqueue(() => OnIngested(r));
        _engine.Problem += m => _ui.TryEnqueue(() => ShowNotice(InfoBarSeverity.Warning, "Sync problem", m));
        EndpointBox.Text = _engine.Settings.Endpoint ?? "";

        _clock = _ui.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(20);
        _clock.Tick += (_, _) => UpdateStats();

        Activated += OnFirstActivated;
        Closed += (_, _) =>
        {
            _clock.Stop();
            _engine.Dispose();
        };
    }

    private async void OnFirstActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_started) return;
        _started = true;
        _clock.Start();

        // Disk work off the UI thread; the window paints first.
        var (installs, recent) = await Task.Run(() => (_engine.Discover(), _engine.Journal.ReadRecent(200)));
        foreach (var e in recent) AddEvent(e, countToday: true);
        ShowInstalls(installs);
        UpdateStats();
        try
        {
            await Task.Run(() => _engine.StartAsync());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice(InfoBarSeverity.Error, "Couldn't watch the game folder", e.Message);
        }
        SetListening();
    }

    private void ShowInstalls(IReadOnlyList<WowInstall> installs)
    {
        Installs.Clear();
        foreach (var install in installs)
        {
            var item = new InstallItem(install);
            item.Refresh();
            Installs.Add(item);
        }
        NoInstallsText.Visibility = installs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetListening()
    {
        if (Installs.Count == 0)
        {
            StatusTitle.Text = "No game found";
            StatusDetail.Text = "Add your World of Warcraft folder on the left.";
            PulseDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SrWarn"];
            PulseStoryboard.Stop();
            return;
        }
        var install = Installs[0].Install;
        StatusTitle.Text = "Listening";
        StatusDetail.Text = install.Build.Length > 0
            ? $"{install.DisplayName} build {install.Build}. Picks up SpanreedDB at every /reload and logout."
            : $"{install.DisplayName}. Picks up SpanreedDB at every /reload and logout.";
        PulseDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SrGood"];
        PulseStoryboard.Begin();
    }

    private void OnIngested(IngestResult result)
    {
        _lastSync = DateTimeOffset.Now;
        foreach (var e in result.NewEvents) AddEvent(e, countToday: true);
        if (result.UploadError is { } error)
            ShowNotice(InfoBarSeverity.Warning, "Upload failed", $"{error}. Events stay in the addon until the endpoint accepts them.");
        else if (result.NewEvents.Count > 0 || result.CatalogGenerations > 0)
        {
            var parts = new List<string>(2);
            if (result.NewEvents.Count > 0)
                parts.Add($"Synced {result.NewEvents.Count} new event{(result.NewEvents.Count == 1 ? "" : "s")} from {result.Account}. Acknowledged through #{result.Ack}.");
            if (result.CatalogGenerations > 0)
                parts.Add($"Merged {result.CatalogGenerations} catalog session{(result.CatalogGenerations == 1 ? "" : "s")} ({_engine.Catalog.Npcs.Count} NPCs known).");
            StatusDetail.Text = string.Join(" ", parts);
        }
        UpdateStats();
    }

    private void AddEvent(SpanreedEvent e, bool countToday)
    {
        var item = new FeedItem(e);
        if (!_keys.Add(item.Key)) return;
        Feed.Insert(0, item);
        if (Feed.Count > FeedLimit)
        {
            _keys.Remove(Feed[^1].Key);
            Feed.RemoveAt(Feed.Count - 1);
        }
        if (e.Character.Length > 0) _characters.Add(e.Character);
        if (countToday && e.Time.ToLocalTime().Date == DateTime.Today) _today++;
    }

    private void UpdateStats()
    {
        TodayValue.Text = _today.ToString(System.Globalization.CultureInfo.CurrentCulture);
        CharactersValue.Text = _characters.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        LastSyncValue.Text = _lastSync is { } t ? Relative(DateTimeOffset.Now - t) : "Never";
        FeedCount.Text = Feed.Count == 0 ? "" : $"{Feed.Count} shown";
        EmptyState.Visibility = Feed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Relative(TimeSpan age) => age.TotalSeconds < 45 ? "Just now"
        : age.TotalMinutes < 60 ? $"{(int)age.TotalMinutes} min ago"
        : $"{(int)age.TotalHours} h ago";

    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        SyncButton.IsEnabled = false;
        try
        {
            await Task.Run(() => _engine.RescanAsync());
            _lastSync = DateTimeOffset.Now;
            UpdateStats();
        }
        finally
        {
            SyncButton.IsEnabled = true;
        }
    }

    private void InstallAddon_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not InstallItem item) return;
        try
        {
            AddonFiles.Install(item.Install, Path.Combine(AppContext.BaseDirectory, "addon", "Spanreed"), _engine.AcksFor(item.Install), _engine.CatalogAcksFor(item.Install));
            item.Refresh();
            ShowNotice(InfoBarSeverity.Success, "Addon installed",
                "Restart WoW once so it sees the new addon folders. After that, /spanreed sync sends events right away.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice(InfoBarSeverity.Error, "Couldn't install the addon", ex.Message);
        }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        if (!_engine.Settings.ExtraRoots.Contains(folder.Path, StringComparer.OrdinalIgnoreCase))
        {
            _engine.Settings.ExtraRoots.Add(folder.Path);
            _engine.SaveSettings();
        }
        var installs = await Task.Run(() => _engine.Discover());
        ShowInstalls(installs);
        await Task.Run(() => _engine.StartAsync());
        SetListening();
    }

    private void EndpointBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var value = EndpointBox.Text.Trim();
        if (value.Length > 0 && !Uri.TryCreate(value, UriKind.Absolute, out _))
        {
            ShowNotice(InfoBarSeverity.Warning, "Endpoint ignored", "That isn't a full URL, so events stay on this PC.");
            return;
        }
        _engine.Settings.Endpoint = value.Length == 0 ? null : value;
        _engine.SaveSettings();
    }

    private void OpenJournal_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_engine.Journal.Directory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_engine.Journal.Directory}\"") { UseShellExecute = true });
    }

    private void ShowNotice(InfoBarSeverity severity, string title, string message)
    {
        Notice.Severity = severity;
        Notice.Title = title;
        Notice.Message = message;
        Notice.IsOpen = true;
    }
}
