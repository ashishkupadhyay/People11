using System.Text.Json;
using System.Text.Json.Serialization;

namespace People.Core.Engine;

/// <summary>
/// Reads what the new core sends (<c>engine/ffi/rows.rs</c>): the answers to its queries and its
/// events. Everything from the bridge is checked (SEC-FFI-02): malformed JSON gives
/// <see cref="EngineException"/> with <see cref="EngineError.InvalidResponse"/>, never a half row.
/// Decoded off the UI thread by the callers (ARCH-THREAD-01).
/// </summary>
public static class EngineJson
{
    public static ChatPage ReadPage(string json) => Read(json, EngineJsonContext.Default.ChatPage);

    public static ChatChanges ReadChanges(string json) => Read(json, EngineJsonContext.Default.ChatChanges);

    public static UnreadCounts ReadUnread(string json) => Read(json, EngineJsonContext.Default.UnreadCounts);

    /// <summary>A chat as it opens; <see langword="null"/> when there is no such chat (an empty answer).</summary>
    public static ChatOpening? ReadOpening(string json) =>
        json.Length == 0 ? null : Read(json, EngineJsonContext.Default.ChatOpening);

    public static MessagePage ReadMessagePage(string json) => Read(json, EngineJsonContext.Default.MessagePage);

    public static MessageChanges ReadMessageChanges(string json) => Read(json, EngineJsonContext.Default.MessageChanges);

    public static byte[]? ReadThumbnail(string json) => Read(json, EngineJsonContext.Default.ThumbnailAnswer).Data;

    public static bool ReadMarked(string json) => Read(json, EngineJsonContext.Default.MarkedAnswer).Marked;

    /// <summary>
    /// The new core's events in one batch of the bridge's event stream. The batch can hold the old
    /// core's events too; they are skipped. A malformed event is skipped, not the batch.
    /// </summary>
    public static IReadOnlyList<EngineEvent> ReadEvents(ReadOnlySpan<byte> batch)
    {
        var events = new List<EngineEvent>();
        using var document = Parse(batch);
        if (document?.RootElement.ValueKind != JsonValueKind.Array) return events;

        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            switch (type.GetString())
            {
                case "engineRev" when element.TryGetProperty("rev", out var rev) && rev.TryGetInt64(out var value):
                    events.Add(new EngineEvent.Revision(value));
                    break;
                case "engineStatus" when ReadStatus(element) is { } status:
                    events.Add(new EngineEvent.StatusChanged(status));
                    break;
            }
        }

        return events;
    }

    private static JsonDocument? Parse(ReadOnlySpan<byte> batch)
    {
        try
        {
            var reader = new Utf8JsonReader(batch);
            return JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static EngineStatus? ReadStatus(JsonElement element)
    {
        EnginePhase? phase = Text(element, "phase") switch
        {
            "connecting" => EnginePhase.Connecting,
            "linking" => EnginePhase.Linking,
            "connected" => EnginePhase.Connected,
            "ended" => EnginePhase.Ended,
            _ => null,
        };
        if (phase is null) return null;

        var end = Text(element, "end") switch
        {
            null => EngineEnd.None,
            "notLinked" => EngineEnd.NotLinked,
            "loggedOut" => EngineEnd.LoggedOut,
            "replaced" => EngineEnd.Replaced,
            "banned" => EngineEnd.Banned,
            "outdated" => EngineEnd.Outdated,
            _ => EngineEnd.Refused,
        };
        var code = Text(element, "code");
        if (phase == EnginePhase.Linking && string.IsNullOrEmpty(code)) return null;

        return new EngineStatus(
            phase.Value,
            Number(element, "catchingUp"),
            code,
            Number(element, "validMs"),
            phase == EnginePhase.Ended ? end : EngineEnd.None,
            Number(element, "bannedForMs"));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static T Read<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, type) ?? throw new EngineException(EngineError.InvalidResponse);
        }
        catch (JsonException)
        {
            // The text can hold names and messages: only the kind of the failure is kept (SEC-LOG-01).
            throw new EngineException(EngineError.InvalidResponse);
        }
    }
}

/// <summary>One event of the new core.</summary>
public abstract record EngineEvent
{
    /// <summary>The store has something newer than <paramref name="Rev"/>; only the newest one matters.</summary>
    public sealed record Revision(long Rev) : EngineEvent;

    public sealed record StatusChanged(EngineStatus Status) : EngineEvent;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ChatPage))]
[JsonSerializable(typeof(ChatChanges))]
[JsonSerializable(typeof(UnreadCounts))]
[JsonSerializable(typeof(ChatOpening))]
[JsonSerializable(typeof(MessagePage))]
[JsonSerializable(typeof(MessageChanges))]
[JsonSerializable(typeof(ThumbnailAnswer))]
[JsonSerializable(typeof(MarkedAnswer))]
internal sealed partial class EngineJsonContext : JsonSerializerContext;
