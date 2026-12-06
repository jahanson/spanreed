using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Spanreed.Core.Catalog;
using Spanreed.Core.Items;
using Spanreed.Core.Lua;

namespace Spanreed.Core.Sync;

public sealed record AddonFile(string Source, string Account, IReadOnlyList<SpanreedEvent> Events, long Acked)
{
    /// <summary>The world catalog generations still in the file, oldest first.</summary>
    public IReadOnlyList<CatalogGeneration> Catalog { get; init; } = [];
    /// <summary>The inventory snapshots and item details in the file.</summary>
    public InventoryScan Inventory { get; init; } = InventoryScan.Empty;
}

/// <summary>Reads SpanreedDB out of a parsed Spanreed.lua SavedVariables file.</summary>
public static class EventReader
{
    public static AddonFile? Read(ReadOnlySpan<byte> savedVariables, string account, string flavor, string gameVersion)
    {
        var globals = SavedVariablesParser.Parse(savedVariables);
        if (!globals.TryGetValue("SpanreedDB", out var dbValue) || dbValue.AsTable is not { } db) return null;
        var source = db["id"].AsString;
        if (string.IsNullOrEmpty(source)) return null;

        var events = new List<SpanreedEvent>();
        if (db["events"].AsTable is { } list)
        {
            foreach (var item in list.Array)
            {
                if (item.AsTable is not { } e) continue;
                var seq = e["seq"].AsInt64;
                if (seq <= 0) continue;
                events.Add(new SpanreedEvent(
                    source, account, flavor, gameVersion, seq,
                    DateTimeOffset.FromUnixTimeSeconds(e["t"].AsInt64),
                    e["k"].AsString ?? "unknown",
                    SpanreedEvent.CharacterName(e["c"].AsString),
                    ToJson(e)));
            }
        }
        events.Sort(static (a, b) => a.Seq.CompareTo(b.Seq));
        return new AddonFile(source, account, events, db["acked"].AsInt64) { Catalog = ReadCatalog(db), Inventory = InventoryScan.Read(db) };
    }

    /// <summary>SpanreedDB.catalog = { v = 1, gen = N, gens = { [n] = generation } }. Other versions are skipped.</summary>
    private static List<CatalogGeneration> ReadCatalog(LuaTable db)
    {
        var generations = new List<CatalogGeneration>();
        if (db["catalog"].AsTable is not { } catalog || catalog["v"].AsInt64 != 1) return generations;
        foreach (var (key, value) in WorldCatalog.Entries(catalog["gens"].AsTable))
        {
            if (value.AsTable is { } data && long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0)
                generations.Add(new CatalogGeneration(number, data));
        }
        generations.Sort(static (a, b) => a.Number.CompareTo(b.Number));
        return generations;
    }

    internal static JsonElement ToJson(LuaTable table)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, table);
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static void Write(Utf8JsonWriter w, LuaTable table)
    {
        if (table.Fields.Count == 0 && table.Array.Count > 0)
        {
            w.WriteStartArray();
            foreach (var v in table.Array) Write(w, v);
            w.WriteEndArray();
            return;
        }
        w.WriteStartObject();
        foreach (var (key, value) in table.Fields)
        {
            w.WritePropertyName(key);
            Write(w, value);
        }
        if (table.Array.Count > 0)
        {
            w.WritePropertyName("_items");
            w.WriteStartArray();
            foreach (var v in table.Array) Write(w, v);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter w, LuaValue v)
    {
        switch (v.Kind)
        {
            case LuaKind.Boolean: w.WriteBooleanValue(v.AsBoolean); break;
            case LuaKind.Number when v.IsInteger: w.WriteNumberValue(v.AsInt64); break;
            case LuaKind.Number when double.IsFinite(v.AsNumber): w.WriteNumberValue(v.AsNumber); break;
            case LuaKind.String: w.WriteStringValue(v.AsString); break;
            case LuaKind.Table: Write(w, v.AsTable!); break;
            default: w.WriteNullValue(); break;
        }
    }
}
