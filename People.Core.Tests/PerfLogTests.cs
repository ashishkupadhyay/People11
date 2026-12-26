using System.Diagnostics.Tracing;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using People.Core.Diagnostics;

namespace People.Core.Tests;

/// <summary>Plan-09 A1: the perf lines and the People-Perf ETW provider.</summary>
[TestClass]
public sealed partial class PerfLogTests
{
    private sealed class FakeClock
    {
        public long Ms { get; set; }
        public long Read() => Ms;
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add(formatter(state, exception));
        }
    }

    [TestMethod]
    public void Milestone_IsLoggedOncePerName()
    {
        var clock = new FakeClock { Ms = 120 };
        var recorder = new PerfRecorder(clock.Read);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.Milestone("connected");
        clock.Ms = 5_000;
        recorder.Milestone("connected");

        Assert.HasCount(1, logger.Lines);
        Assert.AreEqual("milestone connected at 120 ms after process start", logger.Lines[0]);
    }

    [TestMethod]
    public void LinesBeforeAttach_AreWrittenInOrderWhenTheLoggerArrives()
    {
        var clock = new FakeClock { Ms = 15 };
        var recorder = new PerfRecorder(clock.Read);
        recorder.Milestone("main");
        clock.Ms = 240;
        recorder.Milestone("services-built", 3);

        var logger = new ListLogger();
        recorder.Attach(logger);
        clock.Ms = 300;
        recorder.Milestone("launched");

        CollectionAssert.AreEqual(new[]
        {
            "milestone main at 15 ms after process start",
            "milestone services-built at 240 ms after process start (count 3)",
            "milestone launched at 300 ms after process start",
        }, logger.Lines);
    }

    [TestMethod]
    public void ChatOpen_CountsFromARecentClickAndReportsTheFirstSource()
    {
        var clock = new FakeClock { Ms = 10_000 };
        var recorder = new PerfRecorder(clock.Read);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.NoteChatClick();
        clock.Ms = 10_030;
        recorder.BeginChatOpen();
        recorder.ChatOpenSource("memory", 30);
        recorder.ChatOpenSource("bridge", 40);
        clock.Ms = 10_095;
        recorder.EndChatOpen();
        recorder.EndChatOpen();

        Assert.HasCount(1, logger.Lines);
        StringAssert.StartsWith(logger.Lines[0], "chat-open-built memory 30 messages in 95 ms (private ");
        StringAssert.Contains(logger.Lines[0], " MB, working set ", "private bytes first, the recorder's measure, then the working set");
    }

    [TestMethod]
    public void ChatOpen_IgnoresAClickOlderThanTwoSeconds()
    {
        var clock = new FakeClock { Ms = 1_000 };
        var recorder = new PerfRecorder(clock.Read);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.NoteChatClick();
        clock.Ms = 1_000 + PerfRecorder.ClickWindowMs + 1;
        recorder.BeginChatOpen();
        recorder.ChatOpenSource("database", 25);
        clock.Ms += 40;
        recorder.EndChatOpen();

        StringAssert.StartsWith(logger.Lines.Single(), "chat-open-built database 25 messages in 40 ms");
    }

    [TestMethod]
    public void ChatOpen_ANewOpenSupersedesThePendingOne()
    {
        var clock = new FakeClock { Ms = 2_000 };
        var recorder = new PerfRecorder(clock.Read);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.BeginChatOpen();
        clock.Ms = 2_050;
        recorder.BeginChatOpen();
        recorder.ChatOpenSource("bridge", 12);
        clock.Ms = 2_130;
        recorder.EndChatOpen();

        Assert.HasCount(2, logger.Lines);
        Assert.AreEqual("chat-open superseded after 50 ms", logger.Lines[0]);
        StringAssert.StartsWith(logger.Lines[1], "chat-open-built bridge 12 messages in 80 ms");
    }

    [TestMethod]
    public void EndChatOpen_WithNothingPending_LogsNothing()
    {
        var recorder = new PerfRecorder(() => 0);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.ChatOpenSource("memory", 3);
        recorder.EndChatOpen();

        Assert.IsEmpty(logger.Lines);
    }

    [TestMethod]
    public void Lines_NeverHoldEightDigitNumbers()
    {
        // The log redactor hashes runs of 8+ digits as phone numbers, which would ruin the numbers.
        var clock = new FakeClock { Ms = 123_456_789 };
        var recorder = new PerfRecorder(clock.Read);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.Milestone("connected", 2_000);
        recorder.Stage("first-sync", 98_765_432, 300);
        recorder.OlderPage(25, 12_345_678, 23_456_789);
        recorder.Memory("test", new PerfMemory(
            WorkingSet: 1_234_567_890, PrivateBytes: 987_654_321, PeakWorkingSet: 2_000_000_000,
            GcHeap: 55_555_555, GcCommitted: 66_666_666, PrivateWorkingSet: 876_543_210));
        recorder.StartupSummary(windowsUptimeAtStartMs: 987_654_321);
        recorder.BeginChatOpen();
        clock.Ms += 50_000_000;
        recorder.EndChatOpen();

        Assert.HasCount(6, logger.Lines);
        foreach (var line in logger.Lines)
        {
            Assert.IsFalse(EightDigits().IsMatch(line), line);
        }
        Assert.Contains("milestone connected at 123456.8 s after process start (count 2000)", logger.Lines);
        StringAssert.Contains(logger.Lines[3], "working set 1177.4 MB, private working set 835.9 MB, private 941.9 MB");
    }

    [TestMethod]
    public void Lines_SurviveTheLogRedactorUnchanged()
    {
        var redactor = new LogRedactor(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var recorder = new PerfRecorder(() => 4_321);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.Milestone("chatlist-first-render", 268);
        recorder.Memory("after-chatlist-idle", new PerfMemory(190_000_000, 170_000_000, 210_000_000, 40_000_000, 60_000_000));
        recorder.OlderPage(25, 18, 31);

        foreach (var line in logger.Lines)
        {
            Assert.AreEqual(line, redactor.RedactParameter("PerfLine", line));
        }
    }

    [TestMethod]
    public void PrivateWorkingSet_IsReadOnThisWindows_AndIsPartOfTheWorkingSet()
    {
        var memory = PerfMemory.Capture();

        Assert.IsGreaterThan(0L, memory.PrivateWorkingSet);
        Assert.IsLessThan(memory.WorkingSet, memory.PrivateWorkingSet);
    }

    [TestMethod]
    public void Memory_LeavesThePrivateWorkingSetOutWhenWindowsDoesNotReportIt()
    {
        var recorder = new PerfRecorder(() => 0);
        var logger = new ListLogger();
        recorder.Attach(logger);

        recorder.Memory("test", new PerfMemory(190_000_000, 170_000_000, 210_000_000, 40_000_000, 60_000_000));

        StringAssert.Contains(logger.Lines[0], "working set 181.2 MB, private 162.1 MB");
    }

    [TestMethod]
    public void StartupSummary_ListsMilestonesInStartOrder()
    {
        var clock = new FakeClock();
        var recorder = new PerfRecorder(clock.Read);
        var logger = new ListLogger();
        recorder.Attach(logger);

        clock.Ms = 900; recorder.Milestone("chatlist-first-render");
        clock.Ms = 40; recorder.Milestone("main");
        clock.Ms = 610; recorder.Milestone("window-activated");
        recorder.StartupSummary(windowsUptimeAtStartMs: 90_000);

        Assert.AreEqual(
            "startup summary: main 40 ms, window-activated 610 ms, chatlist-first-render 900 ms; " +
            "Windows had been up 1.5 min when the process started",
            logger.Lines[^1]);
    }

    [TestMethod]
    public void RecentLines_KeepTheNewestSixty()
    {
        var recorder = new PerfRecorder(() => 0);
        for (var i = 0; i < PerfRecorder.RecentCapacity + 5; i++)
        {
            recorder.Stage("s" + i, i);
        }

        var recent = recorder.RecentLines();

        Assert.HasCount(PerfRecorder.RecentCapacity, recent);
        Assert.AreEqual("stage s5 took 5 ms", recent[0]);
    }

    [TestMethod]
    public void EventSource_GuidMatchesTheOneInTheWprProfile()
    {
        Assert.AreEqual(PerfEventSource.ProviderGuid, EventSource.GetGuid(typeof(PerfEventSource)));
        Assert.AreEqual(PerfEventSource.ProviderName, EventSource.GetName(typeof(PerfEventSource)));
    }

    [TestMethod]
    public void EventSource_ManifestBuilds()
    {
        // GenerateManifest throws if an event's attributes or payload don't match its method.
        var manifest = EventSource.GenerateManifest(typeof(PerfEventSource), typeof(PerfEventSource).Assembly.Location, EventManifestOptions.Strict);

        Assert.IsNotNull(manifest);
        StringAssert.Contains(manifest, "ChatOpenStop");
    }

    [GeneratedRegex(@"\d{8,}")]
    private static partial Regex EightDigits();
}
