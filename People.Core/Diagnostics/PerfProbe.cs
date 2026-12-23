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
    private static int s_frames;
    private static long s_chatOpenStarted;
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

    /// <summary>A video frame starts. Returns how many are being made now, this one included.</summary>
    public static int FrameStarted() => Interlocked.Increment(ref s_frames);

    /// <summary>
    /// A video frame was made, or failed. Memory is read again 5 s and 30 s later, to see whether
    /// what the frame took is given back.
    /// </summary>
    public static void FrameEnded(bool shown, long openMs, long frameMs, long showMs, int atOnce, int videoWidth, int videoHeight,
        long videoSeconds, int boxWidth, long fileBytes, Reading before, Reading after)
    {
        Interlocked.Decrement(ref s_frames);
        PerfLog.Detail("video-frame", Invariant(
            $"{(shown ? "shown" : "not shown")}, clip opened {openMs} ms, frame made {frameMs} ms, shown {showMs} ms, made at once {atOnce}, video {videoWidth}x{videoHeight} px, {videoSeconds} s, file {Kb(fileBytes)} KB, decoded at {boxWidth} px, {Memory(before)} -> {Memory(after)}{SinceChatOpen()}"));
        _ = LaterAsync(after);
    }

    private static async Task LaterAsync(Reading after)
    {
        foreach (var (wait, label) in new[] { (5_000, "5 s"), (25_000, "30 s") })
        {
            await Task.Delay(wait).ConfigureAwait(false);
            var now = Reading.Now();
            PerfLog.Detail("video-frame-later", Invariant(
                $"{label} after: {Memory(now)}, full collections since {now.Gen2Collections - after.Gen2Collections}"));
        }
    }

    // Chat opens

    /// <summary>A chat open starts reading.</summary>
    public static void ChatOpenStarted() => Interlocked.Exchange(ref s_chatOpenStarted, Stopwatch.GetTimestamp());

    /// <summary>The chat's messages were read and their bubbles' view models built.</summary>
    public static void ChatOpenBuilt(long readMs, long buildMs, int items, int pictures, int videos)
    {
        var last = Interlocked.Exchange(ref s_lastChatOpen, Stopwatch.GetTimestamp());
        var idle = last == 0 ? -1 : (long)Stopwatch.GetElapsedTime(last).TotalSeconds;
        PerfLog.Detail("chat-open-parts", Invariant(
            $"read {readMs} ms, built {buildMs} ms, {items} items, {pictures} with a picture, {videos} videos, {(idle < 0 ? "first open" : $"{idle} s since the last open")}, {Memory(Reading.Now())}"));
    }

    /// <summary>The list has been laid out and scrolled into place, and the window is idle.</summary>
    public static void ChatOpenSettled()
    {
        var started = Interlocked.Read(ref s_chatOpenStarted);
        if (started == 0) return;
        PerfLog.Detail("chat-open-settled", Invariant($"{(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds} ms after reading started"));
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
