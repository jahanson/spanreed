using System.Buffers;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Spanreed.Core.Catalog;
using Spanreed.Core.Items;
using Spanreed.Core.Wow;

namespace Spanreed.Core.Sync;

public sealed record IngestResult(
    WowInstall Install,
    string Account,
    string Source,
    IReadOnlyList<SpanreedEvent> NewEvents,
    int WaitingInFile,
    long Ack,
    string? UploadError,
    int CatalogGenerations = 0,
    int ItemChanges = 0)
{
    /// <summary>Refresh the item list and detail, including timestamps and catalog sources.</summary>
    public bool ItemViewChanged { get; init; }
}

/// <summary>
/// Watches every install's WTF\Account\*\SavedVariables\Spanreed.lua. WoW rewrites that file at
/// /reload, logout and disconnect; each rewrite is read, new events go to the journal (and the
/// endpoint, if set), world catalog generations are merged into catalog.json, inventories, item details and
/// loot into items.json, and Spanreed_Link is rewritten with the acknowledged sequence number and catalog
/// generation.
/// </summary>
public sealed class SyncEngine : IDisposable
{
    public const string FileName = "Spanreed.lua";
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(350);

    private readonly SpanreedPaths _paths;
    private readonly Journal _journal;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = [];
    private SpanreedState _state;
    private readonly WorldCatalog _catalog;
    private Dictionary<string, long> _savedCatalogGenerations;
    private bool _catalogDirty;
    private ItemDatabase? _items;
    private bool _itemsDirty;
    private bool _itemViewChanged;

    public SyncEngine(SpanreedPaths paths, HttpClient? http = null)
    {
        _paths = paths;
        _journal = new Journal(paths.JournalDir);
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _state = paths.LoadState();
        _catalog = paths.LoadCatalog();
        _savedCatalogGenerations = new(_catalog.Merged, StringComparer.Ordinal);
        Settings = paths.LoadSettings();
    }

    // All callers hold the ingestion gate. An interrupted load can be retried from disk, and journal
    // appends cannot race the first replay. The window can be created before any journal files are read.
    private async Task<ItemDatabase> GetItemsUnderGateAsync(CancellationToken ct) =>
        _items ??= await Task.Run(() =>
        {
            if (_paths.LoadItems() is { } existing) return existing;
            var items = new ItemDatabase();
            if (items.MergeLoot(_journal.ReadAll(ct)).Modified) _paths.SaveItems(items);
            return items;
        }, ct).ConfigureAwait(false);

    public SpanreedSettings Settings { get; }
    public Journal Journal => _journal;
    /// <summary>The merged world catalog. Read it only from an <see cref="Ingested"/> handler or while idle.</summary>
    public WorldCatalog Catalog => _catalog;
    public IReadOnlyList<WowInstall> Installs { get; private set; } = [];

