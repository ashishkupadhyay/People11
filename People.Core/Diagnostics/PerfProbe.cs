using System.Diagnostics;
using System.Globalization;

namespace People.Core.Diagnostics;

/// <summary>
/// Temporary measurements for the performance proposal of 2026-12-23
/// (docs/whatsapp-docs/08-reports/plan-09-performance-proposal-2026-12-23.md): video frames,
/// photos and chat opens, each split into its parts, with memory around them. They change nothing
/// the user sees. Remove this class and its calls together once the fixes are measured.
/// </summary>
/// <remarks>
/// Lines hold fixed labels and numbers only (SEC-LOG-01): no name, ID, path or content. Sizes are
/// in KB or MB, so no number reaches the 8 digits the log redactor erases. Each reading is one
/// Windows call (<see cref="ProcessMemory"/>) and the GC's own counter, so it costs microseconds.
/// </remarks>
public static class PerfProbe
{
    private static long s_chatOpenStarted;
    private static int s_uiWatch;
    /// <summary>How long the UI thread is watched after a chat opens.</summary>
    private const int UiWatchMs = 2_000;
    private static long s_lastChatOpen;

    /// <summary>Memory now: the private working set and the GC heap, in bytes.</summary>
    public readonly record struct Reading(long PrivateWorkingSet, long GcHeap, int Gen2Collections)
    {
        public static Reading Now() => new(ProcessMemory.PrivateWorkingSet(), GC.GetTotalMemory(false), GC.CollectionCount(2));
    }

    // Photos

    /// <summary>A photo was shown, or failed.</summary>
    /// <param name="waitedMs">From asking until the image was in the window's tree (0 if it already was).</param>
    /// <param name="atOnce">Photos loading when this one was asked for, this one included.</param>
    public static void PhotoEnded(bool shown, long totalMs, long waitedMs, int atOnce, int pixelWidth, int pixelHeight, int boxWidth, long fileBytes)
    {
        PerfLog.Detail("photo", Invariant(
            $"{(shown ? "shown" : "failed")} in {totalMs} ms, waiting for layout {waitedMs} ms, loading at once {atOnce}, picture {pixelWidth}x{pixelHeight} px, decoded at {boxWidth} px, file {Kb(fileBytes)} KB{SinceChatOpen()}"));
    }

    // Video frames

    /// <summary>
    /// A video's frame is ready, kept from before or made now (one at a time, <see cref="Engine.EngineVideoFrames"/>),
    /// or Windows couldn't make it. For one made now, memory is read again 5 s and 30 s later, to see
    /// whether what it took is given back.
    /// </summary>
    /// <param name="totalMs">From asking, waiting for another frame included.</param>
    /// <param name="makeMs">Making it; 0 for a kept one.</param>
    public static void FrameEnded(Engine.VideoFrameWay way, long totalMs, long makeMs, int videoWidth, int videoHeight, long frameBytes,
        Reading before, Reading after)
    {
        var how = way switch
        {
            Engine.VideoFrameWay.Kept => "kept from before",
            Engine.VideoFrameWay.SourceReader => "made by the source reader",
            Engine.VideoFrameWay.Composition => "made by media composition",
            _ => "not made",
        };
        var memory = way == Engine.VideoFrameWay.Kept ? string.Empty : Invariant($", {Memory(before)} -> {Memory(after)}");
        PerfLog.Detail("video-frame", Invariant(
            $"{how} in {totalMs} ms, making {makeMs} ms, video {videoWidth}x{videoHeight} px, frame {Kb(frameBytes)} KB{memory}{SinceChatOpen()}"));
        if (way != Engine.VideoFrameWay.Kept) _ = LaterAsync(after, "video-frame-later");
    }

    private static async Task LaterAsync(Reading after, string stage)
    {
        foreach (var (wait, label) in new[] { (5_000, "5 s"), (25_000, "30 s") })
        {
            await Task.Delay(wait).ConfigureAwait(false);
            var now = Reading.Now();
            PerfLog.Detail(stage, Invariant(
                $"{label} after: {Memory(now)}, full collections since {now.Gen2Collections - after.Gen2Collections}"));
        }
    }

    // Video playback

    /// <summary>A video started playing in the viewer; <see cref="Playback.Ended"/> when it closes.</summary>
    public static Playback PlaybackStarted() => new(Reading.Now());

    /// <summary>
    /// One video's playback (C3b retest: 150 MB while a 50-minute video played, over 180 MB after
    /// seeking, and none of it in the log). The private working set is read every 2 s while it
    /// plays, for its peak; at closing, and 5 s and 30 s later, to see whether all of it is given back.
    /// </summary>
    public sealed class Playback
    {
        private const int EveryMs = 2_000;
        private readonly Reading _before;
        private readonly long _started = Stopwatch.GetTimestamp();
        private long _peak;
        private int _ended;

        internal Playback(Reading before)
        {
            _before = before;
            _peak = before.PrivateWorkingSet;
            _ = WatchAsync();
        }

        private async Task WatchAsync()
        {
            while (Volatile.Read(ref _ended) == 0)
            {
                await Task.Delay(EveryMs).ConfigureAwait(false);
                var now = ProcessMemory.PrivateWorkingSet();
                if (now > Interlocked.Read(ref _peak)) Interlocked.Exchange(ref _peak, now);
            }
        }

