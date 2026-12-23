using System.Text.RegularExpressions;
using People.Core.Diagnostics;

namespace People.Core.Tests;

/// <summary>The temporary measurements of the 2026-12-23 performance proposal: numbers only (SEC-LOG-01).</summary>
[TestClass]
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
        PerfProbe.ChatOpenBuilt(12, 34, 90, 7, 1);
        PerfProbe.PhotoEnded(true, 220, 180, 4, 4000, 3000, 260, 2_500_000);
        PerfProbe.FrameEnded(true, 400, 900, 20, 1, 1920, 1080, 75, 520, 99_999_999, before, before);
        PerfProbe.ChatOpenSettled();

        var lines = PerfLog.RecentLines().Where(line => line.StartsWith("detail ", StringComparison.Ordinal)).TakeLast(4).ToList();

        Assert.HasCount(4, lines);
        foreach (var line in lines)
        {
            Assert.MatchesRegex(NumbersOnly(), line);
            Assert.DoesNotMatchRegex(LongNumber(), line);
        }
        Assert.StartsWith("detail chat-open-parts: read 12 ms, built 34 ms, 90 items, 7 with a picture, 1 videos", lines[0]);
        Assert.StartsWith("detail photo: shown in 220 ms, waiting for layout 180 ms, loading at once 4, picture 4000x3000 px, decoded at 260 px, file 2441 KB", lines[1]);
        Assert.StartsWith("detail video-frame: shown, clip opened 400 ms, frame made 900 ms, shown 20 ms, made at once 1, video 1920x1080 px, 75 s, file 97656 KB", lines[2]);
        Assert.StartsWith("detail chat-open-settled: ", lines[3]);
    }
}
