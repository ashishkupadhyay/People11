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
/// <param name="MsgId">The message itself, when the store has it (D2 test): its small picture shows in the quote.</param>
/// <param name="DurationMs">A voice note's or a video's length, from the store.</param>
/// <param name="TsMs">The message's own time, with <paramref name="MsgId"/> its place: a click on the quote goes there.</param>
public sealed record QuoteRow(string WaId, MessageKind? Kind, string? Preview, PersonRow? Sender,
    long? MsgId = null, bool? HasThumbnail = null, long? DurationMs = null, long? TsMs = null, QuotedAlbumRow? Album = null);

/// <summary>A quote of a whole grid (d9 retest): its album's photos and videos here; MsgId is the first one.</summary>
public sealed record QuotedAlbumRow(int Photos, int Videos);

/// <summary>A message's file.</summary>
/// <param name="Waveform">A voice note's bars, one byte each.</param>
/// <param name="Uploading">The user's file isn't on WhatsApp's server yet, nor stopped (D4b): the ring with Cancel (UX-CHAT-32).</param>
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
    string? LocalPath,
    bool Uploading = false);

/// <summary>
/// The larger preview of a link or a document on WhatsApp's own servers (C3a retest), fetched with
/// <c>pe_preview</c>. Its sides are known before it comes, so the bubble keeps its shape.
/// </summary>
public sealed record SharpPreviewRow(MediaState State, long? Width, long? Height, string? LocalPath);

public sealed record ReactionRow(string Emoji, long TsMs, PersonRow Sender);

/// <summary>A person the words mention, and their chat with the user, if there is one (plan-09 C4 item 5).</summary>
public sealed record MentionRow(PersonRow Person, long? Chat);

/// <summary>One message.</summary>
/// <param name="Details">What a kind has beside its words: a notice's type and values, a poll's options, a place.</param>
/// <param name="Named">A notice's people, in the order of its values; null where a value isn't one.</param>
/// <param name="Forwarded">0, or how often it was forwarded: 5 and more is "forwarded many times".</param>
/// <param name="EditedTsMs">When it was last edited; 0 never.</param>
/// <param name="ExpiresMs">When a disappearing message goes; 0 never.</param>
/// <param name="Mentioned">The mentions in the words the core knows, by their digits ("@491111").</param>
/// <param name="Numbers">The phone numbers in the words that have a chat here, by their digits as written.</param>
/// <param name="Kept">Someone kept it in the chat ("Keep in chat"): it stays when its time is up.</param>
/// <param name="Pending">The user's changes to it that wait for WhatsApp (D2b).</param>
/// <param name="AlbumReactions">A photo or video of an album: the reactions on the whole grid, which the phone puts on the album's header (d9 retest).</param>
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
    IReadOnlyList<ReactionRow> Reactions,
    IReadOnlyDictionary<string, MentionRow>? Mentioned = null,
    IReadOnlyDictionary<string, long>? Numbers = null,
    long ShownMs = 0,
    bool Kept = false,
    PendingChange Pending = PendingChange.None,
    IReadOnlyList<ReactionRow>? AlbumReactions = null)
{
    public MessagePlace Place => new(TsMs, Id);

    /// <summary>
    /// The time the bubble shows (D2 test): a message the user wrote here shows when it was written,
    /// as on the phone, also when it went later. The order and the day headers keep <see cref="TsMs"/>.
    /// </summary>
    public long ShownTsMs => ShownMs > 0 ? ShownMs : TsMs;

    public bool IsMine => Sender.IsMe;

    public bool IsEdited => EditedTsMs > 0;

    /// <summary>The user deleted it for everyone and WhatsApp hasn't said yes yet: "Deleting…" (D2b).</summary>
    public bool IsDeleting => Pending.HasFlag(PendingChange.DeleteForEveryone) && !Revoked;

    /// <summary>Records compare lists by reference; rows from the core are new each time, so compare what shows.</summary>
    public bool SameAs(MessageRow other) =>
        this with { Details = null, Named = null, Reactions = [], Mentioned = null, Numbers = null, Media = Media is null ? null : Media with { Waveform = null } }
            == other with { Details = null, Named = null, Reactions = [], Mentioned = null, Numbers = null, Media = other.Media is null ? null : other.Media with { Waveform = null } }
        && Same(Mentioned, other.Mentioned)
        && Same(Numbers, other.Numbers)
        && (Media?.Waveform ?? []).AsSpan().SequenceEqual(other.Media?.Waveform ?? [])
        && Reactions.SequenceEqual(other.Reactions)
        && (Named ?? []).SequenceEqual(other.Named ?? [])
        && (Details?.GetRawText() ?? string.Empty) == (other.Details?.GetRawText() ?? string.Empty);

    private static bool Same<T>(IReadOnlyDictionary<string, T>? a, IReadOnlyDictionary<string, T>? b) =>
        (a?.Count ?? 0) == (b?.Count ?? 0)
        && (a is null || a.All(pair => b!.TryGetValue(pair.Key, out var value) && EqualityComparer<T>.Default.Equals(pair.Value, value)));
}

