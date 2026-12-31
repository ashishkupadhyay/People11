namespace People.Core.Engine;

/// <summary>
/// The new WhatsApp core (plan-09), one account. <c>People.Interop.Engine.EngineClient</c> runs it in
/// the bridge DLL; the tests use a fake, so nothing above this interface needs the DLL.
/// </summary>
/// <remarks>Events are raised on a thread-pool thread, never on the UI thread or a bridge thread.</remarks>
public interface IEngineClient
{
    /// <summary>The newest connection state.</summary>
    EngineStatus Status { get; }

    event EventHandler<EngineStatus>? StatusChanged;

    /// <summary>The store has something newer than this revision.</summary>
    event EventHandler<long>? RevisionChanged;

    /// <summary>
    /// Opens the account in <paramref name="folder"/>, or makes a new one, and connects. Throws
    /// <see cref="EngineException"/>: <see cref="EngineError.KeyLost"/> means the folder has to be
    /// forgotten and the PC linked again.
    /// </summary>
    Task StartAsync(string folder, CancellationToken ct = default);

    /// <summary>A page of chats in <paramref name="folder"/>, after <paramref name="after"/> or from the top.</summary>
    Task<ChatPage> ReadChatsAsync(ChatFolder folder, ChatPlace? after, int count, CancellationToken ct = default);

    /// <summary>
    /// Chat <paramref name="id"/> in any folder, or the chat it became part of; null when there is none
    /// (C3c: a contact card's "Message" opens a chat the list hasn't read yet).
    /// </summary>
    Task<ChatRow?> ReadChatAsync(long id, CancellationToken ct = default);

    /// <summary>Everything that changed after <paramref name="rev"/>.</summary>
    Task<ChatChanges> ReadChangesAsync(long rev, CancellationToken ct = default);

    Task<UnreadCounts> ReadUnreadAsync(CancellationToken ct = default);

    /// <summary>The user's messages and changes still on their way, which go at the next start (UX-NOTIF-15).</summary>
    Task<StillSending> ReadSendingAsync(CancellationToken ct = default);

    /// <summary>
    /// A chat as it opens: where it was read, its members and its newest <paramref name="count"/>
    /// messages. <see langword="null"/> when there is no such chat.
    /// </summary>
    Task<ChatOpening?> OpenChatAsync(long chat, int count, CancellationToken ct = default);

    /// <summary>The <paramref name="count"/> messages before <paramref name="place"/>, or from it on.</summary>
    Task<MessagePage> ReadMessagesAsync(long chat, MessagePart part, MessagePlace place, int count, CancellationToken ct = default);

    /// <summary>What changed after <paramref name="rev"/> in <paramref name="chat"/>, from <paramref name="from"/> on.</summary>
    Task<MessageChanges> ReadMessageChangesAsync(long chat, MessagePlace from, long rev, CancellationToken ct = default);

    /// <summary>The small picture a message carries; <see langword="null"/> when it has none.</summary>
    Task<byte[]?> ReadThumbnailAsync(long message, CancellationToken ct = default);

    /// <summary>
    /// The user read <paramref name="chat"/> up to <paramref name="upTo"/> on this PC: its counts clear
    /// at once and WhatsApp hears of it when connected. False when it was read that far already.
    /// </summary>
    Task<bool> MarkReadAsync(long chat, MessagePlace upTo, CancellationToken ct = default);

    /// <summary>
    /// The user played received voice note <paramref name="message"/> on this PC: it shows played at
    /// once and its sender hears of it when connected, unless read receipts are off on the phone
    /// (plan C3 decision 4). False when it was played already or isn't a received note.
    /// </summary>
    Task<bool> MarkPlayedAsync(long message, CancellationToken ct = default);

