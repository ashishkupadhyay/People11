using System.Text.Json;

namespace People.Core.Engine;

// What the new core (plan-09) hands to the app, as the Rust side writes it in
// native\whatsapp-bridge\src\engine\ffi\rows.rs. Keep the two in step: EngineJson reads them.
// Every row is immutable (ADR-P4): a change comes as a new row.

/// <summary>Where a chat is shown. The numbers are the store's.</summary>
public enum ChatFolder
{
    /// <summary>Not shown any more: cleared, deleted or nothing to show.</summary>
    Hidden = 0,
    Chats = 1,
    Archived = 2,
    Locked = 3,
}

public enum ChatKind
{
    Person = 0,
    Group = 1,
    Broadcast = 2,
}

/// <summary>Whether the user can write in a chat, or why not (plan D1; <c>sends.rs</c>).</summary>
public enum ChatWriting
{
    Yes = 0,
    /// <summary>A group where only admins can send, and the user isn't one.</summary>
    AdminsOnly = 1,
    /// <summary>A group the user left or was removed from.</summary>
    NotMember = 2,
    /// <summary>A broadcast list's chat, or a status: WhatsApp has no writing there from a linked device.</summary>
    Broadcast = 3,
}

/// <summary>The kind of a message, as the store keeps it (<c>ingest/content.rs</c>).</summary>
public enum MessageKind
{
    Missing = 0,
    Text = 1,
    Image = 2,
    Video = 3,
    VideoNote = 4,
    Gif = 5,
    Audio = 6,
    Voice = 7,
    Document = 8,
    Sticker = 9,
    Location = 10,
    LiveLocation = 11,
    Contacts = 12,
    Poll = 13,
    GroupInvite = 14,
    Event = 15,
    System = 16,
    Unsupported = 17,
    Undecryptable = 18,
    ViewOnce = 19,
}

/// <summary>How far a message of the user got.</summary>
public enum MessageAck
{
    Pending = 0,
    Server = 1,
    Delivered = 2,
    Read = 3,
    Played = 4,
}

/// <summary>A person. Id 0 is the user.</summary>
/// <param name="Saved">The name is from the phone's contacts; otherwise the person chose it (ADR-006).</param>
/// <param name="FirstName">The first name in the phone's contacts, only beside a saved name: group previews use it.</param>
/// <param name="HiddenNumber">
/// The partly hidden number WhatsApp's server shows for someone whose number is hidden ("+91 ••••61"),
/// only when they have no name: shown, without "~", when the app knows no number either (C3b retest 3).
/// </param>
/// <param name="Verified">
/// A business whose name WhatsApp verified (the blue badge, UX-CHAT-61): without a saved name,
/// <paramref name="Name"/> is that verified name, shown as it is, without "~".
/// </param>
public sealed record PersonRow(long Id, string? Jid, string? Name, bool Saved, string? FirstName = null, string? HiddenNumber = null, bool Verified = false)
{
    public bool IsMe => Id == 0;
}

/// <summary>The newest message of a chat, as far as a row of the list shows it.</summary>
public sealed record PreviewRow(
    long MsgId,
    MessageKind Kind,
    string? Text,
    string? FileName,
    long? DurationMs,
    bool Revoked,
    MessageAck Ack,
    long? SendError,
    PersonRow Sender,
    PreviewReaction? Reaction = null,
    PreviewNotice? Notice = null,
    IReadOnlyDictionary<string, string?>? Mentions = null,
    PreviewAlbum? Album = null);

/// <summary>The photos and videos of the album the newest one belongs to (C5 retest: "1 photo, 1 video", as WhatsApp Web has it).</summary>
public sealed record PreviewAlbum(int Photos, int Videos);

/// <summary>
/// A notice that is a chat's line because the chat has no message (C5 retest): its time, its details
/// and the people among its values, as an open chat has them.
/// </summary>
public sealed record PreviewNotice(long TsMs, JsonElement Details, IReadOnlyList<PersonRow?>? Named = null);

