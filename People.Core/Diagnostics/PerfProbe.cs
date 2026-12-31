using System.Diagnostics;
using System.Globalization;

namespace People.Core.Diagnostics;

/// <summary>
/// Temporary measurements for the performance proposal of 2026-12-23
/// (docs/whatsapp-docs/08-reports/plan-09/plan-09-performance-proposal-2026-12-23.md): video frames,
/// photos and chat opens, each split into its parts, with memory around them. They change nothing
/// the user sees. Remove this class and its calls together once the fixes are measured.
/// </summary>
/// <remarks>
/// Lines hold fixed labels and numbers only (SEC-LOG-01): no name, ID, path or content. Sizes are
/// in KB or MB, so no number reaches the 8 digits the log redactor erases. Each reading is one
/// Windows call (<see cref="ProcessMemory"/>) and the GC's own counter, so it costs microseconds.
/// </remarks>
public static partial class PerfProbe
{
    private static long s_chatOpenStarted;
    private static int s_uiWatch;
    /// <summary>How long the UI thread is watched after a chat opens.</summary>
    private const int UiWatchMs = 2_000;
    private static long s_lastChatOpen;
    /// <summary>The GC's counts and pause time when the open started, for the open's line.</summary>
    private static (int Gen0, int Gen1, int Gen2, TimeSpan Paused, int Asked) s_gcAtOpen;
    private static int s_gcAsked;

    /// <summary>
    /// People asked for a collection (LeftChatCollector, PERF-MEM-03). The open's line tells these from the
    /// rest: in the test app most full collections during opens were asked for by something else (C5 follow-up).
    /// </summary>
    public static void CollectionAsked() => Interlocked.Increment(ref s_gcAsked);
    private static int s_lateHighlights, s_latePictures, s_latePhotos;

    /// <summary>Work that can ask for another layout while a chat opens (C5 follow-up), counted until taken.</summary>
    public enum LateWork
    {
        /// <summary>A mention's rounded highlight was drawn (EngineRichText).</summary>
        Highlight,
        /// <summary>A bubble's picture finished decoding (EnginePicture).</summary>
        Picture,
        /// <summary>A sender's or contact's photo finished decoding (EngineAvatar).</summary>
        Photo,
    }

    /// <summary>One piece of <see cref="LateWork"/> was done. Any thread; costs an increment.</summary>
    public static void Noted(LateWork work)
    {
        switch (work)
        {
            case LateWork.Highlight: Interlocked.Increment(ref s_lateHighlights); break;
            case LateWork.Picture: Interlocked.Increment(ref s_latePictures); break;
            default: Interlocked.Increment(ref s_latePhotos); break;
        }
    }

    /// <summary>The late work noted since the last call, and starts counting again.</summary>
    public static (int Highlights, int Pictures, int Photos) TakeLateWork() =>
        (Interlocked.Exchange(ref s_lateHighlights, 0), Interlocked.Exchange(ref s_latePictures, 0), Interlocked.Exchange(ref s_latePhotos, 0));

    /// <summary>
    /// What changed before one more layout pass of an opening chat, after its first: the list's scroll
    /// offset and height, the header's height, in epx, and the late work done meanwhile.
    /// </summary>
    public static string PassNote(int pass, long ms, double offset, double extent, double header, (int Highlights, int Pictures, int Photos) work) => Invariant(
        $"pass {pass} at {ms} ms: offset moved {Math.Round(offset)} epx, list height {Math.Round(extent)} epx, header {Math.Round(header)} epx, {work.Highlights} highlights drawn, {work.Pictures} pictures and {work.Photos} photos decoded");

    /// <summary>The passes after the first, before the open's first frame: what asked for each.</summary>
    public static void ChatOpenPasses(IReadOnlyList<string> notes)
    {
        if (notes.Count > 0) PerfLog.Detail("chat-open-passes", string.Join(", then ", notes));
    }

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
    public static void ChatOpenStarted()
    {
        s_gcAtOpen = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(), Volatile.Read(ref s_gcAsked));
        Interlocked.Exchange(ref s_chatOpenStarted, Stopwatch.GetTimestamp());
    }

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

    /// <summary>
    /// A chat opened from a press on its row, which started its read (C5 follow-up): from the press to the
    /// open, which comes on the release, and whether the read was done by then. Not written for an open by
    /// keyboard or touch, which has no such press.
    /// </summary>
    public static void ChatPressOpened(long sincePressMs, bool readDone, long readMs) =>
        PerfLog.Detail("chat-press", Invariant(
            $"opened {sincePressMs} ms after the press, {(readDone ? $"its read done in {readMs} ms" : $"its read still running after {readMs} ms")}"));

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
            $"{(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds} ms after the click, {made} bubbles made before it, {shownMs} ms after the bubbles were on the list, first bubble made after {firstMadeMs} ms, first layout after {firstLayoutMs} ms, {layouts} layout passes, {frames} frames before it, {Collections()}"));
    }

    /// <summary>The GC since the open started: collections, how many reached gen1 and gen2, and the time it paused the app.</summary>
    private static string Collections()
    {
        var at = s_gcAtOpen;
        return Invariant($"GC {GC.CollectionCount(0) - at.Gen0} times (gen1 {GC.CollectionCount(1) - at.Gen1}, gen2 {GC.CollectionCount(2) - at.Gen2}, asked by People {Volatile.Read(ref s_gcAsked) - at.Asked}), paused {(long)(GC.GetTotalPauseDuration() - at.Paused).TotalMilliseconds} ms");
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
        // When the longest wait began, after the open: the log's other lines then say what ran (d16: 206 ms, unknown).
        long longestAt = 0;
        void Next()
        {
            if (watch != Volatile.Read(ref s_uiWatch)) return;
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= UiWatchMs)
            {
                var longs = waits.Where(wait => wait > 50).ToList();
                PerfLog.Detail("ui-thread", Invariant(
                    $"{UiWatchMs} ms after a chat opened: {waits.Count} checks, longest wait {(waits.Count == 0 ? 0 : waits.Max())} ms from {longestAt} ms, waits over 16 ms {waits.Count(wait => wait > 16)}, over 50 ms {longs.Count} totalling {longs.Sum()} ms"));
                return;
            }
            var posted = Stopwatch.GetTimestamp();
            post(() =>
            {
                var wait = (long)Stopwatch.GetElapsedTime(posted).TotalMilliseconds;
                if (waits.Count == 0 || wait > waits.Max()) longestAt = (long)(Stopwatch.GetElapsedTime(started) - Stopwatch.GetElapsedTime(posted)).TotalMilliseconds;
                waits.Add(wait);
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
