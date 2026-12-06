using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Spanreed.Core;
using Spanreed.Core.Items;
using Spanreed.Core.Sync;
using Spanreed.Core.Updates;
using Spanreed.Core.Wow;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;

namespace Spanreed.App;

public sealed partial class MainWindow : Window
{
    private const int FeedLimit = 500;
    private const string SyncError = "Couldn't sync";
    private const string ItemSearchError = "Couldn't search items";
    private const string ItemDetailError = "Couldn't load item details";
    private readonly SyncEngine _engine;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _clock;
    private readonly DispatcherQueueTimer _updateTimer;
    private readonly DispatcherQueueTimer _searchTimer;
    private readonly SpanreedPaths _paths = SpanreedPaths.Default();
    private readonly ReleaseFeed _releases = new(new HttpClient { Timeout = TimeSpan.FromMinutes(10) });
    // One update operation at a time: a check and an Install click must not fetch or copy the same files at once.
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private readonly HashSet<string> _characters = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    // The feed's events, newest first. Feed shows them grouped; runs of one kind collapse into one row.
    private readonly List<SpanreedEvent> _events = [];
    private readonly FeedRunKeys _runKeys = new();
    private DateTimeOffset? _lastSync;
    private int _today;
    private bool _started;
    // Items view: newer searches and detail loads win over slower older ones.
    private bool _showingItems;
    private bool _refreshingItems;
    private bool _focusItemResult;
    private int _searchVersion;
    private int _detailVersion;
    private long? _selectedItemId;

    public ObservableCollection<FeedRow> Feed { get; } = [];
    public ObservableCollection<InstallItem> Installs { get; } = [];
    public ObservableCollection<ItemRow> ItemResults { get; } = [];

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "RubyReed.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;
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
        _searchTimer = _ui.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(180);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += async (_, _) => await RefreshItemsAsync();
        ViewSelector.SelectedItem = FeedTab;

        Activated += OnFirstActivated;
        Closed += (_, _) =>
        {
            _clock.Stop();
            _updateTimer.Stop();
            _searchTimer.Stop();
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
        RefreshFeed();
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
        RefreshFeed();
        if (result.UploadError is { } error)
            ShowNotice(InfoBarSeverity.Warning, "Upload failed", $"{error}. Events stay in the addon until the endpoint accepts them.");
        else if (result.NewEvents.Count > 0 || result.CatalogGenerations > 0 || result.ItemChanges > 0)
        {
            var parts = new List<string>(3);
            if (result.NewEvents.Count > 0)
                parts.Add($"Synced {result.NewEvents.Count} new event{(result.NewEvents.Count == 1 ? "" : "s")} from {result.Account}. Acknowledged through #{result.Ack}.");
            if (result.CatalogGenerations > 0)
                parts.Add($"Merged {result.CatalogGenerations} catalog session{(result.CatalogGenerations == 1 ? "" : "s")} ({_engine.Catalog.Npcs.Count} NPCs known).");
            if (result.ItemChanges > 0)
                parts.Add($"Updated {result.ItemChanges} item{(result.ItemChanges == 1 ? "" : "s")}.");
            StatusDetail.Text = string.Join(" ", parts);
        }
        if (result.ItemViewChanged && _showingItems) RefreshItemsAndDetail();
        UpdateStats();
    }

    private void AddEvent(SpanreedEvent e, bool countToday)
    {
        if (!_keys.Add(FeedGrouping.KeyOf(e))) return;
        _events.Insert(0, e);
        if (_events.Count > FeedLimit)
        {
            _runKeys.OnEvicted(_events[^1], _events[^2]);
            _keys.Remove(FeedGrouping.KeyOf(_events[^1]));
            _events.RemoveAt(_events.Count - 1);
        }
        if (e.Character.Length > 0) _characters.Add(e.Character);
        if (countToday && e.Time.ToLocalTime().Date == DateTime.Today) _today++;
    }

    // Display-only: a run of more than five same-kind events shows as one row. The run keeps its key, and so
    // its row and expanded state, while new events join it at the top and the feed limit trims its oldest.
    private void RefreshFeed() => FeedRows.Refresh(Feed, _events, _runKeys);