    /// <summary>
    /// The full path of message <paramref name="message"/>'s file in <paramref name="folder"/>, downloaded
    /// first when it isn't there (plan-09 C3a). Three download at once, the one asked last first; two
    /// asks for one file share its download. Throws <see cref="EngineException"/>: <see cref="EngineError.Gone"/>,
    /// <see cref="EngineError.NoAnswer"/>, <see cref="EngineError.Unreadable"/>, <see cref="EngineError.Cancelled"/>,
    /// <see cref="EngineError.Network"/> or <see cref="EngineError.Io"/>. The core remembers Gone and
    /// Unreadable: they come again at once, after a restart too, until <paramref name="again"/> (the
    /// user's "Try again") asks the phone once more (C3b retest 3).
    /// </summary>
    Task<string> DownloadAsync(long message, string folder, bool again = false, CancellationToken ct = default);

    /// <summary>
    /// Message <paramref name="message"/>'s larger preview, a link's picture or a document's first
    /// page, in <paramref name="folder"/>. <see cref="EngineError.Gone"/> when there is none to have.
    /// </summary>
    Task<string> PreviewAsync(long message, string folder, CancellationToken ct = default);

    /// <summary>
    /// Chat <paramref name="chat"/>'s profile photo in the avatars folder <paramref name="folder"/>,
    /// asked for from WhatsApp when due (at most once a day unless it changed); null when it has none
    /// to show (C3b).
    /// </summary>
    Task<string?> PictureAsync(long chat, string folder, CancellationToken ct = default);

    /// <summary>
    /// The profile photo of the person WhatsApp knows by <paramref name="jid"/> (a number's or a LID;
    /// C3c): a group's sender, or a shared contact, with the same once-a-day rule as
    /// <see cref="PictureAsync"/>, and their chat with the user.
    /// </summary>
    Task<PersonPhoto> PersonPhotoAsync(string jid, string folder, CancellationToken ct = default);

    /// <summary>The user's own message <paramref name="message"/>'s info (D3, F-MSG-08); null for another's.</summary>
    Task<MessageInfo?> MessageInfoAsync(long message, CancellationToken ct = default);

    /// <summary>Chat <paramref name="chat"/>'s downloaded files: what "Free up space" frees (UX-CHAT-52).</summary>
    Task<ChatMedia> ChatMediaAsync(long chat, CancellationToken ct = default);

    /// <summary>
    /// Free up space (UX-CHAT-52): deletes chat <paramref name="chat"/>'s downloaded files from the
    /// media folder <paramref name="folder"/>; the messages stay. Answers what went.
    /// </summary>
    Task<ChatMedia> FreeChatMediaAsync(long chat, string folder, CancellationToken ct = default);

    /// <summary>
    /// The app kept video <paramref name="message"/>'s first frame beside it in the media folder
    /// <paramref name="folder"/>, <paramref name="bytes"/> long: it counts towards the folder's limit and
    /// goes with the video (<see cref="EngineVideoFrames"/>). False when the video is no longer here.
    /// </summary>
    Task<bool> FrameKeptAsync(long message, long bytes, string folder, CancellationToken ct = default);

    /// <summary>Stops message <paramref name="message"/>'s download, waiting or running. False when none was running.</summary>
    bool CancelDownload(long message);

    /// <summary>
    /// The user sent <paramref name="text"/> in chat <paramref name="chat"/> (plan D1): stored at once
    /// with the clock, and sent while connected, again after a restart or a lost connection under the
    /// same ID, until WhatsApp takes it or refuses it. Answers the message's ID. Throws
    /// <see cref="EngineException"/>: <see cref="EngineError.Gone"/> without the chat, and
    /// <see cref="EngineError.CantWrite"/> where the user can't write (<see cref="ChatRow.Writing"/>).
    /// </summary>
    /// <remarks>
    /// <paramref name="quoted"/>: the message it answers (D2), 0 none; one that went meanwhile is left out.
    /// <paramref name="link"/>: the preview of a link in the text (D2), stored with it and sent on every
    /// try; the core leaves it out when its link isn't in the text.
    /// </remarks>
    Task<long> SendTextAsync(long chat, string text, long quoted = 0, SentLink? link = null, CancellationToken ct = default);

