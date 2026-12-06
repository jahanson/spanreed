using System.Text.Json;
using System.Text.Json.Serialization;
using Spanreed.Core.Catalog;
using Spanreed.Core.Items;

namespace Spanreed.Core.Sync;

public sealed class SpanreedState
{
    /// <summary>Highest sequence number written to the journal, per addon install id.</summary>
    public Dictionary<string, long> Journaled { get; set; } = [];
    /// <summary>Highest sequence number the endpoint accepted, per addon install id.</summary>
    public Dictionary<string, long> Uploaded { get; set; } = [];
    /// <summary>Which flavor folder each addon install id lives in.</summary>
    public Dictionary<string, string> SourceInstall { get; set; } = [];
}

public sealed class SpanreedSettings
{
    public string? Endpoint { get; set; }
    public List<string> ExtraRoots { get; set; } = [];
    public bool ForeverOnly { get; set; } = true;
    /// <summary>Check GitHub releases at start and every six hours, update the addon and install new app versions.</summary>
    public bool AutoUpdate { get; set; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SpanreedState))]
[JsonSerializable(typeof(SpanreedSettings))]
internal sealed partial class StoreJson : JsonSerializerContext;

/// <summary>Where Spanreed keeps its files: %LOCALAPPDATA%\Spanreed by default.</summary>
public sealed class SpanreedPaths(string root)
{
    public string Root { get; } = root;
    public string JournalDir => Path.Combine(Root, "journal");
    public string StateFile => Path.Combine(Root, "state.json");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string CatalogFile => Path.Combine(Root, "catalog.json");
    public string ItemsFile => Path.Combine(Root, "items.json");

    public static SpanreedPaths Default() =>
        new(Environment.GetEnvironmentVariable("SPANREED_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spanreed"));

    public SpanreedState LoadState() => Load(StateFile, StoreJson.Default.SpanreedState) ?? new();
    public void SaveState(SpanreedState state) => Save(StateFile, state, StoreJson.Default.SpanreedState);
    public SpanreedSettings LoadSettings() => Load(SettingsFile, StoreJson.Default.SpanreedSettings) ?? new();
    public void SaveSettings(SpanreedSettings settings) => Save(SettingsFile, settings, StoreJson.Default.SpanreedSettings);
    public WorldCatalog LoadCatalog() => LoadOrSetAside(CatalogFile, CatalogJson.Default.WorldCatalog) ?? new();
    public void SaveCatalog(WorldCatalog catalog) => Save(CatalogFile, catalog, CatalogJson.Default.WorldCatalog);
    /// <summary>The item database, or null when there is none yet (or it was unreadable and set aside).</summary>
    public ItemDatabase? LoadItems() => LoadOrSetAside(ItemsFile, ItemsJson.Default.ItemDatabase);
    public void SaveItems(ItemDatabase items) => Save(ItemsFile, items, ItemsJson.Default.ItemDatabase);

    private static T? LoadOrSetAside<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize(File.ReadAllBytes(path), info); }
        catch (JsonException)
        {
            // Set an unreadable file aside rather than overwrite it with an empty one at the next save.
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            File.Move(path, path + ".unreadable-" + stamp, overwrite: true);
            return null;
        }
    }

    private static T? Load<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize(File.ReadAllBytes(path), info); }
        catch (JsonException) { return null; }
    }

    private void Save<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        Directory.CreateDirectory(Root);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, info));
        File.Move(temp, path, overwrite: true);
    }
}