        /// <summary>The viewer closed the player; once only.</summary>
        public void Ended()
        {
            if (Interlocked.Exchange(ref _ended, 1) != 0) return;
            var now = Reading.Now();
            var peak = Math.Max(Interlocked.Read(ref _peak), now.PrivateWorkingSet);
            PerfLog.Detail("video-playback", Invariant(
                $"closed after {(long)Stopwatch.GetElapsedTime(_started).TotalSeconds} s: before {Mb(_before.PrivateWorkingSet)} MB, peak {Mb(peak)} MB, at closing {Memory(now)}"));
            _ = LaterAsync(now, "video-playback-later");
        }
    }

    // Chat opens

    /// <summary>A chat open starts reading.</summary>
    public static void ChatOpenStarted() => Interlocked.Exchange(ref s_chatOpenStarted, Stopwatch.GetTimestamp());

    /// <summary>The chat's messages were read and their bubbles' view models built.</summary>
    /// <param name="kept">The chat was still open from before (PERF-MEM-01), so nothing was read from the core.</param>
    /// <param name="preloaded">Link pictures read before the bubbles were made, and how long that took.</param>
    public static void ChatOpenBuilt(long readMs, long buildMs, int items, int pictures, int videos, bool kept = false, int preloaded = 0, long preloadMs = 0)
    {
        var last = Interlocked.Exchange(ref s_lastChatOpen, Stopwatch.GetTimestamp());
        var idle = last == 0 ? -1 : (long)Stopwatch.GetElapsedTime(last).TotalSeconds;
        PerfLog.Detail("chat-open-parts", Invariant(
            $"read {readMs} ms, built {buildMs} ms, {items} items, {pictures} with a picture, {videos} videos, {(kept ? "kept open" : "read anew")}, {preloaded} link pictures read first in {preloadMs} ms, {(idle < 0 ? "first open" : $"{idle} s since the last open")}, {Memory(Reading.Now())}"));
    }

    /// <summary>The list has been laid out and scrolled into place, and the window is idle.</summary>
    public static void ChatOpenSettled()
    {
        var started = Interlocked.Read(ref s_chatOpenStarted);
        if (started == 0) return;
        PerfLog.Detail("chat-open-settled", Invariant($"{(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds} ms after reading started"));
    }

    /// <summary>
    /// The first frame drawn with the opened chat's bubble in place, from the click (C4 retest): what the
    /// eye sees, where <see cref="ChatOpenBuilt"/> stops before any layout.
    /// </summary>
    /// <param name="made">Bubbles made before that frame: more than a screen's worth is wasted work.</param>
    /// <param name="shownMs">From the bubbles' view models being on the list to that frame: layout and drawing.</param>
    /// <param name="firstLayoutMs">From the same point to the list's first layout pass ending.</param>
    /// <param name="layouts">Layout passes of the list before that frame.</param>
    /// <param name="frames">Frames drawn before it, without the bubble in place.</param>
    /// <param name="firstMadeMs">From the same point to the first bubble being made: until then the UI thread did other work.</param>
    public static void ChatOpenShown(int made, long shownMs = -1, long firstLayoutMs = -1, int layouts = 0, int frames = 0, long firstMadeMs = -1)
    {
        var started = Interlocked.Read(ref s_chatOpenStarted);
        if (started == 0) return;
        PerfLog.Detail("chat-open-shown", Invariant(
            $"{(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds} ms after the click, {made} bubbles made before it, {shownMs} ms after the bubbles were on the list, first bubble made after {firstMadeMs} ms, first layout after {firstLayoutMs} ms, {layouts} layout passes, {frames} frames before it"));
    }

    // The UI thread

    /// <summary>
    /// For <see cref="UiWatchMs"/> after a chat opens, how long a small task waits for the UI thread:
    /// one at a time, each posted 16 ms after the last one ran, from a pool thread. A photo's time
    /// after a chat opens was mostly this wait in a harness with made-up photos (decoding 20 ms, then
    /// waiting for the chat's layout); this line shows it in the app. A newer chat open ends it.
    /// </summary>
    /// <param name="post">Runs an action on the UI thread later; called from a pool thread only.</param>
    public static void WatchUiThread(Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var watch = Interlocked.Increment(ref s_uiWatch);
        var started = Stopwatch.GetTimestamp();
        var waits = new List<long>();
        void Next()
        {
            if (watch != Volatile.Read(ref s_uiWatch)) return;
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= UiWatchMs)
            {
                var longs = waits.Where(wait => wait > 50).ToList();
                PerfLog.Detail("ui-thread", Invariant(
                    $"{UiWatchMs} ms after a chat opened: {waits.Count} checks, longest wait {(waits.Count == 0 ? 0 : waits.Max())} ms, waits over 16 ms {waits.Count(wait => wait > 16)}, over 50 ms {longs.Count} totalling {longs.Sum()} ms"));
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

    private static string SinceChatOpen()
    {
        var started = Interlocked.Read(ref s_chatOpenStarted);
        if (started == 0) return string.Empty;
        var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return ms <= 5_000 ? Invariant($", {ms} ms after a chat opened") : string.Empty;
    }

    private static string Memory(Reading r) =>
        Invariant($"private working set {Mb(r.PrivateWorkingSet)} MB, GC heap {Mb(r.GcHeap)} MB");

    private static string Mb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture);

    private static long Kb(long bytes) => Math.Max(0, bytes) / 1024;

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