    /// <summary>
    /// The user forwarded <paramref name="message"/> to <paramref name="chats"/> (plan-09 D5c, 1 to
    /// <see cref="Forwarding.MostChats"/>): a new message in each, marked forwarded, stored at once and
    /// sent while connected; a file goes with WhatsApp's copy, without an upload. Answers each chat in
    /// order. Throws <see cref="EngineException"/> with <see cref="EngineError.CantForward"/> when the
    /// message can't be forwarded (deleted meanwhile, view-once, a kind this core can't send, a file gone
    /// from the server) or the chats are too many for it.
    /// </summary>
    Task<IReadOnlyList<ForwardedTo>> ForwardAsync(long message, IReadOnlyList<long> chats, CancellationToken ct = default);

    /// <summary>
    /// The forward picker's "Frequently contacted" (fix 5, UX-CHAT-42): the chats the user wrote to
    /// most in the last 30 days, at least three messages each, most first, at most five; never locked ones.
    /// </summary>
    Task<IReadOnlyList<long>> FrequentChatsAsync(CancellationToken ct = default);

    /// <summary>Whether the person known by <paramref name="jid"/> (a phone number's JID) is in group <paramref name="chat"/> now (D6).</summary>
    Task<bool> IsMemberAsync(long chat, string jid, CancellationToken ct = default);

    /// <summary>"Add to group" (D6): asks WhatsApp to add them, while connected; nothing is kept for later.</summary>
    Task<MemberAdded> AddMemberAsync(long chat, string jid, CancellationToken ct = default);

    /// <summary>
    /// "Get older messages from your phone" (E3): asks the phone for the 50 messages before chat
    /// <paramref name="chat"/>'s oldest one and answers once they are stored, read, with no notification.
    /// The core keeps WhatsApp's limits; nothing is asked offline or kept for later.
    /// </summary>
    Task<OlderAnswer> RequestOlderAsync(long chat, CancellationToken ct = default);

    /// <summary>
    /// The user sent <paramref name="file"/> in chat <paramref name="chat"/> (plan D4b): copied into the
    /// media folder <paramref name="folder"/> and encrypted off the app's threads, stored at once, then
    /// uploaded and sent while connected, again after a restart, until WhatsApp takes it or refuses it.
    /// Answers the message's ID; the bubble shows its file at once. Throws <see cref="EngineException"/>:
    /// <see cref="EngineError.TooLarge"/> over WhatsApp's limit for its kind, <see cref="EngineError.Io"/>
    /// when the file can't be read, and as <see cref="SendTextAsync"/> does.
    /// </summary>
    Task<long> SendMediaAsync(long chat, OutgoingFile file, string folder, CancellationToken ct = default);

    /// <summary>
    /// A photo or video the user sent in chat <paramref name="chat"/>, stored at once while the app makes
    /// its copies (d9 retest: its bubble took about 3 s): its bubble shows with the ring, in its place, and
    /// Cancel and Delete work meanwhile. <see cref="OutgoingFile.Path"/> is the user's own file, only named
    /// for its type. Answers the message's ID; the file follows with <see cref="MediaReadyAsync"/>.
    /// </summary>
    Task<long> StartMediaAsync(long chat, OutgoingFile file, string folder, CancellationToken ct = default);

    /// <summary>
    /// The file of message <paramref name="message"/> that <see cref="StartMediaAsync"/> stored: copied,
    /// encrypted and stored as <see cref="SendMediaAsync"/> does, then uploaded. False: the user deleted it
    /// meanwhile. When it throws, the message is gone again, as a file that was never stored.
    /// </summary>
    Task<bool> MediaReadyAsync(long message, OutgoingFile file, string folder, CancellationToken ct = default);