    /// <summary>Searches the item database; safe to call from any thread.</summary>
    public async Task<ItemSearchResult> SearchItemsAsync(string? query, bool heldOnly = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return ItemSearch.Search(await GetItemsUnderGateAsync(ct).ConfigureAwait(false), query, heldOnly); }
        finally { _gate.Release(); }
    }

    /// <summary>Everything known about one item, with its catalog sources; safe to call from any thread.</summary>
    public async Task<ItemView?> GetItemAsync(long id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return ItemSearch.View(await GetItemsUnderGateAsync(ct).ConfigureAwait(false), id, _catalog); }
        finally { _gate.Release(); }
    }

    public event Action<IngestResult>? Ingested;
    public event Action<string>? Problem;

    public IReadOnlyList<WowInstall> Discover()
    {
        var all = InstallLocator.Discover(Settings.ExtraRoots);
        Installs = Settings.ForeverOnly && all.Any(i => i.IsForever) ? [.. all.Where(i => i.IsForever)] : all;
        return Installs;
    }

    /// <summary>Starts watching and ingests whatever is already on disk.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        StopWatching();
        foreach (var install in Installs)
        {
            var dir = Directory.Exists(install.AccountsPath) ? install.AccountsPath : install.FlavorPath;
            if (!Directory.Exists(dir)) continue;
            var watcher = new FileSystemWatcher(dir, FileName)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                InternalBufferSize = 64 * 1024,
            };
            var captured = install;
            watcher.Changed += (_, e) => Schedule(captured, e.FullPath);
            watcher.Created += (_, e) => Schedule(captured, e.FullPath);
            watcher.Renamed += (_, e) => Schedule(captured, e.FullPath);
            watcher.Error += (_, e) => Problem?.Invoke($"File watcher error: {e.GetException().Message}");
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
        // Watchers stay active if the first journal replay fails. A later game save can retry it.
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { await GetItemsUnderGateAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
        await RescanAsync(ct).ConfigureAwait(false);
    }

    public async Task RescanAsync(CancellationToken ct = default)
    {
        foreach (var install in Installs)
        {
            foreach (var file in AccountFiles(install))
                await IngestFileAsync(install, file, ct).ConfigureAwait(false);
        }
    }

    public static IEnumerable<string> AccountFiles(WowInstall install)
    {
        if (!Directory.Exists(install.AccountsPath)) yield break;
        foreach (var account in Directory.EnumerateDirectories(install.AccountsPath))
        {
            var file = Path.Combine(account, "SavedVariables", FileName);
            if (File.Exists(file)) yield return file;
        }
    }

    private void Schedule(WowInstall install, string path)
    {
        if (!IsAccountWideFile(path)) return;
        var cts = new CancellationTokenSource();
        var previous = _pending.AddOrUpdate(path, cts, (_, _) => cts);
        if (!ReferenceEquals(previous, cts)) { previous.Cancel(); previous.Dispose(); }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Debounce, cts.Token).ConfigureAwait(false);
                await IngestFileAsync(install, path, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Problem?.Invoke($"Sync failed for {path}: {e.Message}"); }
        });
    }

    /// <summary>True for WTF\Account\NAME\SavedVariables\Spanreed.lua, not the per-character copies.</summary>
    public static bool IsAccountWideFile(string path)
    {
        if (!string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase)) return false;
        var savedVariables = Path.GetDirectoryName(path);
        var account = Path.GetDirectoryName(savedVariables);
        var accountRoot = Path.GetDirectoryName(account);
        return string.Equals(Path.GetFileName(savedVariables), "SavedVariables", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(accountRoot), "Account", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IngestResult?> IngestFileAsync(WowInstall install, string path, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var bytes = await ReadSharedAsync(path, ct).ConfigureAwait(false);
            if (bytes is null) return null;
            var account = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path))) ?? "";
            AddonFile? file;
            try { file = EventReader.Read(bytes, account, install.Flavor, install.Version); }
            catch (FormatException e) { Problem?.Invoke($"{account}: {e.Message}"); return null; }
            if (file is null) return null;

            long journaled = _state.Journaled.GetValueOrDefault(file.Source);
            var fresh = file.Events.Where(e => e.Seq > journaled).ToList();

            // Keep the dirty flag through a failed write. A retry of the same file sees the watermarks
            // already in memory and must persist them before either sync or installation can publish an ack.
            var database = await GetItemsUnderGateAsync(ct).ConfigureAwait(false);
            var items = database.Merge(file.Source, account, install.Flavor, file.Inventory, file.Events);
            _itemsDirty |= items.Modified;
            _itemViewChanged |= _itemsDirty;
            if (_itemsDirty)
            {
                _paths.SaveItems(database);
                _itemsDirty = false;
            }

            int catalogGenerations = _catalog.MergeFrom(file.Source, file.Catalog);
            _itemViewChanged |= catalogGenerations > 0;
            _catalogDirty |= catalogGenerations > 0;
            if (_catalogDirty)
            {
                // A failed save leaves the merge in memory. Retry the write even if this file adds nothing.
                _paths.SaveCatalog(_catalog);
                _savedCatalogGenerations = new(_catalog.Merged, StringComparer.Ordinal);
                _catalogDirty = false;
            }

            _journal.Append(fresh);
            if (fresh.Count > 0) _state.Journaled[file.Source] = fresh[^1].Seq;
            _state.SourceInstall[file.Source] = install.FlavorPath;

            string? uploadError = null;
            if (!string.IsNullOrWhiteSpace(Settings.Endpoint))
                uploadError = await UploadAsync(file, ct).ConfigureAwait(false);

            _paths.SaveState(_state);
            var acks = AcksFor(install);
            if (Directory.Exists(Path.Combine(install.AddOnsPath, AddonFiles.AddonName)))
                AddonFiles.WriteLink(install, acks, DateTimeOffset.UtcNow, CatalogAcksFor(install));

            var result = new IngestResult(install, account, file.Source, fresh,
                file.Events.Count, acks.GetValueOrDefault(file.Source), uploadError, catalogGenerations, items.Items)
            { ItemViewChanged = _itemViewChanged };
            _itemViewChanged = false;
            Ingested?.Invoke(result);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Installs an addon folder (a checked release from the update cache) into a game folder. It runs under
    /// the same gate as ingestion, which writes the same Spanreed_Link files, and reads the acks there.
    /// </summary>
    /// <param name="stillNeeded">Rechecked under the install lock; see <see cref="AddonFiles.Install"/>.</param>
    /// <returns>False when <paramref name="stillNeeded"/> declined the install.</returns>
    public async Task<bool> InstallAddonAsync(WowInstall install, string addonFolder, Func<bool>? stillNeeded = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return AddonFiles.Install(install, addonFolder, AcksFor(install), CatalogAcksFor(install), stillNeeded);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// What the addon may delete. With an endpoint, only what the server accepted, so the
    /// addon keeps events until they are really delivered.
    /// </summary>
    public IReadOnlyDictionary<string, long> AcksFor(WowInstall install)
    {
        var uploading = !string.IsNullOrWhiteSpace(Settings.Endpoint);
        var acks = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (source, flavorPath) in _state.SourceInstall)
        {
            if (!string.Equals(flavorPath, install.FlavorPath, StringComparison.OrdinalIgnoreCase)) continue;
            acks[source] = uploading ? _state.Uploaded.GetValueOrDefault(source) : _state.Journaled.GetValueOrDefault(source);
        }
        return acks;
    }

    /// <summary>
    /// The newest catalog generation saved to disk per addon install id, with or without an endpoint.
    /// </summary>
    public IReadOnlyDictionary<string, long> CatalogAcksFor(WowInstall install)
    {
        var acks = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (source, flavorPath) in _state.SourceInstall)
        {
            if (string.Equals(flavorPath, install.FlavorPath, StringComparison.OrdinalIgnoreCase)
                && _savedCatalogGenerations.TryGetValue(source, out long saved))
                acks[source] = saved;
        }
        return acks;
    }

    private async Task<string?> UploadAsync(AddonFile file, CancellationToken ct)
    {
        long uploaded = _state.Uploaded.GetValueOrDefault(file.Source);
        var pending = file.Events.Where(e => e.Seq > uploaded).ToList();
        if (pending.Count == 0) return null;
        var buffer = new ArrayBufferWriter<byte>(4096);
        foreach (var e in pending)
        {
            Journal.WriteEnvelope(buffer, e);
            buffer.GetSpan(1)[0] = (byte)'\n';
            buffer.Advance(1);
        }
        try
        {
            using var content = new ReadOnlyMemoryContent(buffer.WrittenMemory);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
            using var response = await _http.PostAsync(Settings.Endpoint, content, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return $"Endpoint answered {(int)response.StatusCode}";
            _state.Uploaded[file.Source] = pending[^1].Seq;
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return e.Message;
        }
    }

    public void SaveSettings() => _paths.SaveSettings(Settings);

    private static async Task<byte[]?> ReadSharedAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var bytes = new byte[stream.Length];
                await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
                return bytes;
            }
            catch (FileNotFoundException) { return null; }
            catch (IOException) { await Task.Delay(120, ct).ConfigureAwait(false); }
        }
        return null;
    }

    private void StopWatching()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }

    public void Dispose()
    {
        StopWatching();
        foreach (var cts in _pending.Values) cts.Cancel();
        _gate.Dispose();
        _http.Dispose();
    }
}
