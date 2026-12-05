using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spanreed.Core;
using Spanreed.Core.Sync;
using Spanreed.Core.Updates;
using Spanreed.Core.Wow;
using Windows.Graphics;

namespace Spanreed.App;

public sealed partial class MainWindow : Window
{
    private const int FeedLimit = 500;
    private readonly SyncEngine _engine;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _clock;
    private readonly DispatcherQueueTimer _updateTimer;
    private readonly SpanreedPaths _paths = SpanreedPaths.Default();
    private readonly ReleaseFeed _releases = new(new HttpClient { Timeout = TimeSpan.FromMinutes(10) });
    // One update operation at a time: a check and an Install click must not fetch or copy the same files at once.
    private readonly SemaphoreSlim _updateGate = new(1, 1);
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
        _engine = new SyncEngine(_paths);
        _engine.Ingested += r => _ui.TryEnqueue(() => OnIngested(r));
        _engine.Problem += m => _ui.TryEnqueue(() => ShowNotice(InfoBarSeverity.Warning, "Sync problem", m));
        EndpointBox.Text = _engine.Settings.Endpoint ?? "";
        AutoUpdateSwitch.IsOn = _engine.Settings.AutoUpdate;

        _clock = _ui.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(20);
        _clock.Tick += (_, _) => UpdateStats();
        _updateTimer = _ui.CreateTimer();
        _updateTimer.Interval = TimeSpan.FromHours(6);
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(manual: false);

