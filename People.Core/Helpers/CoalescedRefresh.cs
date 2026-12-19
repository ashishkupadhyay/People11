namespace People.Core.Helpers;

/// <summary>
/// Runs a refresh shortly after it was asked for, once for a burst of requests. Every request is
/// followed by a refresh: one while a refresh waits joins it (and can only bring it forward), and
/// one after it ran starts the next. Until 2026-12-19 the chat list's own timer lost the second
/// kind, so a message deleted on the phone stayed in the list as the chat's preview (F-SYNC-07).
/// Thread-safe; the refresh runs on a thread pool thread.
/// </summary>
public sealed class CoalescedRefresh
{
    private readonly Action _refresh;
    private readonly TimeSpan _maxDelay;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly ITimer _timer;
    private DateTimeOffset? _due;

    /// <param name="refresh">What to run.</param>
    /// <param name="maxDelay">The longest a request waits, whatever delay it asks for.</param>
    /// <param name="time">The clock, for tests.</param>
    public CoalescedRefresh(Action refresh, TimeSpan maxDelay, TimeProvider? time = null)
    {
        _refresh = refresh;
        _maxDelay = maxDelay;
        _time = time ?? TimeProvider.System;
        _timer = _time.CreateTimer(_ => Run(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Request(TimeSpan delay)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            var wait = delay < _maxDelay ? delay : _maxDelay;
            if (_due is { } due && due <= now + wait) return;
            _due = now + wait;
            _timer.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }

    private void Run()
    {
        // Cleared first: a request made while the refresh runs gets a refresh of its own.
        lock (_lock) _due = null;
        _refresh();
    }
}
