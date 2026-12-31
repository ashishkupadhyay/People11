namespace People.Core.Engine;

/// <summary>What a file the user sends goes as (plan-09 D4b): the core's kinds of <c>pe_send_media</c>.</summary>
public enum OutgoingKind
{
    Image,
    Video,
    Audio,
    Voice,
    Document,
}

/// <summary>
/// A file the user sends, ready for the core: the path of the copy that goes (a photo's standard copy,
/// or the file itself), and what the app read of it with Windows' decoders. The core never decodes.
/// </summary>
/// <param name="Path">Only read, and copied into the media folder at once (SEC-IPC-08).</param>
public sealed record OutgoingFile(string Path, OutgoingKind Kind)
{
    public string? Caption { get; init; }

    /// <summary>The message it answers; 0 none.</summary>
    public long Quoted { get; init; }

    /// <summary>A document's name as the user sees it.</summary>
    public string? FileName { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public long DurationMs { get; init; }

    /// <summary>A voice note's bars, one byte each, at most 64.</summary>
    public byte[]? Waveform { get; init; }

    /// <summary>The small JPEG in the message (at most 16 KB).</summary>
    public byte[]? Thumbnail { get; init; }

    /// <summary>The album it is in, from <see cref="IEngineClient.NewAlbumAsync"/>.</summary>
    public string? Album { get; init; }

    /// <summary>A photo's or video's HD copy, which goes as a second message after it (UX-CHAT-35).</summary>
    public HdCopy? Hd { get; init; }

    /// <summary>
    /// A photo or video sent as a document whose place comes out of it (UX-CHAT-131): People turned it into
    /// one, or the user chose Remove. Without it a document goes byte for byte. A photo or video sent as one
    /// always loses its place, without this.
    /// </summary>
    public bool Clean { get; init; }
}

/// <summary>
/// WhatsApp's size limits per kind, in bytes (UX-CHAT-33): the server's once it sent them, the old
/// core's fallbacks before.
/// </summary>
public sealed record MediaLimits(long Image, long Video, long Audio, long Document)
{
    /// <summary>Before the core answers: WhatsApp's help pages' numbers (plan-02 stage 2).</summary>
    public static MediaLimits Fallback { get; } = new(16L << 20, 64L << 20, 16L << 20, 2L << 30);

    public long For(OutgoingKind kind) => kind switch
    {
        OutgoingKind.Image => Image,
        OutgoingKind.Video => Video,
        OutgoingKind.Audio or OutgoingKind.Voice => Audio,
        _ => Document,
    };
}

public enum UploadPhase
{
    /// <summary>
    /// The app makes a video's copies (d15): Done of Total is how far, both copies together. The app's
    /// own phase, never the core's; the core's <see cref="Preparing"/> follows.
    /// </summary>
    Copying,
    /// <summary>Its encrypted copy is made, or checked again after a restart.</summary>
    Preparing,
    Uploading,
    /// <summary>The server has it: the message goes now, and Cancel is too late.</summary>
    Uploaded,
    Stopped,
}

/// <summary><paramref name="Done"/> of <paramref name="Total"/> bytes of message <paramref name="Message"/>'s file are on the server.</summary>
public readonly record struct UploadProgress(long Message, UploadPhase Phase, long Done, long Total);
