using System.Text.Json;

namespace People.Core.Engine;

// An open chat's messages from the new core (plan-09 stage C2), as the Rust side writes them in
// native\whatsapp-bridge\src\engine\ffi\message_rows.rs. Keep the two in step: EngineJson reads them.
// Every row is immutable (ADR-P4): a change comes as a new row.

/// <summary>A message's position in its chat: WhatsApp's time, then the store's ID.</summary>
public readonly record struct MessagePlace(long TsMs, long Id) : IComparable<MessagePlace>
{
    public static readonly MessagePlace Start = new(0, 0);

    /// <summary>Negative when this place is older than <paramref name="other"/>.</summary>
    public int CompareTo(MessagePlace other)
    {
        var order = TsMs.CompareTo(other.TsMs);
        return order != 0 ? order : Id.CompareTo(other.Id);
    }

    public static bool operator <(MessagePlace a, MessagePlace b) => a.CompareTo(b) < 0;
    public static bool operator >(MessagePlace a, MessagePlace b) => a.CompareTo(b) > 0;
    public static bool operator <=(MessagePlace a, MessagePlace b) => a.CompareTo(b) <= 0;
    public static bool operator >=(MessagePlace a, MessagePlace b) => a.CompareTo(b) >= 0;
}

/// <summary>Where a page of messages is read from.</summary>
public enum MessagePart
{
    /// <summary>The messages before a place, without it.</summary>
    Before = 1,
    /// <summary>A place and the messages after it: to read again what is on the screen.</summary>
    From = 2,
}

/// <summary>Where a message's file is.</summary>
public enum MediaState
{
    Remote = 0,
    Downloading = 1,
    Here = 2,
    Failed = 3,
    /// <summary>WhatsApp no longer has it.</summary>
    Expired = 4,
    /// <summary>The sender's phone sent it again, but its copy can't be opened (C3b retest 3).</summary>
    Unreadable = 5,
}

/// <summary>Where the time of a message comes from.</summary>
public enum TimeSource
{
    WhatsApp = 0,
    /// <summary>This PC's, while it is being sent.</summary>
    ThisPc = 1,
    None = 2,
    /// <summary>That of a later change, such as an edit, until the message itself comes.</summary>
    LaterChange = 3,
}

/// <summary>The message a message answers, as it was sent along.</summary>
public sealed record QuoteRow(string WaId, MessageKind? Kind, string? Preview, PersonRow? Sender);

/// <summary>A message's file.</summary>
/// <param name="Waveform">A voice note's bars, one byte each.</param>
public sealed record MediaRow(
    MediaState State,
    bool Hd,
    string? Mime,
    string? FileName,
    long? Size,
    long? Width,
    long? Height,
    long? DurationMs,
    byte[]? Waveform,
    string? LocalPath);

/// <summary>
/// The larger preview of a link or a document on WhatsApp's own servers (C3a retest), fetched with
/// <c>pe_preview</c>. Its sides are known before it comes, so the bubble keeps its shape.
/// </summary>
public sealed record SharpPreviewRow(MediaState State, long? Width, long? Height, string? LocalPath);

public sealed record ReactionRow(string Emoji, long TsMs, PersonRow Sender);

/// <summary>One message.</summary>
/// <param name="Details">What a kind has beside its words: a notice's type and values, a poll's options, a place.</param>
/// <param name="Named">A notice's people, in the order of its values; null where a value isn't one.</param>
/// <param name="Forwarded">0, or how often it was forwarded: 5 and more is "forwarded many times".</param>
/// <param name="EditedTsMs">When it was last edited; 0 never.</param>
/// <param name="ExpiresMs">When a disappearing message goes; 0 never.</param>
public sealed record MessageRow(
    long Id,
    string WaId,
    long TsMs,
    TimeSource TsSource,
    MessageKind Kind,
    string? Text,
    string? Caption,
    JsonElement? Details,
    IReadOnlyList<PersonRow?>? Named,
    long Forwarded,
    MessageAck Ack,
    long? SendError,
    long EditedTsMs,
    long ExpiresMs,
    bool Revoked,
    bool Starred,
    bool HasThumbnail,
    PersonRow Sender,
    QuoteRow? Quote,
    MediaRow? Media,
    SharpPreviewRow? Preview,
    IReadOnlyList<ReactionRow> Reactions)
{
    public MessagePlace Place => new(TsMs, Id);

    public bool IsMine => Sender.IsMe;

    public bool IsEdited => EditedTsMs > 0;

    /// <summary>Records compare lists by reference; rows from the core are new each time, so compare what shows.</summary>
    public bool SameAs(MessageRow other) =>
        this with { Details = null, Named = null, Reactions = [], Media = Media is null ? null : Media with { Waveform = null } }
            == other with { Details = null, Named = null, Reactions = [], Media = other.Media is null ? null : other.Media with { Waveform = null } }
        && (Media?.Waveform ?? []).AsSpan().SequenceEqual(other.Media?.Waveform ?? [])
        && Reactions.SequenceEqual(other.Reactions)
        && (Named ?? []).SequenceEqual(other.Named ?? [])
        && (Details?.GetRawText() ?? string.Empty) == (other.Details?.GetRawText() ?? string.Empty);
}

/// <summary>A chat as it opens.</summary>
/// <param name="Read">Read up to here: the "unread messages" line goes after it.</param>
/// <param name="Members">A group's members, saved names first, without the user.</param>
/// <param name="MovedTo">The chat became part of this one: open it instead.</param>
/// <param name="Messages">The newest messages, oldest first.</param>
/// <param name="More">There are older ones.</param>
public sealed record ChatOpening(
    long Rev,
    MessagePlace Read,
    long Unread,
    IReadOnlyList<PersonRow> Members,
    long? MovedTo,
    IReadOnlyList<MessageRow> Messages,
    bool More);

/// <summary>A page of messages, oldest first. <paramref name="More"/>: there are more in the direction read.</summary>
public sealed record MessagePage(long Rev, IReadOnlyList<MessageRow> Messages, bool More);

/// <summary>What changed in an open chat after a revision, from a place on.</summary>
/// <param name="Messages">New and changed messages, oldest first.</param>
/// <param name="Gone">Deleted for the user: they leave the screen.</param>
/// <param name="Count">How many messages that part has now. Another number than the app's: read it again.</param>
/// <param name="People">People with another name or picture: rows that show them are read again.</param>
/// <param name="MovedTo">The chat became part of this one.</param>
public sealed record MessageChanges(
    long Rev,
    IReadOnlyList<MessageRow> Messages,
    IReadOnlyList<long> Gone,
    long Count,
    IReadOnlyList<long> People,
    long? MovedTo);

internal sealed record ThumbnailAnswer(byte[]? Data);

internal sealed record MarkedAnswer(bool Marked);

internal sealed record DownloadAnswer(string Path);

internal sealed record PictureAnswer(string? Path);

internal sealed record PersonPhotoAnswer(string? Path, long? Chat);

/// <summary>
/// A person's profile photo (plan-09 C3c): a group's sender, or a shared contact's number. The
/// photo's full path or null, and their chat with the user or null.
/// </summary>
public sealed record PersonPhoto(string? Path, long? Chat);