    /// <summary>
    /// The HD copy of photo or video <paramref name="message"/>, made after its message went on its way
    /// (31 Dec: a video's message waited for both its copies): copied, encrypted and uploaded, then
    /// sent after the message's ack, linked to it as the phone's. The message itself doesn't change. False:
    /// it can't take one any more (deleted, cancelled, or the copy is over WhatsApp's limit).
    /// </summary>
    Task<bool> HdReadyAsync(long message, HdCopy hd, string folder, CancellationToken ct = default);

    /// <summary>
    /// Whether the photo or video at <paramref name="path"/> says where it was taken (UX-CHAT-131), for the
    /// panel's line on one sent as a document: from a few KB of its headers, never its picture, off the UI
    /// thread. Needs no connection.
    /// </summary>
    Task<WhereTaken> WhereTakenAsync(string path, CancellationToken ct = default);

    /// <summary>
    /// A new album of <paramref name="images"/> photos and <paramref name="videos"/> videos in chat
    /// <paramref name="chat"/>, two to 30 (UX-CHAT-44): its ID, which each of its files carries in
    /// <see cref="OutgoingFile.Album"/>. Its header goes before them.
    /// </summary>
    Task<string> NewAlbumAsync(long chat, int images, int videos, CancellationToken ct = default);

    /// <summary>
    /// Cancel on file <paramref name="message"/>'s upload (UX-CHAT-32): true it stopped, and the message
    /// is "Not sent" with Try again; false too late, the server has the file and the message goes;
    /// null it isn't a file on its way.
    /// </summary>
    Task<bool?> CancelUploadAsync(long message, CancellationToken ct = default);

    /// <summary>WhatsApp's size limits per kind (UX-CHAT-33).</summary>
    Task<MediaLimits> MediaLimitsAsync(CancellationToken ct = default);

    /// <summary>How far an upload got (UX-CHAT-32).</summary>
    event EventHandler<UploadProgress>? UploadProgressed;

    /// <summary>
    /// "Try again" (<paramref name="again"/>) or "Delete" on message <paramref name="message"/> that
    /// wasn't sent (UX-CHAT-29). False when it isn't such a message.
    /// </summary>
    Task<bool> UnsentAsync(long message, bool again, CancellationToken ct = default);

    /// <summary>
    /// Keeps <paramref name="text"/> and the message the reply bar answers (<paramref name="quoted"/>,
    /// 0 none) as chat <paramref name="chat"/>'s draft; both empty forget it. They come back in
    /// <see cref="ChatOpening.Draft"/> and <see cref="ChatOpening.DraftQuoted"/>. <paramref name="leaving"/>:
    /// the user left the chat, so the chat list shows it now (<see cref="ChatRow.Draft"/>, D2); saves
    /// while typing don't move the row.
    /// </summary>
    Task SaveDraftAsync(long chat, string text, long quoted = 0, bool leaving = false, CancellationToken ct = default);

    /// <summary>
    /// The user's reaction <paramref name="emoji"/> to <paramref name="message"/>, or none (empty), D2b: it
    /// shows at once and goes to WhatsApp when connected, until WhatsApp takes it or refuses it
    /// (<see cref="ChangeRefused"/>). False when the message can't take one.
    /// </summary>
    Task<bool> ReactAsync(long message, string emoji, CancellationToken ct = default);

    /// <summary>The user's reaction to the whole album photo or video <paramref name="item"/> is in, as the phone reacts to a grid (d9 retest).</summary>
    Task<bool> ReactAlbumAsync(long item, string emoji, CancellationToken ct = default);

    /// <summary>
    /// The user's new words for their own text <paramref name="message"/> (UX-CHAT-43): they show with
    /// "Edited" and the clock until WhatsApp has them. WhatsApp's time for edits is the core's, from
    /// the server. Throws <see cref="EngineException"/> with <see cref="EngineError.TooLong"/>.
    /// </summary>
    Task<EditResult> EditAsync(long message, string text, CancellationToken ct = default);

