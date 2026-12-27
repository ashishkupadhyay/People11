using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// The open chat's message box (plan-09 stage D1): its text, kept per chat as a draft, and sending.
/// A sent text goes to the chat it was written in, whatever is on the screen by the time the core
/// answers (pitfall on <c>CurrentChat</c>); sends go one after the other, so their order holds. The
/// core stores a text before anything goes out, so once <see cref="SendAsync"/> returned the message
/// is safe: the clock, then the ticks, or "Not sent" with Try again (UX-CHAT-29). Nothing of the text
/// is logged (SEC-LOG-01). UI thread, except the draft saves, which keep their own lock.
/// <para>
/// D2: the reply bar (<see cref="Replying"/>) is part of the draft, and the chat list shows a draft
/// from when the user left the chat with it (<see cref="Leave"/>), as on the phone; saves while
/// typing keep it for a crash but don't move the row.
/// </para>
/// </summary>
public sealed partial class Composer(IEngineClient engine, ILogger? logger = null) : ObservableObject
{
    /// <summary>A pause in typing this long saves the draft, so that a crash loses at most this much.</summary>
    internal static TimeSpan SavePause { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The most WhatsApp takes, in UTF-16 units: the box's MaxLength. The core counts characters, never more.</summary>
    public const int MaxLength = 65_536;

    /// <summary>A draft the core may not have yet: the text, the message it answers, and whether the user left the chat.</summary>
    private sealed record Unsaved(string Text, MessageRow? Quoted, bool Leaving);

    private readonly Lock _lock = new();
    /// <summary>Drafts typed here that the core may not have yet, by chat. Under <see cref="_lock"/>.</summary>
    private readonly Dictionary<long, Unsaved> _unsaved = [];
    private readonly SemaphoreSlim _sending = new(1, 1);
    private CancellationTokenSource? _saveLater;
    /// <summary>The text or the reply is being set by this class, not by the user.</summary>
    private bool _setting;
    /// <summary>The user changed the text or the reply since the chat opened: leaving lists the draft.</summary>
    private bool _edited;

    /// <summary>The chat the box writes in; 0 with none open.</summary>
    public long Chat { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend), nameof(CanRecord))]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>The message the text answers: the bar above the box shows it, with its close button (D2).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReplying))]
    public partial MessageRow? Replying { get; private set; }

    public bool IsReplying => Replying is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite), nameof(CantWrite), nameof(CanSend), nameof(CanRecord), nameof(ShowsBox))]
    public partial ChatWriting Writing { get; private set; }

    /// <summary>The last send failed before the core stored it: the text is back in the box, and this says why.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial EngineError? Problem { get; private set; }

    public bool HasProblem => Problem is not null || FilesNotSent > 0;

    /// <summary>The box shows: a chat is open and the user can write there.</summary>
    public bool CanWrite => Chat != 0 && Writing == ChatWriting.Yes;

    /// <summary>The line that stands instead of the box, with its reason (<see cref="Writing"/>).</summary>
    public bool CantWrite => Chat != 0 && Writing != ChatWriting.Yes;

    /// <summary>The send button shows only with something to send, as on the phone.</summary>
    public bool CanSend => CanWrite && !string.IsNullOrWhiteSpace(Text);

    /// <summary>A text was stored for sending: the chat scrolls to it.</summary>
    public event EventHandler<long>? Sent;

    /// <summary>
    /// The box writes in <paramref name="chat"/> now; the last chat's draft is saved. Its text is the
    /// draft typed here before, if any; the core's comes with <see cref="DraftRead"/>.
    /// </summary>
    public void Show(long chat, ChatWriting writing)
    {
        if (chat == Chat)
        {
            Writing = writing;
            return;
        }
        Leave();
        Chat = chat;
        Writing = writing;
        Problem = null;
        Unsaved? draft;
        lock (_lock) draft = _unsaved.GetValueOrDefault(chat);
        Set(draft?.Text ?? string.Empty, draft?.Quoted);
        ShowVoice(chat);
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(CantWrite));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanRecord));
        OnPropertyChanged(nameof(ShowsBox));
    }

    /// <summary>
    /// The core's draft of <paramref name="chat"/> and the message its reply bar answers, read as it
    /// opened: shown unless the user changed the box already.
    /// </summary>
    public void DraftRead(long chat, string? draft, MessageRow? quoted = null)
    {
        if (chat != Chat || _edited || Editing is not null || (string.IsNullOrEmpty(draft) && quoted is null)) return;
        lock (_lock)
        {
            if (_unsaved.ContainsKey(chat)) return;
        }
        Set(draft ?? string.Empty, quoted);
    }

    /// <summary>The chat's row changed, while it is open: admins only, left, or back.</summary>
    public void WritingChanged(long chat, ChatWriting writing)
    {
        if (chat == Chat) Writing = writing;
    }

    /// <summary>"Reply" on <paramref name="message"/> of the open chat: the bar shows it, and the next text answers it.</summary>
    public void Reply(MessageRow message)
    {
        if (!CanWrite) return;
        CancelEdit();
        Replying = message;
        Problem = null;
        Edited();
    }

    /// <summary>The bar's close button, or Esc: the next text answers nothing.</summary>
    public void CancelReply()
    {
        if (Replying is null) return;
        Replying = null;
        Edited();
    }

    /// <summary>No chat open any more: the draft is saved now, and the chat list shows it (D2).</summary>
    public void Leave()
    {
        if (Chat == 0) return;
        // An edit ends unsaved; the draft under it is what is kept.
        CancelEdit();
        // The preview's files go; its first caption is back in the box, and kept as the draft (D4b).
        CloseAttachments();
        // A voice note being recorded pauses and waits as this chat's (D4b).
        ParkVoice();
        StopTyping();
        DropLink();
        _linkClosed = null;
        _ = SaveLeavingAsync();
        Chat = 0;
        Voice = null;
        Set(string.Empty, null);
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(CantWrite));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanRecord));
        OnPropertyChanged(nameof(ShowsBox));
    }

    /// <summary>
    /// Saves the draft now without leaving the chat. <paramref name="leaving"/>: the chat goes off the
    /// screen (another page), so the list shows the draft; false when the window only lost focus, as
    /// before it hides to the tray. At the next start the core lists what was typed then.
    /// </summary>
    public Task SaveNowAsync(bool leaving = false)
    {
        if (Chat == 0) return Task.CompletedTask;
        // The window lost focus or the chat goes off the screen: the user stopped typing here (D2).
        StopTyping();
        if (leaving)
        {
            // Another page: a recording pauses, as it does when the chat changes (D4b).
            ParkVoice();
            return SaveLeavingAsync();
        }
        CancelSaveLater();
        Unsaved? unsaved;
        lock (_lock) unsaved = _unsaved.GetValueOrDefault(Chat);
        return unsaved is null ? Task.CompletedTask : SaveAsync(Chat, unsaved);
    }

    /// <summary>
    /// Sends the box's text in its chat, answering the bar's message: the box and the bar empty at once,
    /// and come back if the core couldn't store it. Surrounding spaces and empty lines go, as on the phone.
    /// </summary>
    public async Task SendAsync()
    {
        if (Editing is not null)
        {
            await SaveEditAsync();
            return;
        }
        if (!CanSend) return;
        var chat = Chat;
        var text = Text.Trim();
        var quoted = Replying;
        var link = TakeLink(text);
        StopTyping();
        CancelSaveLater();
        lock (_lock) _unsaved.Remove(chat);
        Problem = null;
        Set(string.Empty, null);
        _edited = false;
        await _sending.WaitAsync();
        try
        {
            // In turn with the sends, so that a second text doesn't overtake one waiting for its preview.
            var preview = await LinkSentAsync(link);
            var id = await engine.SendTextAsync(chat, text, quoted?.Id ?? 0, preview);
            Sent?.Invoke(this, id);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            var error = ex is EngineException engineError ? engineError.Error : EngineError.NotStarted;
            logger?.LogWarning("A text wasn't stored for sending: {Error}", error);
            // Back where it was written, unless the user typed something new there meanwhile.
            if (chat == Chat && Text.Length == 0 && Replying is null)
            {
                Set(text, quoted);
                Problem = error;
                // Kept as the draft if the user leaves the chat now.
                TryKeep(chat, new Unsaved(text, quoted, Leaving: false));
            }
            else if (new Unsaved(text, quoted, Leaving: true) is var kept && TryKeep(chat, kept))
            {
                _ = SaveAsync(chat, kept);
            }
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Keeps a text that wasn't sent as its chat's draft, unless there is a newer one.</summary>
    private bool TryKeep(long chat, Unsaved draft)
    {
        lock (_lock) return _unsaved.TryAdd(chat, draft);
    }

    partial void OnTextChanged(string value)
    {
        if (_setting || Chat == 0) return;
        Problem = null;
        // The words of an edit are no draft, and nobody hears of typing (UX-CHAT-43).
        if (Editing is not null) return;
        Edited();
        Typed();
        LinkEdited();
    }

    /// <summary>The user changed the box: the draft is saved after a pause, and listed when they leave.</summary>
    private void Edited()
    {
        if (_setting || Chat == 0) return;
        _edited = true;
        var chat = Chat;
        var draft = new Unsaved(Text, Replying, Leaving: false);
        lock (_lock) _unsaved[chat] = draft;
        CancelSaveLater();
        var later = new CancellationTokenSource();
        _saveLater = later;
        _ = SaveLaterAsync(chat, draft, later.Token);
    }

    /// <summary>
    /// The chat goes off the screen: what the user changed here goes to the core as a draft the list
    /// shows. Nothing changed: nothing is written, so the row keeps its place and its time.
    /// </summary>
    private Task SaveLeavingAsync()
    {
        var chat = Chat;
        CancelSaveLater();
        bool keptFromSend;
        lock (_lock) keptFromSend = _unsaved.ContainsKey(chat);
        if (!_edited && !keptFromSend) return Task.CompletedTask;
        _edited = false;
        var draft = new Unsaved(Text, Replying, Leaving: true);
        lock (_lock) _unsaved[chat] = draft;
        return SaveAsync(chat, draft);
    }

    private void Set(string text, MessageRow? quoted)
    {
        _setting = true;
        try
        {
            Text = text;
            Replying = quoted;
        }
        finally
        {
            _setting = false;
        }
    }

    private void CancelSaveLater()
    {
        _saveLater?.Cancel();
        _saveLater?.Dispose();
        _saveLater = null;
    }

    private async Task SaveLaterAsync(long chat, Unsaved draft, CancellationToken ct)
    {
        try
        {
            await Task.Delay(SavePause, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await SaveAsync(chat, draft).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves a draft in turn with the sends, and only while it is still the newest: a save that began
    /// before a send of the same text would otherwise bring the sent text back as a draft.
    /// </summary>
    private async Task SaveAsync(long chat, Unsaved draft)
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (!_unsaved.TryGetValue(chat, out var newest) || !ReferenceEquals(newest, draft)) return;
            }
            await engine.SaveDraftAsync(chat, draft.Text, draft.Quoted?.Id ?? 0, draft.Leaving).ConfigureAwait(false);
            lock (_lock)
            {
                if (_unsaved.TryGetValue(chat, out var newest) && ReferenceEquals(newest, draft)) _unsaved.Remove(chat);
            }
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            // It stays unsaved here and goes with the next save.
            logger?.LogInformation("A draft wasn't saved: {Kind}", ex is EngineException engineError ? engineError.Error.ToString() : ex.GetType().Name);
        }
        finally
        {
            _sending.Release();
        }
    }
}
