using System.Text.RegularExpressions;
using People.Core.Diagnostics;

namespace People.Core.Tests;

/// <summary>The temporary measurements of the 2026-12-23 performance proposal: numbers only (SEC-LOG-01).</summary>
// The probe writes to the one app-wide perf log, as other tests' code does (video frames); each test reads
// back its own lines, so the class runs after the parallel tests, one test at a time.
[TestClass]
[DoNotParallelize]
public sealed partial class PerfProbeTests
{
    // Fixed words, numbers and a few signs: no path, no @ or + of an ID, and no long number.
    [GeneratedRegex(@"^detail [a-z-]+: [a-zA-Z0-9 ,.:\->()]+$")]
    private static partial Regex NumbersOnly();

    [GeneratedRegex(@"\d{8,}")]
    private static partial Regex LongNumber();

    [TestMethod]
    public void EveryLine_HoldsOnlyFixedWordsAndNumbers()
    {
        var before = new PerfProbe.Reading(150L << 20, 3L << 20, 1);
        PerfProbe.ChatOpenStarted();
        PerfProbe.ChatOpenBuilt(12, 34, 90, 7, 1, kept: true, preloaded: 2, preloadMs: 5);
        PerfProbe.PhotoEnded(true, 220, 180, 4, 4000, 3000, 260, 2_500_000);
        PerfProbe.FrameEnded(People.Core.Engine.VideoFrameWay.SourceReader, 400, 300, 1920, 1080, 61_440, before, before);
        PerfProbe.FrameEnded(People.Core.Engine.VideoFrameWay.Kept, 3, 0, 0, 0, 61_440, default, default);
        PerfProbe.ChatOpenSettled();
        PerfProbe.ChatOpenShown(14, 120, 90, 3, 2, 10);

        string[] written = ["detail chat-open-parts: ", "detail photo: ", "detail video-frame: ", "detail chat-open-settled: ", "detail chat-open-shown: "];
        var lines = PerfLog.RecentLines().Where(line => written.Any(start => line.StartsWith(start, StringComparison.Ordinal))).TakeLast(6).ToList();

        Assert.HasCount(6, lines);
        foreach (var line in lines)
        {
            Assert.MatchesRegex(NumbersOnly(), line);
            Assert.DoesNotMatchRegex(LongNumber(), line);
        }
        Assert.StartsWith("detail chat-open-parts: read 12 ms, built 34 ms, 90 items, 7 with a picture, 1 videos, kept open, 2 link pictures read first in 5 ms", lines[0]);
        Assert.StartsWith("detail photo: shown in 220 ms, waiting for layout 180 ms, loading at once 4, picture 4000x3000 px, decoded at 260 px, file 2441 KB", lines[1]);
        Assert.StartsWith("detail video-frame: made by the source reader in 400 ms, making 300 ms, video 1920x1080 px, frame 60 KB, private working set 150.0 MB", lines[2]);
        Assert.StartsWith("detail video-frame: kept from before in 3 ms, making 0 ms, video 0x0 px, frame 60 KB", lines[3]);
        Assert.StartsWith("detail chat-open-settled: ", lines[4]);
        Assert.MatchesRegex(new Regex(@"^detail chat-open-shown: \d+ ms after the click, 14 bubbles made before it, 120 ms after the bubbles were on the list, first bubble made after 10 ms, first layout after 90 ms, 3 layout passes, 2 frames before it, GC \d+ times \(gen1 \d+, gen2 \d+, asked by People \d+\), paused \d+ ms$"), lines[5]);
    }

    [TestMethod]
    public void ThePressLine_SaysHowFarTheReadGotAndHoldsOnlyNumbers()
    {
        PerfProbe.ChatPressOpened(96, true, 31);
        PerfProbe.ChatPressOpened(40, false, 40);

        var lines = PerfLog.RecentLines().Where(line => line.StartsWith("detail chat-press: ", StringComparison.Ordinal)).TakeLast(2).ToList();

        Assert.HasCount(2, lines);
        foreach (var line in lines) Assert.MatchesRegex(NumbersOnly(), line);
        Assert.AreEqual("detail chat-press: opened 96 ms after the press, its read done in 31 ms", lines[0]);
        Assert.AreEqual("detail chat-press: opened 40 ms after the press, its read still running after 40 ms", lines[1]);
    }

    [TestMethod]
    public void ThePassesLine_SaysWhatChangedBeforeEachPassAndHoldsOnlyNumbers()
    {
        PerfProbe.TakeLateWork();
        PerfProbe.Noted(PerfProbe.LateWork.Highlight);
        PerfProbe.Noted(PerfProbe.LateWork.Highlight);
        PerfProbe.Noted(PerfProbe.LateWork.Photo);
        var second = PerfProbe.PassNote(2, 74, 0.4, -12.6, 0, PerfProbe.TakeLateWork());
        var third = PerfProbe.PassNote(3, 80, 31, 0, 2, PerfProbe.TakeLateWork());

        PerfProbe.ChatOpenPasses([second, third]);
        PerfProbe.ChatOpenPasses([]);

        var line = PerfLog.RecentLines().Last(l => l.StartsWith("detail chat-open-passes: ", StringComparison.Ordinal));
        Assert.MatchesRegex(NumbersOnly(), line);
        Assert.AreEqual("detail chat-open-passes: pass 2 at 74 ms: offset moved 0 epx, list height -13 epx, header 0 epx, 2 highlights drawn, 0 pictures and 1 photos decoded, "
            + "then pass 3 at 80 ms: offset moved 31 epx, list height 0 epx, header 2 epx, 0 highlights drawn, 0 pictures and 0 photos decoded", line);
    }

    [TestMethod]
    public async Task TheUiThreadLine_CountsTheWaitsAndHoldsOnlyNumbers()
    {
        // A stand-in UI thread: each posted action runs 5 ms later on a pool thread.
        PerfProbe.WatchUiThread(action => _ = Task.Delay(5).ContinueWith(_ => action(), TaskScheduler.Default));

        string? line = null;
        for (var i = 0; i < 80 && line is null; i++)
        {
            await Task.Delay(50);
            line = PerfLog.RecentLines().LastOrDefault(l => l.StartsWith("detail ui-thread: ", StringComparison.Ordinal));
        }

        Assert.IsNotNull(line);
        Assert.MatchesRegex(NumbersOnly(), line);
        Assert.StartsWith("detail ui-thread: 2000 ms after a chat opened: ", line);
    }
}
