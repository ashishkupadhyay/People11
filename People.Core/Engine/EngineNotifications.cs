using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// A message notification as the new core words it (D5a): the chat's name and the line the chat list
/// shows, with the sender in a group. A locked chat's says nothing of who or what.
/// </summary>
public sealed record MessageNotice(long Chat, long Message, long TsMs, string Title, string Body, bool IsGroup, bool Locked, string? PicturePath, string ColorSeed, bool IsReaction = false);

/// <summary>Shows and clears the new core's notifications: Windows' notifications in the app, a fake in tests.</summary>
public interface IMessageNotifier
{
    /// <summary>Shows <paramref name="notice"/> in place of the chat's earlier one (UX-NOTIF-06).</summary>
    void Show(MessageNotice notice);

    /// <summary>"Couldn't send your reply" with "Open chat", for chat <paramref name="chat"/> (A5).</summary>
    void ShowReplyFailed(long chat, string title);

    /// <summary>Takes away chat <paramref name="chat"/>'s notifications.</summary>
    void Clear(long chat);

    /// <summary>Takes away only chat <paramref name="chat"/>'s message notification, not a reaction's.</summary>
    void ClearMessage(long chat);
}

/// <summary>
/// The new core's message notifications (plan-09 D5a, UX-NOTIF-04 to UX-NOTIF-07). The core says which
/// messages came live and are worth one (from someone else, unread, the chat not muted); this words them
/// from the chat's row, skips the chat open in the window, and takes a reply or "Mark as read" from a
/// notification back to the core. Activation arguments are untrusted: a chat that isn't in the store
/// does nothing (SEC-IPC-01, SEC-IPC-03). Nothing of a message goes to the log (SEC-LOG-01).
/// </summary>
public sealed class EngineNotifications
{
    /// <summary>The longest reply a notification sends, as the old core's notifications.</summary>
    public const int MaxReply = 4096;

    /// <summary>The setting for reactions to the user's messages: on unless turned off (UX-NOTIF-19).</summary>
    public const string ReactionsSetting = "ReactionNotificationsEnabled";

    /// <summary>The setting for message previews in notifications: on unless turned off (UX-NOTIF-09, Ashish's choice of 27 Dec).</summary>
    public const string PreviewsSetting = "NotificationPreviewsEnabled";

    /// <summary>Chats with a message notification showing, to take it away when the chat is read on the phone.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> _showing = new();
    private int _checking;
    private int _checkAgain;

    private readonly IEngineClient _engine;
    private readonly IMessageNotifier _notifier;
    private readonly Func<string, string> _text;
    private readonly ILogger<EngineNotifications>? _logger;

    public EngineNotifications(IEngineClient engine, IMessageNotifier notifier, Func<string, string> text, ILogger<EngineNotifications>? logger = null)
    {
        (_engine, _notifier, _text, _logger) = (engine, notifier, text, logger);
        engine.MessagesArrived += (_, messages) => _ = ArrivedAsync(messages);
        engine.RevisionChanged += (_, _) => _ = CheckReadAsync();
    }

    /// <summary>
    /// Whether chat <paramref name="chat"/> is open in the window and the user can see it: then no
    /// notification shows for it (UX-NOTIF-07). Set by the app; any thread.
    /// </summary>
    public Func<long, bool> IsShown { get; set; } = _ => false;

    /// <summary>Whether notifications are on in Settings. Set by the app; any thread.</summary>
    public Func<bool> AreOn { get; set; } = () => true;

    /// <summary>Whether reactions to the user's messages notify too (Settings, on by default). Any thread.</summary>
    public Func<bool> ReactionsAreOn { get; set; } = () => true;

    /// <summary>
    /// Whether notifications show what was written (Settings, on by default; UX-NOTIF-09, SEC-PRIV-03).
    /// Off, they say who or which chat wrote, with no words and no picture, reactions too. Any thread.
    /// </summary>
    public Func<bool> PreviewsAreOn { get; set; } = () => true;