/// <summary>A chat as it opens.</summary>
/// <param name="Read">Read up to here: the "unread messages" line goes after it.</param>
/// <param name="Members">A group's members, saved names first, without the user.</param>
/// <param name="MovedTo">The chat became part of this one: open it instead.</param>
/// <param name="Messages">The newest messages, oldest first.</param>
/// <param name="More">There are older ones.</param>
/// <param name="MarkedUnread">Marked unread, on the phone or here: opening it reads it, even with nothing new (C4).</param>
/// <param name="Draft">The text the user left in the message box (D1).</param>
/// <param name="DraftQuoted">The message the draft's reply bar answers (D2).</param>
/// <param name="Admin">The user is an admin of the group (D2b): they may delete anyone's message for everyone.</param>
/// <param name="CanPin">The user may pin here: not in a group where only admins change its settings, unless an admin.</param>
/// <param name="Pins">The chat's pinned messages, the newest pin first (D2b).</param>
/// <param name="EditLimitS">How long WhatsApp offers Edit on a message, in seconds (its own setting).</param>
public sealed record ChatOpening(
    long Rev,
    MessagePlace Read,
    long Unread,
    IReadOnlyList<PersonRow> Members,
    long? MovedTo,
    IReadOnlyList<MessageRow> Messages,
    bool More,
    bool MarkedUnread = false,
    string? Draft = null,
    MessageRow? DraftQuoted = null,
    bool Admin = false,
    bool CanPin = false,
    IReadOnlyList<PinnedRow>? Pins = null,
    long EditLimitS = 900);

/// <summary>A page of messages, oldest first. <paramref name="More"/>: there are more in the direction read.</summary>
public sealed record MessagePage(long Rev, IReadOnlyList<MessageRow> Messages, bool More);

/// <summary>What changed in an open chat after a revision, from a place on.</summary>
/// <param name="Messages">New and changed messages, oldest first.</param>
/// <param name="Gone">Deleted for the user: they leave the screen.</param>
/// <param name="Count">How many messages that part has now. Another number than the app's: read it again.</param>
/// <param name="People">People with another name or picture: rows that show them are read again.</param>
/// <param name="MovedTo">The chat became part of this one.</param>
/// <param name="Pins">The chat's pinned messages now, the newest pin first (D2b).</param>
public sealed record MessageChanges(
    long Rev,
    IReadOnlyList<MessageRow> Messages,
    IReadOnlyList<long> Gone,
    long Count,
    IReadOnlyList<long> People,
    long? MovedTo,
    IReadOnlyList<PinnedRow>? Pins = null);

internal sealed record ThumbnailAnswer(byte[]? Data);

internal sealed record MarkedAnswer(bool Marked);

internal sealed record SentAnswer(long Id);

internal sealed record DownloadAnswer(string Path);

internal sealed record PictureAnswer(string? Path);

internal sealed record PersonPhotoAnswer(string? Path, long? Chat);

/// <summary>
/// A person's profile photo (plan-09 C3c): a group's sender, or a shared contact's number. The
/// photo's full path or null, and their chat with the user or null.
/// </summary>
public sealed record PersonPhoto(string? Path, long? Chat);
