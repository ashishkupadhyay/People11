using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using People.Core.Diagnostics;

namespace People.Helpers;

/// <summary>
/// Asks .NET to collect the chats left behind while the user switches between chats (PERF-MEM-03).
/// Their bubbles, pictures and words hold native memory that goes only when .NET collects, and the small
/// managed heap makes that rare: switching about once a second took People from 67 to 169 MB (C4 follow-up).
/// <list type="bullet">
/// <item>Asked <see cref="After"/> after a chat's first frame, once its messages have slid in
/// (UX-MOTION-07); dropped when a newer chat is drawn first.</item>
/// <item>At most once every <see cref="Apart"/>, and only when the private working set has grown since the
/// lowest reading after the last ask.</item>
/// <item>Never while the view is busy (scrolling, the viewer open, a voice note playing): then it is tried
/// again a second later, a few times.</item>
/// <item>A background collection, asked for off the UI thread: never a blocking one, and never
/// <c>WaitForPendingFinalizers</c> on the UI thread, which once crashed the test app in Microsoft.UI.Xaml.dll.</item>
/// </list>
/// Measured in the test app with People's bubbles at 125 %, six made-up chats switched every 1.2 s, two runs:
/// peak 80 to 82 MB as before, 69 to 72 MB with this; CPU time and pauses for collection no higher; the
/// longest wait of the UI thread the same (the first open's, 240 to 260 ms). UI thread only.
/// </summary>
internal sealed class LeftChatCollector(DispatcherQueue queue, Func<bool> busy)
{
    /// <summary>After a chat's first frame: the entrance slides for 250 ms.</summary>
    public static readonly TimeSpan After = TimeSpan.FromMilliseconds(300);

    /// <summary>The shortest time between two asks. Every switch kept the peak 3 MB lower still, but asked twice as often.</summary>
    public static readonly TimeSpan Apart = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(1);
    private const int Tries = 3;
    private const long Grown = 1024 * 1024;

    private int _shown;
    private long _lastAsk;
    private long _lowest = long.MaxValue;

    /// <summary>A chat's first screen is drawn.</summary>
    public void ChatShown()
    {
        var shown = ++_shown;
        Later(After, shown, Tries);
    }

    private void Later(TimeSpan delay, int shown, int tries) =>
        _ = Task.Delay(delay).ContinueWith(
            _ => queue.TryEnqueue(DispatcherQueuePriority.Low, () => TryAsk(shown, tries)), TaskScheduler.Default);

    private void TryAsk(int shown, int tries)
    {
        if (shown != _shown) return;
        var now = PerfProbe.Reading.Now().PrivateWorkingSet;
        if (now > 0) _lowest = Math.Min(_lowest, now);
        if (_lastAsk != 0 && Stopwatch.GetElapsedTime(_lastAsk) < Apart) return;
        if (now > 0 && now - _lowest < Grown) return;
        if (busy())
        {
            if (tries > 1) Later(Retry, shown, tries - 1);
            return;
        }
        _lastAsk = Stopwatch.GetTimestamp();
        _lowest = now > 0 ? now : long.MaxValue;
        PerfProbe.CollectionAsked();
        _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Forced, blocking: false));
    }
}