/// <summary>
/// A reaction newer than the chat's last message, which its row shows instead (plan-09 C4 item 4):
/// the user's own, or someone's to the user's message.
/// </summary>
/// <param name="Name">Who reacted, for someone else: the first name from the contacts, or their own.</param>
/// <param name="Kind">The kind of the message reacted to; <paramref name="Text"/> its words, if any.</param>
/// <param name="Album">For a reaction to a whole grid, its photos and videos ("6 photos", d10 test of 2026-12-29).</param>
/// <param name="Mentions">The names of the people the words reacted to mention, as <see cref="PreviewRow.Mentions"/> (d17 test).</param>
public sealed record PreviewReaction(string Emoji, bool ByMe, string? Name, MessageKind Kind, string? Text, string? FileName = null, long? DurationMs = null,
    PreviewAlbum? Album = null, IReadOnlyDictionary<string, string?>? Mentions = null);

/// <summary>One row of the chat list.</summary>
/// <param name="LastTsMs">The preview's time; without one, the last time something happened.</param>
/// <param name="Jid">The chat's own ID; <see langword="null"/> when <see cref="Person"/> has it.</param>
/// <param name="MutedUntilMs">0 not muted, <see cref="MutedAlways"/> for good, else when the mute ends (Unix ms).</param>
/// <param name="Person">The other person in a chat of two.</param>
/// <param name="Draft">The draft the row shows instead of the newest message, "Draft: …", dated <paramref name="LastTsMs"/> (D2).</param>
public sealed record ChatRow(
    long Id,
    ChatKind Kind,
    ChatFolder Folder,
    long PinnedTsMs,
    long LastTsMs,
    string? Jid,
    string? Title,
    string? AvatarId,
    long Unread,
    bool MarkedUnread,
    long MutedUntilMs,
    long EphemeralExpiryS,
    bool HistoryComplete,
    PersonRow? Person,
    PreviewRow? Preview,
    string? Picture = null,
    bool PictureDue = false,
    ChatWriting Writing = ChatWriting.Yes,
    string? Draft = null,
    long ShownMs = 0)
{
    /// <summary>The time the row shows: its newest message's as its bubble shows it (D2 test); the order keeps <see cref="LastTsMs"/>.</summary>
    public long ShownTsMs => ShownMs > 0 ? ShownMs : LastTsMs;

    public bool IsPinned => PinnedTsMs > 0;

    public ChatPlace Place => new(PinnedTsMs, LastTsMs, Id);

    /// <summary><see cref="MutedUntilMs"/> of a chat muted for good, as the phone keeps it.</summary>
    public const long MutedAlways = -1;

    /// <summary>Muted at <paramref name="nowMs"/>: a mute that has ended shows unmuted, with nothing written (E1).</summary>
    public bool IsMutedAt(long nowMs) => MutedUntilMs == MutedAlways || MutedUntilMs > nowMs;
}

/// <summary>A row's position in its folder: pinned first, then the newest, then the highest ID.</summary>
public readonly record struct ChatPlace(long PinnedTsMs, long LastTsMs, long Id) : IComparable<ChatPlace>
{
    /// <summary>Negative when this place is shown above <paramref name="other"/>.</summary>
    public int CompareTo(ChatPlace other)
    {
        var order = other.PinnedTsMs.CompareTo(PinnedTsMs);
        if (order != 0) return order;
        order = other.LastTsMs.CompareTo(LastTsMs);
        return order != 0 ? order : other.Id.CompareTo(Id);
    }
}

/// <summary>A page of chats and the store's revision when it was read.</summary>
public sealed record ChatPage(long Rev, IReadOnlyList<ChatRow> Chats);

/// <summary>A chat's downloaded files: how many, and their bytes (Free up space, UX-CHAT-52).</summary>
public sealed record ChatMedia(long Files, long Bytes);

/// <summary>
/// Message info (plan-09 D3, F-MSG-08): the user's own message's time and who it went to. In a group
/// that is the members when it was sent (or now, for one stored before People kept them), and anyone a
/// receipt came from; in a chat of two, the other person.
/// </summary>
public sealed record MessageInfo(bool Group, long SentMs, IReadOnlyList<MessageInfoPerson> People, HdCopyInfo? Hd = null);

/// <summary>The HD copy that went with the user's photo or video: its sides and size (d9 retest).</summary>
public sealed record HdCopyInfo(long Width, long Height, long Size);

