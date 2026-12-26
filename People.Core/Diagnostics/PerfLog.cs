using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace People.Core.Diagnostics;

/// <summary>
/// Performance measurements for the current run (plan-05 Phase 0, plan-09 phase A1): start
/// milestones, sync stages, chat opens, older-message pages and memory snapshots. Each one goes
/// to the log as a <c>Perf:</c> line, to the <see cref="PerfEventSource"/> ETW provider, and to a
/// small ring buffer that Copy diagnostics shows.
/// </summary>
/// <remarks>
/// <para>Lines hold numbers and fixed labels only (SEC-LOG-01). Times are milliseconds since the
/// process started. Durations of 10,000,000 ms or more are written in seconds, and sizes in MB,
/// because the log redactor treats a run of 8 or more digits as a phone number.</para>
/// <para>Calls are cheap and thread-safe, so they can go on hot paths such as a chat open.
/// Lines made before <see cref="Attach"/> (from <c>Program.Main</c> on) are kept and written
/// once the logger exists.</para>
/// </remarks>
public static class PerfLog
{
    private static readonly PerfRecorder Recorder = new(ProcessClock.MillisecondsSinceStart);

    /// <summary>Starts writing to the log, including the lines made before this call.</summary>
    public static void Attach(ILogger logger) => Recorder.Attach(logger);

    /// <summary>Milliseconds since the process started.</summary>
    public static long Now => Recorder.Now;

    /// <summary>Logs a start milestone. Only the first call for a name in this run is logged.</summary>
    public static void Milestone(string milestone, int count = -1) => Recorder.Milestone(milestone, count);

    /// <summary>Logs how long a stage took.</summary>
    public static void Stage(string stage, long ms, int count = -1) => Recorder.Stage(stage, ms, count);

    /// <summary>The user clicked a chat. A chat open that starts within 2 s counts from here.</summary>
    public static void NoteChatClick() => Recorder.NoteChatClick();

    /// <summary>A chat open starts. An open still pending is logged as superseded.</summary>
    public static void BeginChatOpen() => Recorder.BeginChatOpen();

    /// <summary>Where the open chat's first messages came from ("memory", "database", "bridge").</summary>
    public static void ChatOpenSource(string source, int messages) => Recorder.ChatOpenSource(source, messages);

    /// <summary>The open chat's first messages are on screen. Does nothing with no open pending.</summary>
    public static void EndChatOpen() => Recorder.EndChatOpen();

    /// <summary>Logs a page of older messages: the provider call and the whole load, in ms.</summary>
    public static void OlderPage(int messages, long bridgeMs, long totalMs) => Recorder.OlderPage(messages, bridgeMs, totalMs);

    /// <summary>Logs the process's memory now, with a fixed label such as "after-chatlist-idle".</summary>
    public static void MemorySnapshot(string label) => Recorder.Memory(label, PerfMemory.Capture());

    /// <summary>Logs one line with the start milestones so far and how long Windows had been up.</summary>
    public static void StartupSummary() => Recorder.StartupSummary(ProcessClock.WindowsUptimeAtStartMs);

    /// <summary>The newest perf lines of this run, oldest first.</summary>
    public static IReadOnlyList<string> RecentLines() => Recorder.RecentLines();

    /// <summary>One measurement line of <see cref="PerfProbe"/>: a fixed label and numbers only.</summary>
    internal static void Detail(string label, string numbers) => Recorder.Detail(label, numbers);
}

/// <summary>Process start time, read once.</summary>
internal static class ProcessClock
{
    private static readonly long StartOffsetMs;
    private static readonly long BaseTimestamp = Stopwatch.GetTimestamp();

    static ProcessClock()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            StartOffsetMs = Math.Max(0, (long)(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            StartOffsetMs = 0;
        }
    }

    /// <summary>Monotonic after the first read: the start offset plus a Stopwatch.</summary>
    public static long MillisecondsSinceStart() =>
        StartOffsetMs + (long)Stopwatch.GetElapsedTime(BaseTimestamp).TotalMilliseconds;

    /// <summary>How long Windows had been running when this process started.</summary>
    public static long WindowsUptimeAtStartMs => Math.Max(0, Environment.TickCount64 - MillisecondsSinceStart());
}

