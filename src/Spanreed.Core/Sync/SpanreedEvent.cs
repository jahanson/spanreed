using System.Text.Json;

namespace Spanreed.Core.Sync;

/// <summary>One recorded event plus where it came from. <see cref="Data"/> is the event's own JSON object.</summary>
public sealed record SpanreedEvent(
    string Source,
    string Account,
    string Flavor,
    string GameVersion,
    long Seq,
    DateTimeOffset Time,
    string Kind,
    string Character,
    JsonElement Data)
{
    public string? Text(string name) =>
        Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public long? Number(string name) =>
        Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;

    /// <summary>
    /// The character as shown: "Name-Realm", or the name alone on WoW Forever, which has no realms. Addon
    /// 0.2.0 and earlier wrote "Name-" there, so a trailing hyphen is dropped. <see cref="Data"/> keeps what
    /// the addon wrote.
    /// </summary>
    public static string CharacterName(string? recorded) => recorded is null ? "" : recorded.TrimEnd('-');
}
