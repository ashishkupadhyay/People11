using System.Text.Json;

namespace People.Core.Engine;

// Changes to a message from this PC (plan-09 D2b), as the Rust side writes them in
// native\whatsapp-bridge\src\engine\changes.rs and ffi\message_rows.rs. Keep the two in step.

/// <summary>The changes of the user's that wait for WhatsApp on a message (<see cref="MessageRow.Pending"/>).</summary>
[Flags]
public enum PendingChange
{
    None = 0,
    React = 1,
    /// <summary>New words: "Edited" shows with the clock.</summary>
    Edit = 2,
    /// <summary>Delete for everyone: "Deleting…" with the clock, until WhatsApp has it.</summary>
    DeleteForEveryone = 4,
    DeleteForMe = 8,
    Star = 16,
    Pin = 32,
    Unpin = 64,
    /// <summary>Keep and Unkeep (E2): the core's outbox kinds 16 and 17, so bits 12 and 13.</summary>
    Keep = 4096,
    Unkeep = 8192,
}

/// <summary>A change to a message, or to a chat (E1: <see cref="Mute"/>, <see cref="Unmute"/>), as a refusal names it.</summary>
public enum ChangeKind
{
    React,
    Edit,
    DeleteForEveryone,
    DeleteForMe,
    Star,
    Pin,
    Unpin,
    Mute,
    Unmute,
    /// <summary>Keep in chat on a disappearing message, and its undo (E2).</summary>
    Keep,
    Unkeep,
}

/// <summary>
/// WhatsApp refused a change, or the core gave up on it: what was there is back (REL-SEND-05).
/// <see cref="Message"/> is 0 for a change to the chat (<see cref="IsChatChange"/>).
/// </summary>
public sealed record ChangeRefusal(long Chat, long Message, ChangeKind Kind)
{
    public bool IsChatChange => Kind is ChangeKind.Mute or ChangeKind.Unmute;
}

/// <summary>
/// A message from someone else that came live and is worth a notification (D5a, UX-NOTIF-07): unread,
/// in a chat that isn't muted. <see cref="Locked"/>: the user locked the chat, so its notification says
/// nothing of who wrote or what. With a <see cref="Reactor"/>, it is that person's reaction
/// <see cref="Emoji"/> at <see cref="AtMs"/> to the user's own message (UX-NOTIF-19).
/// </summary>
public sealed record IncomingMessage(long Chat, long Message, long TsMs, bool Locked, long Reactor = 0, string? Emoji = null, long AtMs = 0)
{
    public MessagePlace Place => new(TsMs, Message);

    public bool IsReaction => Reactor > 0;

    /// <summary>When it came: the reaction's time, else the message's.</summary>
    public MessagePlace When => new(IsReaction ? AtMs : TsMs, Message);
}

/// <summary>How an edit went (UX-CHAT-43).</summary>
public enum EditResult
{
    /// <summary>The new words show, and go to WhatsApp.</summary>
    Done,
    /// <summary>WhatsApp's time for edits is over.</summary>
    TooLate,
    /// <summary>Not a text of the user's that WhatsApp has, or deleted meanwhile.</summary>
    NotEditable,
    /// <summary>No words, or the same words.</summary>
    BadText,
}

/// <summary>For whom a message is deleted (UX-CTRL-04).</summary>
public enum DeleteScope
{
    Everyone = 1,
    Me = 2,
}

/// <summary>
/// How long a pin lasts: the phone's 24 hours, 7 days and Always. Always goes as 0 seconds, as the
/// phone sends it (D2b test), and such a pin never ends (<see cref="NeverEnds"/>); the phone no longer
/// offers 30 days.
/// </summary>
public static class PinDurations
{
    public const long Day = 24 * 3600;
    public const long Week = 7 * Day;
    public const long Always = 0;
    /// <summary>An Always pin's end, from the core: the largest time.</summary>
    public const long NeverEnds = long.MaxValue;
    /// <summary>The most pins a chat has, as WhatsApp Web offers (Ashish's check); a fifth replaces the oldest.</summary>
    public const int Most = 4;
}

/// <summary>A pinned message of a chat, for the bar under its header (D2b).</summary>
/// <param name="PinnedMs">When it was pinned: the newest pin shows first.</param>
/// <param name="EndsMs">When it unpins by itself; <see cref="PinDurations.NeverEnds"/> for an Always pin.</param>
public sealed record PinnedRow(
    long Id,
    long TsMs,
    MessageKind Kind,
    string? Text,
    string? Caption,
    JsonElement? Details,
    bool HasThumbnail,
    PersonRow Sender,
    MediaRow? Media,
    long PinnedMs,
    long EndsMs,
    PinnedAlbum? Album = null)
{
    /// <summary>The same pin of the same message: rows from the core are new each time.</summary>
    public bool SameAs(PinnedRow other) =>
        Id == other.Id && PinnedMs == other.PinnedMs && EndsMs == other.EndsMs && Text == other.Text && Caption == other.Caption
        && HasThumbnail == other.HasThumbnail && Sender == other.Sender && Kind == other.Kind && TsMs == other.TsMs
        && (Album is null ? other.Album is null : other.Album is { } album && Album.Items.SequenceEqual(album.Items) && Album.Videos == album.Videos);

    /// <summary>A whole album's pin pins <paramref name="message"/> too, as one of its photos or videos.</summary>
    public bool Covers(long message) => Id == message || Album?.Items.Contains(message) == true;

    /// <summary>As a message row, for the words a quote uses.</summary>
    public MessageRow AsMessage() => new(Id, string.Empty, TsMs, TimeSource.WhatsApp, Kind, Text, Caption, Details, null, 0,
        MessageAck.Read, null, 0, 0, false, false, HasThumbnail, Sender, null, Media, null, []);
}

/// <summary>
/// A whole album pinned, as the phone pins it (joined-build test): by its header, which the store keeps
/// only by its ID, with the album's photos and videos there now, oldest first. Its pin's
/// <see cref="PinnedRow.TsMs"/> is the first one's.
/// </summary>
public sealed record PinnedAlbum(int Photos, int Videos, IReadOnlyList<long> Items);

internal sealed record DoneAnswer(bool Done, string? Why = null);