/// <summary>A memory reading in bytes. "Other" is private bytes not committed by the GC: the
/// bridge's native heap, XAML, decoded images and the runtime itself. The private working set is
/// the RAM only this process uses, without shared DLL pages; 0 when Windows doesn't report it.</summary>
public readonly record struct PerfMemory(
    long WorkingSet, long PrivateBytes, long PeakWorkingSet, long GcHeap, long GcCommitted, long PrivateWorkingSet = 0)
{
    public long Other => Math.Max(0, PrivateBytes - GcCommitted);

    public static PerfMemory Capture()
    {
        long ws = 0, priv = 0, peak = 0;
        try
        {
            using var process = Process.GetCurrentProcess();
            ws = process.WorkingSet64;
            priv = process.PrivateMemorySize64;
            peak = process.PeakWorkingSet64;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            ws = Environment.WorkingSet;
        }

        var gc = GC.GetGCMemoryInfo();
        return new PerfMemory(ws, priv, peak, GC.GetTotalMemory(false), gc.TotalCommittedBytes, ProcessMemory.PrivateWorkingSet());
    }
}

/// <summary>
/// The logic behind <see cref="PerfLog"/>, as an instance so tests can give it their own clock.
/// </summary>
internal sealed class PerfRecorder
{
    internal const int RecentCapacity = 60;
    internal const int PendingCapacity = 200;
    internal const long ClickWindowMs = 2000;

    // Start milestones in the order they happen, for the summary line.
    private static readonly string[] SummaryMilestones =
    [
        "main", "services-built", "launched", "shell-built", "window-activated",
        "first-frame", "started-minimized", "chatlist-first-render", "chatlist-idle",
    ];

    private readonly Func<long> _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _milestones = new(StringComparer.Ordinal);
    private readonly Queue<string> _recent = new();
    private readonly List<string> _pending = [];
    private ILogger? _logger;
    private long _lastClickMs = -1;
    private ChatOpen? _open;

    public PerfRecorder(Func<long> clock)
    {
        _clock = clock;
    }

    public long Now => _clock();

    public void Attach(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        string[] buffered;
        lock (_gate)
        {
            _logger = logger;
            buffered = [.. _pending];
            _pending.Clear();
        }
        foreach (var line in buffered) Write(logger, line);
    }

    public void Milestone(string milestone, int count = -1)
    {
        var ms = _clock();
        lock (_gate)
        {
            if (!_milestones.TryAdd(milestone, ms)) return;
        }
        PerfEventSource.Log.Milestone(milestone, ms, count);
        Emit($"milestone {milestone} at {FormatMs(ms)} after process start{FormatCount(count)}");
    }

    public void Stage(string stage, long ms, int count = -1)
    {
        PerfEventSource.Log.Stage(stage, ms, count);
        Emit($"stage {stage} took {FormatMs(ms)}{FormatCount(count)}");
    }

    public void NoteChatClick()
    {
        var now = _clock();
        lock (_gate) _lastClickMs = now;
    }

    public void BeginChatOpen()
    {
        var now = _clock();
        long supersededMs = -1;
        lock (_gate)
        {
            if (_open is { } old) supersededMs = now - old.StartMs;
            var start = _lastClickMs >= 0 && now - _lastClickMs <= ClickWindowMs ? _lastClickMs : now;
            _lastClickMs = -1;
            _open = new ChatOpen(start);
        }
        if (supersededMs >= 0)
        {
            Emit($"chat-open superseded after {FormatMs(supersededMs)}");
        }
        PerfEventSource.Log.ChatOpenStart();
    }

    public void ChatOpenSource(string source, int messages)
    {
        lock (_gate)
        {
            if (_open is { Source: null } open)
            {
                open.Source = source;
                open.Messages = messages;
            }
        }
    }

