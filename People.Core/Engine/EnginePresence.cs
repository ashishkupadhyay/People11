namespace People.Core.Engine;

/// <summary>
/// The user's "online" (plan-09 D2, SEC-PRIV-09): People shows them online only while its window is
/// active, as WhatsApp's own desktop app does, and away once it is minimised, in the tray or behind
/// another window. Who may see it is the user's "Last seen and online" choice on the phone, which
/// WhatsApp applies. The open chat goes with it, so that its person's "typing…" comes. One instance,
/// fed by the main window and the open chat.
/// </summary>
public sealed class EnginePresence
{
    /// <summary>
    /// How long the window stays "online" after it lost focus: a menu, a dialog or a quick look at
    /// another window doesn't flip it.
    /// </summary>
    internal static TimeSpan AwayAfter { get; set; } = TimeSpan.FromSeconds(3);

    private readonly IEngineClient _engine;
    private readonly Lock _lock = new();
    private bool _active;
    /// <summary>The window has the focus now, without the grace of <see cref="AwayAfter"/>.</summary>
    private bool _focused;
    private long _chat;
    private CancellationTokenSource? _away;

    public EnginePresence(IEngineClient engine)
    {
        _engine = engine;
        // The core may start after the window showed: it hears again once it is up.
        engine.StatusChanged += (_, status) =>
        {
            if (status.Phase == EnginePhase.Connected) Tell();
        };
    }

    /// <summary>The main window is active (<paramref name="active"/>), or lost focus.</summary>
    public void WindowActive(bool active)
    {
        CancellationTokenSource? away;
        lock (_lock)
        {
            _away?.Cancel();
            _away?.Dispose();
            _away = null;
            _focused = active;
            if (active) _active = true;
            else if (_active) _away = new CancellationTokenSource();
            away = _away;
        }
        if (away is null) Tell();
        else _ = AwayLaterAsync(away.Token);
    }

    /// <summary>The chat on the screen; 0 with none.</summary>
    public void ChatOpen(long chat)
    {
        lock (_lock)
        {
            if (_chat == chat) return;
            _chat = chat;
        }
        Tell();
    }

    /// <summary>
    /// Chat <paramref name="chat"/> is on the screen in the window that has the focus: the user sees its
    /// messages, so no notification shows for them (D5a, UX-NOTIF-07). Any thread.
    /// </summary>
    public bool Shows(long chat)
    {
        lock (_lock) return chat > 0 && _focused && _chat == chat;
    }

    private async Task AwayLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(AwayAfter, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        lock (_lock)
        {
            if (ct.IsCancellationRequested) return;
            _active = false;
        }
        Tell();
    }

    private void Tell()
    {
        bool present;
        long chat;
        lock (_lock)
        {
            present = _active;
            chat = _chat;
        }
        _engine.SetPresent(present, chat);
    }
}
