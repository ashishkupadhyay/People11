using System.Diagnostics;

namespace People.Core.Diagnostics;

/// <summary>
/// The full emoji panel's numbers (UX-CHAT-109, PERF-MEM-04; d8 retest of 2026-12-27: "still takes ~3
/// seconds to open big panel on first launch", "scrolling is still laggy"). That build logged nothing
/// for the panel, so the log could not say which stage was slow, or whether it was every start. Fixed
/// labels and numbers only (SEC-LOG-01); memory as private bytes, the one measure used.
/// </summary>
public static partial class PerfProbe
{
    /// <summary>Opens of the full panel since People started.</summary>
    private static int s_emojiOpens;

    /// <summary>The longest the UI thread is watched while the panel is open.</summary>
    private const int EmojiWatchMaxMs = 60_000;

    /// <summary>
    /// One open, by stage, from "+" to the panel's first frame. <paramref name="cells"/> says what the
    /// cells show: <c>pictures</c> (the saved emoji pictures) or <c>text</c> (Windows draws each emoji,
    /// slow the first time in a process). <paramref name="pictures"/> is how the pictures stand:
    /// loaded, made, missing, none or failed (EmojiImages.LastResult). Returns the open's number.
    /// </summary>
    public static int EmojiPanelShown(long madeMs, long toOpeningMs, long dataWaitedMs, long toOpenedMs, long toFrameMs, string cells, string pictures)
    {
        var open = Interlocked.Increment(ref s_emojiOpens);
        PerfLog.Detail("emoji-panel", Invariant(
            $"open {open} since start: {toFrameMs} ms from + to its first frame (panel made {madeMs} ms, to opening {toOpeningMs} ms, data waited {dataWaitedMs} ms, to opened {toOpenedMs} ms); cells {cells}, pictures {pictures}; private bytes {Mb(PrivateBytes())} MB"));
        return open;
    }

    /// <summary>The saved emoji pictures were loaded or made (EmojiImages), and how long it took.</summary>
    public static void EmojiPictures(string result, long ms, long fileKb) =>
        PerfLog.Detail("emoji-pictures", Invariant($"{result} in {ms} ms, file {fileKb} KB; private bytes {Mb(PrivateBytes())} MB"));

    /// <summary>
    /// As <see cref="WatchUiThread"/>, while the full emoji panel is open (until <paramref name="isOpen"/>
    /// is false, <see cref="EmojiWatchMaxMs"/> at most): a stall while scrolling shows as a long wait.
    /// It doesn't end a chat's watch, nor a chat's open this one.
    /// </summary>
    /// <param name="open">The open's number, from <see cref="EmojiPanelShown"/>.</param>
    /// <param name="isOpen">Read from a pool thread: true while the panel is open.</param>
    /// <param name="post">Runs an action on the UI thread later; called from a pool thread only.</param>
    public static void WatchUiThreadWhileEmojiPanelOpen(int open, Func<bool> isOpen, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(isOpen);
        ArgumentNullException.ThrowIfNull(post);
        var started = Stopwatch.GetTimestamp();
        var waits = new List<long>();
        void End()
        {
            var longs = waits.Where(wait => wait > 50).ToList();
            PerfLog.Detail("ui-thread", Invariant(
                $"while emoji panel open {open} was open, {(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds} ms: {waits.Count} checks, longest wait {(waits.Count == 0 ? 0 : waits.Max())} ms, waits over 16 ms {waits.Count(wait => wait > 16)}, over 50 ms {longs.Count} totalling {longs.Sum()} ms, over 100 ms {waits.Count(wait => wait > 100)}"));
        }
        void Next()
        {
            if (!isOpen() || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= EmojiWatchMaxMs)
            {
                End();
                return;
            }
            var posted = Stopwatch.GetTimestamp();
            post(() =>
            {
                waits.Add((long)Stopwatch.GetElapsedTime(posted).TotalMilliseconds);
                _ = Task.Delay(16).ContinueWith(_ => Next(), TaskScheduler.Default);
            });
        }
        _ = Task.Run(Next);
    }

    private static long PrivateBytes()
    {
        using var me = Process.GetCurrentProcess();
        return me.PrivateMemorySize64;
    }
}