    public void EndChatOpen()
    {
        ChatOpen? open;
        var now = _clock();
        lock (_gate)
        {
            open = _open;
            _open = null;
        }
        if (open is null) return;

        var total = Math.Max(0, now - open.StartMs);
        var source = open.Source ?? "unknown";
        PerfEventSource.Log.ChatOpenStop(source, open.Messages, total);
        // "built", not "open": this stops before layout and drawing. The open's time as the eye sees it is
        // chat-open-shown (PerfProbe.ChatOpenShown); a median of this line was once quoted as it (C4 retest 3).
        // Private bytes lead: the measure the recorder and the reports use (D2, 26 Dec), so a log line and a
        // recording can be compared as they are. The working sets follow for Task Manager.
        Emit($"chat-open-built {source} {open.Messages} messages in {FormatMs(total)} (private {FormatMb(PrivateBytes())}, working set {FormatMb(Environment.WorkingSet)}{FormatPrivateWorkingSet(ProcessMemory.PrivateWorkingSet())})");
    }

    public void OlderPage(int messages, long bridgeMs, long totalMs)
    {
        PerfEventSource.Log.OlderPage(messages, bridgeMs, totalMs);
        Emit($"older-page {messages} messages, provider {FormatMs(bridgeMs)}, total {FormatMs(totalMs)}");
    }

    public void Memory(string label, PerfMemory m)
    {
        PerfEventSource.Log.Memory(ToMb(m.WorkingSet), ToMb(m.PrivateBytes), ToMb(m.GcHeap), ToMb(m.GcCommitted));
        Emit($"memory {label}: working set {FormatMb(m.WorkingSet)}{FormatPrivateWorkingSet(m.PrivateWorkingSet)}, private {FormatMb(m.PrivateBytes)}, " +
             $"peak working set {FormatMb(m.PeakWorkingSet)}, GC heap {FormatMb(m.GcHeap)}, " +
             $"GC committed {FormatMb(m.GcCommitted)}, other private {FormatMb(m.Other)}");
    }

    public void Detail(string label, string numbers) => Emit($"detail {label}: {numbers}");

    public void StartupSummary(long windowsUptimeAtStartMs)
    {
        var parts = new List<string>();
        lock (_gate)
        {
            foreach (var name in SummaryMilestones)
            {
                if (_milestones.TryGetValue(name, out var ms)) parts.Add($"{name} {FormatMs(ms)}");
            }
        }
        var uptimeMin = windowsUptimeAtStartMs / 60000.0;
        Emit(string.Create(CultureInfo.InvariantCulture,
            $"startup summary: {(parts.Count == 0 ? "no milestones" : string.Join(", ", parts))}; " +
            $"Windows had been up {uptimeMin:0.0} min when the process started"));
    }

    public IReadOnlyList<string> RecentLines()
    {
        lock (_gate) return [.. _recent];
    }

    private void Emit(string line)
    {
        ILogger? logger;
        lock (_gate)
        {
            _recent.Enqueue(line);
            while (_recent.Count > RecentCapacity) _recent.Dequeue();
            logger = _logger;
            if (logger is null)
            {
                if (_pending.Count < PendingCapacity) _pending.Add(line);
                return;
            }
        }
        Write(logger, line);
    }

    private static void Write(ILogger logger, string line)
    {
        // One fixed template: the line is built from numbers and labels in this class only.
        // The parameter name must not end in Name, Text or Path, which the redactor erases.
        logger.LogInformation("{PerfLine}", line);
    }

    /// <summary>Milliseconds, or seconds from 10,000,000 ms on, so no number reaches 8 digits.</summary>
    internal static string FormatMs(long ms) =>
        ms < 10_000_000
            ? ms.ToString(CultureInfo.InvariantCulture) + " ms"
            : (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";

    private static long PrivateBytes()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.PrivateMemorySize64;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    internal static string FormatMb(long bytes) =>
        ToMb(bytes).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    private static string FormatPrivateWorkingSet(long bytes) =>
        bytes > 0 ? ", private working set " + FormatMb(bytes) : string.Empty;

    private static double ToMb(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 1);

    private static string FormatCount(int count) =>
        count >= 0 ? " (count " + count.ToString(CultureInfo.InvariantCulture) + ")" : string.Empty;

    private sealed class ChatOpen(long startMs)
    {
        public long StartMs { get; } = startMs;
        public string? Source { get; set; }
        public int Messages { get; set; }
    }
}