    /// <summary>The chat's picture on disk, as the list shows it; null for the people icon or initials.</summary>
    public Func<ChatRow, string?> PictureOf { get; set; } = _ => null;

    internal async Task ArrivedAsync(IReadOnlyList<IncomingMessage> messages)
    {
        if (!AreOn()) return;
        var reactions = ReactionsAreOn();
        // One notification per chat for its newest message, and one for its newest reaction to the
        // user's messages: each replaces the chat's earlier one of its kind.
        var newestOfEach = messages.Where(message => reactions || !message.IsReaction)
            .GroupBy(message => (message.Chat, message.IsReaction))
            .Select(kind => kind.MaxBy(message => message.When)!);
        foreach (var newest in newestOfEach)
        {
            if (IsShown(newest.Chat)) continue;
            try
            {
                // An archived chat stays quiet, messages and reactions, as on the phone (d9 retest). A
                // message that takes the chat out of the archive (Keep chats archived off) finds it in Chats.
                if (await _engine.ReadChatAsync(newest.Chat) is not { Folder: not ChatFolder.Archived } row) continue;
                _notifier.Show(Word(row, newest));
                if (!newest.IsReaction) _showing[newest.Chat] = 0;
            }
            catch (Exception ex) when (ex is EngineException or OperationCanceledException)
            {
                _logger?.LogInformation("A notification's chat couldn't be read: {Kind}", ex.GetType().Name);
            }
        }
    }

