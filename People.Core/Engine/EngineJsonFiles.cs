using System.Text.Json;
using System.Text.Json.Serialization;

namespace People.Core.Engine;

/// <summary>Sending files (plan-09 D4b): <c>engine/ffi/media_sending.rs</c>'s JSON, checked as the rest (SEC-FFI-02).</summary>
public static partial class EngineJson
{
    /// <summary><c>pe_send_media</c>'s options; the thumbnail goes beside, as bytes.</summary>
    public static string WriteSendOptions(OutgoingFile file)
    {
        var options = new SendOptions(
            KindName(file.Kind),
            string.IsNullOrWhiteSpace(file.Caption) ? null : file.Caption,
            file.Quoted > 0 ? file.Quoted : null,
            file.Kind == OutgoingKind.Document && !string.IsNullOrWhiteSpace(file.FileName) ? file.FileName : null,
            file.Width > 0 ? file.Width : null,
            file.Height > 0 ? file.Height : null,
            file.DurationMs > 0 ? file.DurationMs : null,
            file.Kind == OutgoingKind.Voice && file.Waveform is { Length: > 0 } bars ? Convert.ToBase64String(bars) : null,
            file.Album,
            HasHd(file) ? file.Hd!.Path : null,
            HasHd(file) ? file.Hd!.Width : null,
            HasHd(file) ? file.Hd!.Height : null,
            file.Kind == OutgoingKind.Document && file.Clean ? true : null);
        return JsonSerializer.Serialize(options, EngineJsonContext.Default.SendOptions);
    }

    /// <summary>The core takes an HD copy of a photo or a video only.</summary>
    private static bool HasHd(OutgoingFile file) => file.Hd is not null && file.Kind is OutgoingKind.Image or OutgoingKind.Video;

    private static string KindName(OutgoingKind kind) => kind switch
    {
        OutgoingKind.Image => "image",
        OutgoingKind.Video => "video",
        OutgoingKind.Audio => "audio",
        OutgoingKind.Voice => "voice",
        _ => "document",
    };

    /// <summary>A new album's ID: letters and digits only, as the core makes them.</summary>
    public static string ReadAlbum(string json) =>
        Read(json, EngineJsonContext.Default.AlbumAnswer).Album is { Length: > 0 and <= 64 } album && album.All(char.IsAsciiLetterOrDigit)
            ? album
            : throw new EngineException(EngineError.InvalidResponse, "album");

    /// <summary>Cancel's answer: stopped, too late, or nothing on its way (null).</summary>
    public static bool? ReadStopped(string json) => Read(json, EngineJsonContext.Default.StoppedAnswer).Stopped;

    /// <summary><c>pe_media_ready</c>'s answer: the file went with its message, or the user deleted it meanwhile (false).</summary>
    public static bool ReadStored(string json) => Read(json, EngineJsonContext.Default.StoredAnswer).Stored;

    public static MediaLimits ReadLimits(string json) =>
        Read(json, EngineJsonContext.Default.MediaLimits) is { Image: > 0, Video: > 0, Audio: > 0, Document: > 0 } limits
            ? limits
            : throw new EngineException(EngineError.InvalidResponse, "limits");

    /// <summary>An upload's progress, with the store's ID as text; another ID (an HD copy's) is skipped.</summary>
    private static UploadProgress? ReadUpload(JsonElement element)
    {
        if (!long.TryParse(Text(element, "messageId"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) || id <= 0) return null;
        UploadPhase? phase = Text(element, "phase") switch
        {
            "preparing" => UploadPhase.Preparing,
            "uploading" => UploadPhase.Uploading,
            "uploaded" => UploadPhase.Uploaded,
            "stopped" => UploadPhase.Stopped,
            _ => null,
        };
        var (done, total) = (Number(element, "done"), Number(element, "total"));
        return phase is { } known && done >= 0 && total >= 0 ? new UploadProgress(id, known, done, total) : null;
    }
}

/// <summary><c>pe_send_media</c>'s options; what doesn't apply is left out.</summary>
internal sealed record SendOptions(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Caption,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Quoted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FileName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Width,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? DurationMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Waveform,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Album,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HdPath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HdWidth,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HdHeight,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Clean);

internal sealed record AlbumAnswer(string Album);

internal sealed record StoppedAnswer(bool? Stopped);

internal sealed record StoredAnswer(bool Stored);