/// <summary>When one person got, read and played the message: each null while it hasn't come. A read one was delivered too.</summary>
public sealed record MessageInfoPerson(PersonRow Person, long? DeliveredMs, long? ReadMs, long? PlayedMs);

/// <summary>A chat that became part of another one.</summary>
public sealed record MergedChat(long Gone, long Into);

/// <summary>Everything that changed after a revision.</summary>
/// <param name="Chats">Chats with any change. With <see cref="ChatFolder.Hidden"/> they leave the list.</param>
/// <param name="People">People with another name or picture.</param>
/// <param name="HistoryWaiting">Pieces of history from the phone that aren't stored yet.</param>
public sealed record ChatChanges(
    long Rev,
    IReadOnlyList<ChatRow> Chats,
    IReadOnlyList<MergedChat> Merged,
    IReadOnlyList<long> People,
    long HistoryWaiting);

/// <summary>
/// What is unread in the chat list (muted and archived chats don't count), the archive's size, and
/// how many archived chats have something unread: the Archived row's number, as on the phone.
/// </summary>
/// <summary>
/// The user's messages (texts and files) and changes to messages still on their way to WhatsApp (D5b),
/// and apart the photos and videos whose copies are still being made, which a quit loses (d15), and the
/// HD copies of videos the app is still making after their standard copy, which a quit loses too (d16;
/// the app counts these, <see cref="EngineMedia.HdCopiesMaking"/>, the core knows nothing of them yet).
/// </summary>
public sealed record StillSending(long Messages, long Changes, long Preparing = 0, long HdPreparing = 0)
{
    public static readonly StillSending None = new(0, 0);

    public bool Any => Messages > 0 || Changes > 0 || Preparing > 0 || HdPreparing > 0;
}

public sealed record UnreadCounts(long Chats, long Messages, long Archived, long ArchivedUnread)
{
    public static readonly UnreadCounts None = new(0, 0, 0, 0);
}

public enum EnginePhase
{
    Connecting,
    /// <summary>A code to scan is on screen.</summary>
    Linking,
    Connected,
    Ended,
}

/// <summary>Why the core stopped for good.</summary>
public enum EngineEnd
{
    None,
    /// <summary>The account was never linked; the core asks for a code next.</summary>
    NotLinked,
    /// <summary>The phone removed this device.</summary>
    LoggedOut,
    /// <summary>Another copy of this device connected.</summary>
    Replaced,
    Banned,
    /// <summary>WhatsApp no longer accepts this version.</summary>
    Outdated,
    /// <summary>WhatsApp refused the connection for another reason.</summary>
    Refused,
}

/// <summary>The connection, as the core reports it.</summary>
/// <param name="CatchingUp">Messages the server still holds for this device after a connect.</param>
/// <param name="Code">The code to show as a QR code while <see cref="EnginePhase.Linking"/>. It goes to the screen only.</param>
/// <param name="Logout">Why WhatsApp ended the link, for the log (C3a test): its code, while connecting or not, and whether this device was removed.</param>
public sealed record EngineStatus(
    EnginePhase Phase,
    long CatchingUp = 0,
    string? Code = null,
    long ValidMs = 0,
    EngineEnd End = EngineEnd.None,
    long BannedForMs = 0,
    EngineLogout? Logout = null)
{
    public static readonly EngineStatus Starting = new(EnginePhase.Connecting);

    /// <summary>Hides the code from logs and records printed in tests (SEC-LOG-01); the logout's numbers only.</summary>
    public override string ToString() => Logout is { } why
        ? $"{Phase} (catching up {CatchingUp}, end {End}, code {why.Code}, on connect {why.OnConnect}, device removed {why.DeviceRemoved})"
        : $"{Phase} (catching up {CatchingUp}, end {End})";
}

/// <summary>The server's logout code, whether it came while connecting, and whether it said this device was removed.</summary>
public sealed record EngineLogout(long Code, bool OnConnect, bool DeviceRemoved);

/// <summary>Where a forward went (plan-09 D5c): the new message in <paramref name="Chat"/>, or 0 when it was <paramref name="Refused"/> (the chat is gone, or the user can't write there).</summary>
public sealed record ForwardedTo(long Chat, long Message, bool Refused);