    /// <summary>What a notification for <paramref name="message"/> in <paramref name="row"/> says.</summary>
    internal MessageNotice Word(ChatRow row, IncomingMessage message)
    {
        var isGroup = row.Kind != ChatKind.Person;
        if (message.Locked)
        {
            return new MessageNotice(row.Id, message.Message, message.TsMs, _text("EngineNotifyLockedTitle"), _text("EngineNotifyNewMessage"), isGroup, true, null, ChatRowText.ColorSeed(row), message.IsReaction);
        }
        var title = ChatRowText.Title(row, _text);
        if (!PreviewsAreOn()) return Hidden(row, message, title, isGroup);
        if (message.IsReaction)
        {
            // The list's line when it shows this reaction ("Ben reacted 👍 to "…""), else the emoji alone.
            var said = row.Preview is { Reaction: { ByMe: false } reaction } && reaction.Emoji == message.Emoji
                ? ChatRowText.Preview(row, _text).Body
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, _text("EngineNotifyReacted"), message.Emoji);
            return new MessageNotice(row.Id, message.Message, message.TsMs, title, said, isGroup, false, PictureOf(row), ChatRowText.ColorSeed(row), true);
        }
        var (sender, body, _) = ChatRowText.Preview(row, _text);
        // The row's line is someone else's newest message; one of the user's own after it says nothing new.
        if (row.Preview is not { Sender.IsMe: false } || string.IsNullOrWhiteSpace(body))
        {
            (sender, body) = (string.Empty, _text("EngineNotifyNewMessage"));
        }
        var line = isGroup && sender.Length > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, _text("EngineNotifySenderLine"), sender, body) : body;
        return new MessageNotice(row.Id, message.Message, message.TsMs, title, line, isGroup, false, PictureOf(row), ChatRowText.ColorSeed(row));
    }

    /// <summary>
    /// Previews hidden (UX-NOTIF-09): the chat's name, and in a group who wrote ("Ben: New message"); for a
    /// reaction, who reacted when the list knows ("Ben reacted to your message"). No words, no emoji, no
    /// picture: the circle shows the initials. A locked chat's notice is the same either way.
    /// </summary>
    private MessageNotice Hidden(ChatRow row, IncomingMessage message, string title, bool isGroup)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        string line;
        if (message.IsReaction)
        {
            line = isGroup && row.Preview is { Reaction: { ByMe: false, Name: { Length: > 0 } name } reaction } && reaction.Emoji == message.Emoji
                ? string.Format(culture, _text("EngineNotifyReactedBy"), name)
                : _text("EngineNotifyReactedHidden");
        }
        else
        {
            var sender = row.Preview is { Sender.IsMe: false } ? ChatRowText.Preview(row, _text).Sender.Trim().TrimEnd(':') : string.Empty;
            line = isGroup && sender.Length > 0
                ? string.Format(culture, _text("EngineNotifySenderLine"), sender, _text("EngineNotifyNewMessage"))
                : _text("EngineNotifyNewMessage");
        }
        return new MessageNotice(row.Id, message.Message, message.TsMs, title, line, isGroup, false, null, ChatRowText.ColorSeed(row), message.IsReaction);
    }

    /// <summary>
    /// A reply typed in chat <paramref name="chat"/>'s notification goes as a typed message does, through
    /// the outbox, and shows in the chat as Sending, Sent or Not sent (A5). When it can't even be stored,
    /// a notification says so. False when nothing was sent.
    /// </summary>
    public async Task<bool> ReplyAsync(long chat, string? text)
    {
        var words = text?.Trim() ?? string.Empty;
        if (chat <= 0 || words.Length == 0) return false;
        if (words.Length > MaxReply) words = words[..MaxReply];
        ChatRow? row = null;
        try
        {
            row = await _engine.ReadChatAsync(chat);
            if (row is null) return false; // not a chat of the store (SEC-IPC-03)
            await _engine.SendTextAsync(chat, words);
            Cleared(chat);
            return true;
        }
        catch (Exception ex) when (ex is EngineException or OperationCanceledException)
        {
            _logger?.LogWarning("A reply from a notification wasn't stored: {Kind}", ex.GetType().Name);
            _notifier.ShowReplyFailed(chat, row is null ? _text("EngineNotifyNewMessage") : ChatRowText.Title(row, _text));
            return false;
        }
    }

    /// <summary>"Mark as read" in chat <paramref name="chat"/>'s notification: the chat is read up to that message, as on the phone.</summary>
    public async Task<bool> MarkReadAsync(long chat, MessagePlace upTo)
    {
        if (chat <= 0 || upTo.Id <= 0) return false;
        Cleared(chat);
        try
        {
            return await _engine.ReadChatAsync(chat) is not null && await _engine.MarkReadAsync(chat, upTo);
        }
        catch (Exception ex) when (ex is EngineException or OperationCanceledException)
        {
            _logger?.LogInformation("Mark as read from a notification didn't go: {Kind}", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>The user opened chat <paramref name="chat"/>: its notifications go (UX-NOTIF-06).</summary>
    public void Opened(long chat)
    {
        if (chat > 0) Cleared(chat);
    }

    private void Cleared(long chat)
    {
        _showing.TryRemove(chat, out _);
        _notifier.Clear(chat);
    }

    /// <summary>
    /// After a change in the store: a chat whose message notification shows and that the user read on
    /// the phone (no longer unread, not marked unread) loses it, as on the phone. A reaction's stays
    /// until the chat is opened here. One look at a time; a change during it asks for one more.
    /// </summary>
    internal async Task CheckReadAsync()
    {
        if (_showing.IsEmpty) return;
        Interlocked.Exchange(ref _checkAgain, 1);
        // A change that comes just as a look ends starts the next one.
        while (Volatile.Read(ref _checkAgain) == 1)
        {
            if (Interlocked.Exchange(ref _checking, 1) == 1) return;
            try
            {
                while (Interlocked.Exchange(ref _checkAgain, 0) == 1)
                {
                    foreach (var chat in _showing.Keys)
                    {
                        var row = await _engine.ReadChatAsync(chat);
                        if (row is { Unread: > 0 } or { MarkedUnread: true }) continue;
                        if (_showing.TryRemove(chat, out _)) _notifier.ClearMessage(chat);
                    }
                }
            }
            catch (Exception ex) when (ex is EngineException or OperationCanceledException)
            {
                _logger?.LogInformation("Read chats weren't checked for notifications: {Kind}", ex.GetType().Name);
            }
            finally
            {
                Volatile.Write(ref _checking, 0);
            }
        }
    }
}