    /// <summary>
    /// Deletes <paramref name="message"/> for everyone (it shows "Deleting…" until WhatsApp has it) or
    /// for the user (it goes at once, and the phone hears of it after <paramref name="undoMs"/> unless
    /// <see cref="UndoDeleteAsync"/> comes first). False when it can't be deleted so.
    /// </summary>
    Task<bool> DeleteAsync(long message, DeleteScope scope, long undoMs = 0, CancellationToken ct = default);

    /// <summary>
    /// The Undo of a delete for me (<paramref name="undo"/>): the message comes back. Not
    /// <paramref name="undo"/>: the notice closed, so the delete goes now. False when there was none waiting.
    /// </summary>
    Task<bool> UndoDeleteAsync(long message, bool undo, CancellationToken ct = default);

    /// <summary>Stars or unstars <paramref name="message"/>, here and on the phone.</summary>
    Task<bool> StarAsync(long message, bool starred, CancellationToken ct = default);

    /// <summary>
    /// Keeps disappearing <paramref name="message"/> in the chat for everyone (<paramref name="kept"/>), or
    /// undoes the user's keep of their own message (E2, ABI 19). False where the core doesn't allow it.
    /// </summary>
    Task<bool> KeepAsync(long message, bool kept, CancellationToken ct = default);

    /// <summary>
    /// Pins <paramref name="message"/> for everyone for <paramref name="durationS"/> (<see cref="PinDurations"/>);
    /// with three pins already, the oldest is unpinned. False where the user can't pin.
    /// </summary>
    Task<bool> PinAsync(long message, long durationS, CancellationToken ct = default);

    Task<bool> UnpinAsync(long message, CancellationToken ct = default);

    /// <summary>
    /// Pins the whole album photo or video <paramref name="item"/> is in, as the phone does (joined-build
    /// test); as <see cref="PinAsync"/> otherwise. False when it is in no album or the user can't pin.
    /// </summary>
    Task<bool> PinAlbumAsync(long item, long durationS, CancellationToken ct = default);

    /// <summary>
    /// Mutes <paramref name="chat"/> until <paramref name="untilMs"/> (Unix ms; <see cref="ChatRow.MutedAlways"/>:
    /// always) or unmutes it (0), here at once and on the phone when connected (E1). An Undo is the same
    /// call with the earlier <see cref="ChatRow.MutedUntilMs"/>. False when there is no such chat.
    /// </summary>
    Task<bool> MuteAsync(long chat, long untilMs, CancellationToken ct = default);

    /// <summary>Changes WhatsApp refused, or that the core gave up on: what was there is back (REL-SEND-05).</summary>
    event EventHandler<IReadOnlyList<ChangeRefusal>>? ChangeRefused;

    /// <summary>How far a download got.</summary>
    event EventHandler<DownloadProgress>? DownloadProgressed;

    /// <summary>Who types where, the whole list each time it changes (D2). Only <see cref="EngineTyping"/> listens.</summary>
    event EventHandler<IReadOnlyList<ChatTyping>>? TypingChanged;

    /// <summary>Messages from others that came live and are worth a notification (D5a). Only <see cref="EngineNotifications"/> listens.</summary>
    event EventHandler<IReadOnlyList<IncomingMessage>>? MessagesArrived;

    /// <summary>
    /// The user is at People's window (<paramref name="present"/>) with chat <paramref name="chat"/>
    /// open, 0 none (D2). Only <see cref="EnginePresence"/> calls it. Returns at once and never throws:
    /// the core keeps it for the next connection.
    /// </summary>
    void SetPresent(bool present, long chat);

    /// <summary>
    /// The user types in chat <paramref name="chat"/>'s box, or stopped (D2): "typing…" goes while
    /// connected and present, "paused" while connected. Nothing is kept for later. Returns at once
    /// and never throws.
    /// </summary>
    void SetTyping(long chat, bool typing);

    /// <summary>Tries to connect now: the network is back, or the PC woke up.</summary>
    void ReconnectNow();

