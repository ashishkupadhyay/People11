namespace People.Core.Engine;

/// <summary>
/// The user's "typing…" (plan-09 D2, UX-CHAT-96): it goes when the user changes the box's text, again
/// every <see cref="TypingRefresh"/> while they go on, and "paused" after a pause of
/// <see cref="TypingPause"/>, on sending, on leaving the chat and when the window loses focus. Text that
/// the box gets by itself, a draft as the chat opens or a text back after a failed send, never sends it.
/// The core sends nothing while offline or, for "typing…", while the user isn't at the window.
/// </summary>
public sealed partial class Composer
{
    /// <summary>No key for this long: "paused".</summary>
    internal static TimeSpan TypingPause { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// "typing…" again after this long of typing on: the other side drops it after about 25 s without
    /// one, and this keeps a long text's indicator on without one per key.
    /// </summary>
    internal static TimeSpan TypingRefresh { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The chat that "typing…" went to last; 0 after "paused". UI thread.</summary>
    private long _typingIn;
    private long _typingSentAt;
    private CancellationTokenSource? _pauseLater;

    /// <summary>The chat the user's "typing…" stands in now; 0 none. For the tests.</summary>
    internal long TypingIn => _typingIn;

    /// <summary>The user changed the text.</summary>
    private void Typed()
    {
        if (!CanWrite || string.IsNullOrWhiteSpace(Text))
        {
            StopTyping();
            return;
        }
        var now = Environment.TickCount64;
        if (_typingIn != Chat || now - _typingSentAt >= (long)TypingRefresh.TotalMilliseconds)
        {
            if (_typingIn != 0 && _typingIn != Chat) engine.SetTyping(_typingIn, false);
            _typingIn = Chat;
            _typingSentAt = now;
            engine.SetTyping(Chat, true);
        }
        CancelPause();
        var later = new CancellationTokenSource();
        _pauseLater = later;
        _ = PauseLaterAsync(later.Token);
    }

    /// <summary>"paused", if "typing…" went.</summary>
    private void StopTyping()
    {
        CancelPause();
        if (_typingIn == 0) return;
        engine.SetTyping(_typingIn, false);
        _typingIn = 0;
    }

    private void CancelPause()
    {
        _pauseLater?.Cancel();
        _pauseLater?.Dispose();
        _pauseLater = null;
    }

    /// <summary>Back on the UI thread after the pause: the box is the UI's.</summary>
    private async Task PauseLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TypingPause, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ct.IsCancellationRequested) StopTyping();
    }
}
