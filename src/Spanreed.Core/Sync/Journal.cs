using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Spanreed.Core.Sync;

/// <summary>
/// Append-only JSON Lines journal, one file per UTC day. Each line is an envelope in the style of
/// Elite Dangerous' EDDN: schema, software and game build up front, then the event itself.
/// </summary>
public sealed class Journal(string directory)
{
    public const string Schema = "spanreed.event/1";
    public string Directory { get; } = directory;

    public void Append(IReadOnlyList<SpanreedEvent> events)
    {
        if (events.Count == 0) return;
        System.IO.Directory.CreateDirectory(Directory);
        foreach (var day in events.GroupBy(e => e.Time.UtcDateTime.Date))
        {
            var path = Path.Combine(Directory, $"events-{day.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.jsonl");
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var buffer = new ArrayBufferWriter<byte>(4096);
            foreach (var e in day)
            {
                WriteEnvelope(buffer, e);
                buffer.GetSpan(1)[0] = (byte)'\n';
                buffer.Advance(1);
            }
            stream.Write(buffer.WrittenSpan);
        }
    }

    public static void WriteEnvelope(IBufferWriter<byte> output, SpanreedEvent e)
    {
        using var w = new Utf8JsonWriter(output);
        w.WriteStartObject();
        w.WriteString("schema"u8, Schema);
        w.WriteString("software"u8, "Spanreed");
        w.WriteString("softwareVersion"u8, SpanreedVersion.Value);
        w.WriteString("source"u8, e.Source);
        w.WriteString("account"u8, e.Account);
        w.WriteString("flavor"u8, e.Flavor);
        w.WriteString("gameVersion"u8, e.GameVersion);
        w.WritePropertyName("event"u8);
        e.Data.WriteTo(w);
        w.WriteEndObject();
    }

    /// <summary>The newest events, oldest first, read from the latest journal files.</summary>
    public IReadOnlyList<SpanreedEvent> ReadRecent(int max)
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var files = System.IO.Directory.GetFiles(Directory, "events-*.jsonl");
        Array.Sort(files, StringComparer.Ordinal);
        var result = new List<SpanreedEvent>();
        for (int f = files.Length - 1; f >= 0 && result.Count < max; f--)
        {
            var batch = new List<SpanreedEvent>();
            foreach (var line in File.ReadLines(files[f]))
            {
                if (TryParse(line, out var e)) batch.Add(e);
            }
            result.InsertRange(0, batch);
        }
        return result.Count > max ? result[^max..] : result;
    }

    /// <summary>Every event in the journal, oldest file first.</summary>
    public IEnumerable<SpanreedEvent> ReadAll(CancellationToken ct = default)
    {
        if (!System.IO.Directory.Exists(Directory)) yield break;
        var files = System.IO.Directory.GetFiles(Directory, "events-*.jsonl");
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var line in File.ReadLines(file))
            {
                ct.ThrowIfCancellationRequested();
                if (TryParse(line, out var e)) yield return e;
            }
        }
    }

    public static bool TryParse(string line, out SpanreedEvent e)
    {
        e = null!;
        if (string.IsNullOrWhiteSpace(line)) return false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("event", out var ev)) return false;
            var data = ev.Clone();
            e = new SpanreedEvent(
                Str(root, "source"), Str(root, "account"), Str(root, "flavor"), Str(root, "gameVersion"),
                data.TryGetProperty("seq", out var s) ? s.GetInt64() : 0,
                DateTimeOffset.FromUnixTimeSeconds(data.TryGetProperty("t", out var t) ? t.GetInt64() : 0),
                data.TryGetProperty("k", out var k) ? k.GetString() ?? "unknown" : "unknown",
                SpanreedEvent.CharacterName(data.TryGetProperty("c", out var c) ? c.GetString() : null),
                data);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