    /// <summary>
    /// Windows' network changed. Without any network, downloads end at once with
    /// <see cref="EngineError.Network"/> and the connection is dropped; with one, the core connects
    /// now or checks the connection with a quick ping (C3a retest).
    /// </summary>
    void NetworkChanged(bool hasNetwork);

    /// <summary>Disconnects, stores what has come and closes the files. Also when nothing runs.</summary>
    Task ShutDownAsync();

    /// <summary>Deletes the account's files in <paramref name="folder"/> after the phone removed this device. Only after <see cref="ShutDownAsync"/>.</summary>
    Task ForgetAsync(string folder);
}

/// <summary>What a photo or video says of where it was taken (<see cref="IEngineClient.WhereTakenAsync"/>, UX-CHAT-131).</summary>
public enum WhereTaken
{
    /// <summary>Nothing: it goes as it is.</summary>
    Nowhere,
    /// <summary>It says, and People can take it out (the panel's Remove).</summary>
    Removable,
    /// <summary>It says, as Windows read it, but People can't take it out in place (a HEIC photo).</summary>
    Kept,
    /// <summary>People can't read its structure, so it can't tell: the panel says nothing.</summary>
    Unknown,
}

public enum EngineError
{
    /// <summary>The core isn't started, or was shut down.</summary>
    NotStarted,
    /// <summary>It is starting or stopping: try again.</summary>
    Busy,
    /// <summary>The store's key is gone or the store is damaged: link again (SEC-DATA-04).</summary>
    KeyLost,
    /// <summary>A newer People made the store.</summary>
    TooNew,
    /// <summary>A file couldn't be read or written.</summary>
    Io,
    /// <summary>The bridge's answer failed its checks (SEC-FFI-02).</summary>
    InvalidResponse,
    /// <summary>The bridge isn't there or speaks another version (ARCH-FFI-13).</summary>
    BridgeMissing,
    /// <summary>WhatsApp no longer has the file and the sender's phone couldn't give it again (UX-CHAT-34).</summary>
    Gone,
    /// <summary>The user's phone, asked to upload the file again, didn't answer: it is off or offline.</summary>
    NoAnswer,
    /// <summary>The phone's new copy of the file can't be opened with the message's key.</summary>
    Unreadable,
    /// <summary>The connection broke or isn't there: another try can work.</summary>
    Network,
    /// <summary>Stopped by the user or a sign-out.</summary>
    Cancelled,
    /// <summary>The user can't write in the chat (D1): only admins can, or the user left.</summary>
    CantWrite,
    /// <summary>The text is longer than WhatsApp takes.</summary>
    TooLong,
    /// <summary>The file is over WhatsApp's limit for its kind (UX-CHAT-33).</summary>
    TooLarge,
    /// <summary>A photo or video sent as it is couldn't have where it was taken removed: send a copy of it instead.</summary>
    Unclean,
    /// <summary>The message can't be forwarded, or not to that many chats (D5c).</summary>
    CantForward,
    Other,
}

/// <summary><paramref name="Written"/> of <paramref name="Total"/> bytes of message <paramref name="Message"/>'s file; Total is 0 while unknown.</summary>
public readonly record struct DownloadProgress(long Message, long Written, long Total);

/// <summary>A call to the new core failed. Its message holds no names or content (SEC-LOG-01).</summary>
public sealed class EngineException(EngineError error, string? detail = null)
    : Exception(detail is null ? $"The new core failed: {error}." : $"The new core failed: {error} ({detail}).")
{
    public EngineError Error { get; } = error;
}

/// <summary>A link's preview as the user sends it (D2): the link as it is in the text, its words, and a small JPEG.</summary>
/// <param name="Picture">A larger JPEG (D2 test), for the phone's large card; null when the page's picture is small.</param>
public sealed record SentLink(string Link, string? Title, string? Description, byte[]? Thumbnail,
    byte[]? Picture = null, int PictureWidth = 0, int PictureHeight = 0);
