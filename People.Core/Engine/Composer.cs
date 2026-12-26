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
/// </summary>
public sealed partial class Composer(IEngineClient engine, ILogger? logger = null) : ObservableObject
{
    /// <summary>A pause in typing this long saves the draft, so that a crash loses at most this much.</summary>
    internal static TimeSpan SavePause { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The most WhatsApp takes, in UTF-16 units: the box's MaxLength. The core counts characters, never more.</summary>
    public const int MaxLength = 65_536;

    private readonly Lock _lock = new();
    /// <summary>Drafts typed here that the core may not have yet, by chat. Under <see cref="_lock"/>.</summary>
    private readonly Dictionary<long, string> _unsaved = [];
    private readonly SemaphoreSlim _sending = new(1, 1);
    private CancellationTokenSource? _saveLater;
    /// <summary>The text is being set by this class, not typed.</summary>
    private bool _setting;
    private bool _typed;

    /// <summary>The chat the box writes in; 0 with none open.</summary>
    public long Chat { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite), nameof(CantWrite), nameof(CanSend))]
    public partial ChatWriting Writing { get; private set; }

    /// <summary>The last send failed before the core stored it: the text is back in the box, and this says why.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial EngineError? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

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
        _typed = false;
        string? draft;
        lock (_lock) draft = _unsaved.GetValueOrDefault(chat);
        Set(draft ?? string.Empty);
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(CantWrite));
        OnPropertyChanged(nameof(CanSend));
    }

    /// <summary>The core's draft of <paramref name="chat"/>, read as it opened: shown unless the user typed already.</summary>
    public void DraftRead(long chat, string? draft)
    {
        if (chat != Chat || _typed || string.IsNullOrEmpty(draft)) return;
        lock (_lock)
        {
            if (_unsaved.ContainsKey(chat)) return;
        }
        Set(draft);
    }

    /// <summary>The chat's row changed, while it is open: admins only, left, or back.</summary>
    public void WritingChanged(long chat, ChatWriting writing)
    {
        if (chat == Chat) Writing = writing;
    }

    /// <summary>No chat open any more, or the window goes: the draft is saved now.</summary>
    public void Leave()
    {
        if (Chat == 0) return;
        var chat = Chat;
        CancelSaveLater();
        string? unsaved;
        lock (_lock) unsaved = _unsaved.GetValueOrDefault(chat);
        if (unsaved is not null) _ = SaveAsync(chat, unsaved);
        Chat = 0;
        Set(string.Empty);
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(CantWrite));
        OnPropertyChanged(nameof(CanSend));
    }

    /// <summary>Saves the draft now without leaving the chat: the app is closing or the window lost focus.</summary>
    public Task SaveNowAsync()
    {
        if (Chat == 0) return Task.CompletedTask;
        CancelSaveLater();
        string? unsaved;
        lock (_lock) unsaved = _unsaved.GetValueOrDefault(Chat);
        return unsaved is null ? Task.CompletedTask : SaveAsync(Chat, unsaved);
    }

    /// <summary>
    /// Sends the box's text in its chat: the box empties at once, and the text comes back if the core
    /// couldn't store it. Surrounding spaces and empty lines go, as on the phone.
    /// </summary>
    public async Task SendAsync()
    {
        if (!CanSend) return;
        var chat = Chat;
        var text = Text.Trim();
        CancelSaveLater();
        lock (_lock) _unsaved.Remove(chat);
        Problem = null;
        Set(string.Empty);
        _typed = false;
        await _sending.WaitAsync();
        try
        {
            var id = await engine.SendTextAsync(chat, text);
            Sent?.Invoke(this, id);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            var error = ex is EngineException engineError ? engineError.Error : EngineError.NotStarted;
            logger?.LogWarning("A text wasn't stored for sending: {Error}", error);
            // Back where it was written, unless the user typed something new there meanwhile.
            if (chat == Chat && Text.Length == 0)
            {
                Set(text);
                Problem = error;
                // Kept as the draft if the user leaves the chat now.
                TryKeep(chat, text);
            }
            else if (TryKeep(chat, text))
            {
                _ = SaveAsync(chat, text);
            }
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Keeps a text that wasn't sent as its chat's draft, unless there is a newer one.</summary>
    private bool TryKeep(long chat, string text)
    {
        lock (_lock) return _unsaved.TryAdd(chat, text);
    }

    partial void OnTextChanged(string value)
    {
        if (_setting || Chat == 0) return;
        _typed = true;
        Problem = null;
        var chat = Chat;
        lock (_lock) _unsaved[chat] = value;
        CancelSaveLater();
        var later = new CancellationTokenSource();
        _saveLater = later;
        _ = SaveLaterAsync(chat, value, later.Token);
    }

    private void Set(string text)
    {
        _setting = true;
        try
        {
            Text = text;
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

    private async Task SaveLaterAsync(long chat, string text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(SavePause, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await SaveAsync(chat, text).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves a draft in turn with the sends, and only while it is still the newest: a save that began
    /// before a send of the same text would otherwise bring the sent text back as a draft.
    /// </summary>
    private async Task SaveAsync(long chat, string text)
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (!_unsaved.TryGetValue(chat, out var newest) || newest != text) return;
            }
            await engine.SaveDraftAsync(chat, text).ConfigureAwait(false);
            lock (_lock)
            {
                if (_unsaved.TryGetValue(chat, out var newest) && newest == text) _unsaved.Remove(chat);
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