    private void FeedList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FeedRow row) return;
        var header = row.Parent ?? row;
        if (!header.IsGroup) return;
        header.Toggle();
        RefreshFeed();
        // The ListView finishes handling the invocation and moves focus when it loses the child.
        // Restore focus afterward, once the summary has a container in the collapsed layout.
        if (row.Parent is not null)
            _ui.TryEnqueue(DispatcherQueuePriority.Low, () => FocusCollapsedRun(header));
    }

    private void FocusCollapsedRun(FeedRow header)
    {
        if (header.IsExpanded || !Feed.Contains(header)) return;
        FeedList.UpdateLayout();
        FeedList.ScrollIntoView(header);
        FeedList.UpdateLayout();
        if (!FocusHeader()) FeedList.LayoutUpdated += OnLayoutUpdated;

        bool FocusHeader() => FeedList.ContainerFromItem(header) is ListViewItem item && item.Focus(FocusState.Programmatic);

        void OnLayoutUpdated(object? sender, object e)
        {
            if (header.IsExpanded || !Feed.Contains(header) || FocusHeader())
                FeedList.LayoutUpdated -= OnLayoutUpdated;
        }
    }

    private void UpdateStats()
    {
        TodayValue.Text = _today.ToString(System.Globalization.CultureInfo.CurrentCulture);
        CharactersValue.Text = _characters.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        LastSyncValue.Text = _lastSync is { } t ? Relative(DateTimeOffset.Now - t) : "Never";
        FeedCount.Text = _showingItems || _events.Count == 0 ? "" : $"{_events.Count} shown";
        EmptyState.Visibility = !_showingItems && _events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ViewSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _showingItems = sender.SelectedItem == ItemsTab;
        ItemsView.Visibility = _showingItems ? Visibility.Visible : Visibility.Collapsed;
        FeedList.Visibility = _showingItems ? Visibility.Collapsed : Visibility.Visible;
        UpdateStats();
        _focusItemResult = false;
        if (_showingItems) RefreshItemsAndDetail();
        else
        {
            _searchTimer.Stop();
            _searchVersion++;
        }
    }

    private void FindItems_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ViewSelector.SelectedItem = ItemsTab;
        ItemSearchBox.Focus(FocusState.Keyboard);
        ItemSearchBox.SelectAll();
    }

    private void ItemSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Invalidate the old request now, even if it finishes before the debounce timer fires.
        _searchVersion++;
        _focusItemResult = false;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void ItemSearchBox_LostFocus(object sender, RoutedEventArgs e) => _focusItemResult = false;

    private void ItemSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Down or VirtualKey.Enter)
        {
            e.Handled = true;
            _focusItemResult = true;
            _ = RefreshItemsAsync();
        }
        else if (e.Key == VirtualKey.Escape && ItemSearchBox.Text.Length > 0)
        {
            ItemSearchBox.Text = "";
            e.Handled = true;
        }
    }

    private void HeldOnlyBox_Changed(object sender, RoutedEventArgs e)
    {
        _focusItemResult = false;
        _ = RefreshItemsAsync();
    }

    private void RefreshItemsAndDetail()
    {
        _ = RefreshItemsAsync();
        if (_selectedItemId is long shown) _ = ShowItemAsync(shown, scrollToTop: false);
    }

    private async Task RefreshItemsAsync()
    {
        _searchTimer.Stop();
        int version = ++_searchVersion;
        var query = ItemSearchBox.Text.Trim();
        bool heldOnly = HeldOnlyBox.IsChecked == true;
        ItemSearchResult result;
        try
        {
            result = await Task.Run(() => _engine.SearchItemsAsync(query, heldOnly));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (version != _searchVersion) return;
            _focusItemResult = false;
            _selectedItemId = null;
            ItemResults.Clear();
            ShowItemDetail(null);
            ItemsCount.Text = "";
            ItemsEmpty.Text = "Search is unavailable.";
            ItemsEmpty.Visibility = Visibility.Visible;
            ShowItemStorageError(ItemSearchError, e);
            return;
        }
        if (version != _searchVersion) return;
        if (Notice.Title == ItemSearchError) Notice.IsOpen = false;

        _refreshingItems = true;
        try
        {
            ItemResults.Clear();
            foreach (var hit in result.Hits) ItemResults.Add(new ItemRow(hit));
            if (_selectedItemId is long id && ItemResults.FirstOrDefault(r => r.Id == id) is { } selected)
                ItemList.SelectedItem = selected;
        }
        finally
        {
            _refreshingItems = false;
        }
        // The details follow the list: an item the search filtered out is no longer shown.
        if (_selectedItemId is long kept && !ItemResults.Any(r => r.Id == kept))
        {
            _selectedItemId = null;
            ShowItemDetail(null);
        }

        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var count = result.Total > result.Hits.Count ? $"{result.Hits.Count.ToString(culture)} of {result.Total.ToString("N0", culture)}"
            : result.Total == 1 ? "1 item" : $"{result.Total.ToString("N0", culture)} items";
        // Without a query the list is in the order items were last seen, newest first.
        ItemsCount.Text = query.Length == 0 && result.Total > 1 ? $"{count}, recent first" : count;
        ItemsEmpty.Text = query.Length > 0 ? $"No item matches \u201c{query}\u201d."
            : heldOnly ? "None of your characters has an item recorded yet."
            : "No items yet. Update the addon, then /reload or log out in game. Bags, gear and the bank show up after the next save.";
        ItemsEmpty.Visibility = ItemResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_focusItemResult)
        {
            _focusItemResult = false;
            if (ItemResults.Count == 0) return;
            if (ItemList.SelectedIndex < 0) ItemList.SelectedIndex = 0;
            ItemList.ScrollIntoView(ItemList.SelectedItem);
            ItemList.UpdateLayout();
            (ItemList.ContainerFromIndex(ItemList.SelectedIndex) as ListViewItem)?.Focus(FocusState.Keyboard);
        }
    }

    private void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingItems || ItemList.SelectedItem is not ItemRow row || row.Id == _selectedItemId) return;
        _selectedItemId = row.Id;
        _ = ShowItemAsync(row.Id, scrollToTop: true);
    }

    private async Task ShowItemAsync(long id, bool scrollToTop)
    {
        int version = ++_detailVersion;
        ItemView? view;
        try
        {
            view = await Task.Run(() => _engine.GetItemAsync(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (version != _detailVersion || !_showingItems) return;
            if (ItemDetailHost.Content is not ItemDetailModel shown || shown.Id != id) ShowItemDetail(null);
            ShowItemStorageError(ItemDetailError, e);
            return;
        }
        if (version != _detailVersion) return;
        if (Notice.Title == ItemDetailError) Notice.IsOpen = false;
        ShowItemDetail(view);
        if (scrollToTop) ItemDetailScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void ShowItemStorageError(string title, Exception error)
    {
        ShowNotice(InfoBarSeverity.Warning, title, $"Check read and write access to the Spanreed data folder, then retry. {error.Message}");
        var retry = new Button { Content = "Retry" };
        retry.Click += (_, _) =>
        {
            Notice.IsOpen = false;
            if (_showingItems) RefreshItemsAndDetail();
            else ViewSelector.SelectedItem = ItemsTab;
        };
        Notice.ActionButton = retry;
    }

    // The template draws its empty scaffolding even without content, so the host collapses instead.
    private void ShowItemDetail(ItemView? view)
    {
        if (view is null) _detailVersion++;
        ItemDetailHost.Content = view is null ? null : new ItemDetailModel(view);
        ItemDetailHost.Visibility = view is null ? Visibility.Collapsed : Visibility.Visible;
        ItemDetailEmpty.Visibility = view is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Relative(TimeSpan age) => age.TotalMinutes < 1 ? "Just now"
        : age.TotalMinutes < 60 ? $"{(int)age.TotalMinutes} min ago"
        : $"{(int)age.TotalHours} h ago";

    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        SyncButton.IsEnabled = false;
        try
        {
            await Task.Run(() => _engine.RescanAsync());
            if (Notice.Title == SyncError) Notice.IsOpen = false;
            _lastSync = DateTimeOffset.Now;
            UpdateStats();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice(InfoBarSeverity.Warning, SyncError,
                $"Check that Spanreed can access the file, then select Sync now to try again. {ex.Message}");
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
        catch (Exception ex) when (UpdateCheck.IsUpdateFailure(ex))
        {
            ShowNotice(InfoBarSeverity.Error, "Couldn't install the addon", ex.Message);
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private string UpdatesFolder => Path.Combine(_paths.Root, "updates");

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
            var installs = Installs.Select(i => i.Install).ToArray();
            var check = new UpdateCheck(_releases, _engine, UpdatesFolder);
            var result = await Task.Run(() => check.RunAsync(installs, AppInstallLayout.Detect(AppContext.BaseDirectory),
                SemVersion.Parse(SpanreedVersion.Value), Authenticode.Publisher, manual));

            foreach (var item in Installs.Where(i => result.UpdatedInstalls.Contains(i.Install)))
                item.Refresh();

            if (result.Errors.Count > 0)
                ShowNotice(InfoBarSeverity.Warning, "Some updates failed", string.Join(Environment.NewLine, result.Notes.Concat(result.Errors)), result.RestartFolder);
            else if (result.Notes.Count > 0)
                ShowNotice(InfoBarSeverity.Success, "Updated", string.Join(Environment.NewLine, result.Notes), result.RestartFolder);
            else if (manual)
                ShowNotice(InfoBarSeverity.Success, "Up to date", $"Spanreed {SpanreedVersion.Value}; every installed addon is current.");
        }
        catch (Exception ex) when (UpdateCheck.IsUpdateFailure(ex))
        {
            ShowNotice(InfoBarSeverity.Warning, "Update check failed", ex.Message);
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private async Task RestartAsync(string folder, Button button)
    {
        button.IsEnabled = false;
        try
        {
            var ready = await Task.Run(() => AppInstallLayout.Detect(folder)?.IsCurrentReady() == true);
            if (!button.IsLoaded) return;
            if (!ready)
            {
                ShowNotice(InfoBarSeverity.Warning, "Couldn't restart", "The updated app could not be verified. Use Check for updates to repair it or see which file needs attention.");
                return;
            }
            var start = new ProcessStartInfo(Path.Combine(folder, "Spanreed.exe")) { WorkingDirectory = folder, UseShellExecute = false };
            using var process = Process.Start(start);
            if (process is not null) Close();
            else button.IsEnabled = true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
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
            restart.Click += async (_, _) => await RestartAsync(restartFolder, restart);
            Notice.ActionButton = restart;
        }
        Notice.IsOpen = true;
    }
}