        Activated += OnFirstActivated;
        Closed += (_, _) =>
        {
            _clock.Stop();
            _updateTimer.Stop();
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
        _updateTimer.Start();
        await CheckForUpdatesAsync(manual: false);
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

    private async void InstallAddon_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not InstallItem item) return;
        await _updateGate.WaitAsync();
        try
        {
            // The addon is released on its own, so install the newest addon release.
            var releases = await _releases.ListAsync();
            var addon = ReleaseFeed.Latest(releases, ReleaseProduct.Addon)
                ?? throw new InvalidOperationException("No addon release is published yet.");
            var folder = await Task.Run(() => AddonUpdater.FetchAsync(_releases, addon, UpdatesFolder));
            await Task.Run(() => _engine.InstallAddonAsync(item.Install, folder));
            item.Refresh();
            ShowNotice(InfoBarSeverity.Success, $"Addon {addon.Version} installed",
                "Restart WoW once so it sees the new addon folders. After that, /spanreed sync sends events right away.");
        }
        catch (Exception ex) when (IsUpdateFailure(ex))
        {
            ShowNotice(InfoBarSeverity.Error, "Couldn't install the addon", ex.Message);
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private string UpdatesFolder => Path.Combine(_paths.Root, "updates");

    private static bool IsUpdateFailure(Exception ex) => ex is HttpRequestException or IOException or UnauthorizedAccessException
        or InvalidOperationException or InvalidDataException or TaskCanceledException or System.Text.Json.JsonException;

    /// <summary>
    /// Checks the app's and the addon's releases separately. A newer addon goes into every install that has the
    /// addon; a newer app is installed beside this one and starts next time (or now, from the notice). A failure
    /// in one product or one game folder is reported and doesn't stop the others.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (!manual && !_engine.Settings.AutoUpdate) return;
        if (!await _updateGate.WaitAsync(0)) return;
        try
        {
            IReadOnlyList<ReleaseInfo> releases;
            try
            {
                releases = await _releases.ListAsync();
            }
            catch (Exception ex) when (IsUpdateFailure(ex))
            {
                ShowNotice(InfoBarSeverity.Warning, "Update check failed", ex.Message);
                return;
            }
            var notes = new List<string>(2);
            var problems = new List<string>();

            if (ReleaseFeed.Latest(releases, ReleaseProduct.Addon) is { } addon)
            {
                var targets = Installs.Where(i => AddonUpdater.NeedsUpdate(i.Install, addon.Version)).ToList();
                string? folder = null;
                if (targets.Count > 0)
                {
                    try
                    {
                        folder = await Task.Run(() => AddonUpdater.FetchAsync(_releases, addon, UpdatesFolder));
                    }
                    catch (Exception ex) when (IsUpdateFailure(ex))
                    {
                        problems.Add($"Addon {addon.Version} couldn't be downloaded: {ex.Message}");
                    }
                }
                if (folder is not null)
                {
                    int done = 0;
                    foreach (var item in targets)
                    {
                        try
                        {
                            await Task.Run(() => _engine.InstallAddonAsync(item.Install, folder));
                            done++;
                        }
                        catch (Exception ex) when (IsUpdateFailure(ex))
                        {
                            problems.Add($"Addon {addon.Version} couldn't be installed in {item.Install.FlavorPath}: {ex.Message}");
                        }
                        item.Refresh();
                    }
                    if (done > 0) notes.Add($"Addon {addon.Version} installed in {done} game folder{(done == 1 ? "" : "s")}; /reload in game to load it.");
                }
            }

            string? readyFolder = null;
            if (ReleaseFeed.Latest(releases, ReleaseProduct.App) is { } app && SemVersion.TryParse(SpanreedVersion.Value, out var running) && app.Version > running)
            {
                try
                {
                    var layout = AppInstallLayout.Detect(AppContext.BaseDirectory);
                    if (layout is null)
                    {
                        notes.Add($"Spanreed {app.Version} is out ({app.Page}). This copy wasn't installed by Install-Spanreed.ps1, so it can't update itself.");
                    }
                    else if (layout.NewestInstalled() is { } newest && newest >= app.Version)
                    {
                        // Installed by an earlier check; say so again only when asked.
                        if (manual)
                        {
                            readyFolder = layout.VersionDirectory(newest);
                            notes.Add($"Spanreed {newest} is installed and starts the next time you open Spanreed.");
                        }
                    }
                    else
                    {
                        readyFolder = await Task.Run(() => AppUpdater.InstallAsync(_releases, app, layout, Authenticode.Publisher));
                        notes.Add($"Spanreed {app.Version} is installed and starts the next time you open Spanreed.");
                    }
                }
                catch (Exception ex) when (IsUpdateFailure(ex))
                {
                    problems.Add($"Spanreed {app.Version} couldn't be installed: {ex.Message}");
                }
            }

            if (problems.Count > 0) ShowNotice(InfoBarSeverity.Warning, "Some updates failed", string.Join(" ", notes.Concat(problems)), readyFolder);
            else if (notes.Count > 0) ShowNotice(InfoBarSeverity.Success, "Updated", string.Join(" ", notes), readyFolder);
            else if (manual) ShowNotice(InfoBarSeverity.Success, "Up to date", $"Spanreed {SpanreedVersion.Value}; every installed addon is current.");
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private void Restart(string folder)
    {
        var start = new ProcessStartInfo(Path.Combine(folder, "Spanreed.exe")) { WorkingDirectory = folder, UseShellExecute = false };
        try
        {
            Process.Start(start)?.Dispose();
            Close();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            ShowNotice(InfoBarSeverity.Error, "Couldn't restart", ex.Message);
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

    private void AutoUpdateSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_engine.Settings.AutoUpdate == AutoUpdateSwitch.IsOn) return;
        _engine.Settings.AutoUpdate = AutoUpdateSwitch.IsOn;
        _engine.SaveSettings();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(manual: true);

    private void OpenJournal_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_engine.Journal.Directory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_engine.Journal.Directory}\"") { UseShellExecute = true });
    }

    private void ShowNotice(InfoBarSeverity severity, string title, string message, string? restartFolder = null)
    {
        Notice.Severity = severity;
        Notice.Title = title;
        Notice.Message = message;
        if (restartFolder is null)
        {
            Notice.ActionButton = null;
        }
        else
        {
            var restart = new Button { Content = "Restart now" };
            restart.Click += (_, _) => Restart(restartFolder);
            Notice.ActionButton = restart;
        }
        Notice.IsOpen = true;
    }
}
