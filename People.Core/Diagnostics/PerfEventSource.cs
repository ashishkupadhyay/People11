using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Tracing;

namespace People.Core.Diagnostics;

/// <summary>
/// The app's ETW provider for performance measurements (plan-05 Phase 0, plan-09 phase A1).
/// WPR and PerfView pick it up by name (<c>*People-Perf</c>) or by its GUID,
/// <c>dc306c42-c541-5bda-067c-63be17c5df7e</c>, which EventSource derives from the name
/// (<c>tools/perf/People.wprp</c> lists it).
/// </summary>
/// <remarks>
/// <para>Payloads are numbers and fixed labels chosen in code (milestone and stage names,
/// "memory", "database"), never content, names or identifiers (SEC-LOG-01, REL-OBS-01).</para>
/// <para>Each method checks <see cref="EventSource.IsEnabled()"/> first, so with no trace
/// running a call costs one field read. Events are written with <c>WriteEventCore</c>, the
/// allocation-free path Microsoft documents for EventSource.</para>
/// </remarks>
[EventSource(Name = ProviderName)]
public sealed class PerfEventSource : EventSource
{
    public const string ProviderName = "People-Perf";

    /// <summary>The GUID EventSource derives from <see cref="ProviderName"/>; a unit test checks it.</summary>
    public static readonly Guid ProviderGuid = new("dc306c42-c541-5bda-067c-63be17c5df7e");

    public static readonly PerfEventSource Log = new();

    private PerfEventSource()
    {
    }

    public static class Tasks
    {
        public const EventTask ChatOpen = (EventTask)1;
    }

    /// <summary>A point in the app's start (or the first time something happened in this run).</summary>
    [Event(1, Level = EventLevel.Informational)]
    public void Milestone(string milestone, long ms, int count)
    {
        if (!IsEnabled()) return;
        WriteStringLongInt(1, milestone, ms, count);
    }

    /// <summary>How long a stage took (first sync, launch catch-up and the like).</summary>
    [Event(2, Level = EventLevel.Informational)]
    public void Stage(string stage, long ms, int count)
    {
        if (!IsEnabled()) return;
        WriteStringLongInt(2, stage, ms, count);
    }

    /// <summary>A chat open started: a click in the chat list, or a navigation to a chat.</summary>
    [Event(3, Level = EventLevel.Informational, Task = Tasks.ChatOpen, Opcode = EventOpcode.Start)]
    public void ChatOpenStart()
    {
        if (!IsEnabled()) return;
        WriteEvent(3);
    }

    /// <summary>A chat open ended: its first messages are on screen.</summary>
    [Event(4, Level = EventLevel.Informational, Task = Tasks.ChatOpen, Opcode = EventOpcode.Stop)]
    public void ChatOpenStop(string source, int messages, long ms)
    {
        if (!IsEnabled()) return;
        WriteStringIntLong(4, source, messages, ms);
    }

    /// <summary>A page of older messages was loaded.</summary>
    [Event(5, Level = EventLevel.Informational)]
    public void OlderPage(int messages, long bridgeMs, long totalMs)
    {
        if (!IsEnabled()) return;
        WriteIntLongLong(5, messages, bridgeMs, totalMs);
    }

    /// <summary>A memory snapshot, in MB.</summary>
    [Event(6, Level = EventLevel.Informational)]
    public void Memory(double workingSetMb, double privateMb, double gcHeapMb, double gcCommittedMb)
    {
        if (!IsEnabled()) return;
        WriteDoubles(6, workingSetMb, privateMb, gcHeapMb, gcCommittedMb);
    }

    // EventSource has no WriteEvent overload for these payload shapes, and the params object[]
    // overload boxes every argument, so they go through WriteEventCore.
    //
    // WriteEventCore is marked RequiresUnreferencedCode because EventSource reflects over the
    // payload types to build its manifest. Its own warning says this can be suppressed when the
    // payload is primitive: every event here takes only string, int, long and double.
    private const string TrimJustification =
        "Payloads are primitives (string, int, long, double) only, whose metadata trimming keeps.";

    [NonEvent]
    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026", Justification = TrimJustification)]
    private unsafe void WriteStringLongInt(int eventId, string text, long a, int b)
    {
        text ??= string.Empty;
        fixed (char* textPtr = text)
        {
            var data = stackalloc EventData[3];
            data[0] = new EventData { DataPointer = (IntPtr)textPtr, Size = (text.Length + 1) * sizeof(char) };
            data[1] = new EventData { DataPointer = (IntPtr)(&a), Size = sizeof(long) };
            data[2] = new EventData { DataPointer = (IntPtr)(&b), Size = sizeof(int) };
            WriteEventCore(eventId, 3, data);
        }
    }

    [NonEvent]
    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026", Justification = TrimJustification)]
    private unsafe void WriteStringIntLong(int eventId, string text, int a, long b)
    {
        text ??= string.Empty;
        fixed (char* textPtr = text)
        {
            var data = stackalloc EventData[3];
            data[0] = new EventData { DataPointer = (IntPtr)textPtr, Size = (text.Length + 1) * sizeof(char) };
            data[1] = new EventData { DataPointer = (IntPtr)(&a), Size = sizeof(int) };
            data[2] = new EventData { DataPointer = (IntPtr)(&b), Size = sizeof(long) };
            WriteEventCore(eventId, 3, data);
        }
    }

    [NonEvent]
    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026", Justification = TrimJustification)]
    private unsafe void WriteIntLongLong(int eventId, int a, long b, long c)
    {
        var data = stackalloc EventData[3];
        data[0] = new EventData { DataPointer = (IntPtr)(&a), Size = sizeof(int) };
        data[1] = new EventData { DataPointer = (IntPtr)(&b), Size = sizeof(long) };
        data[2] = new EventData { DataPointer = (IntPtr)(&c), Size = sizeof(long) };
        WriteEventCore(eventId, 3, data);
    }

    [NonEvent]
    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026", Justification = TrimJustification)]
    private unsafe void WriteDoubles(int eventId, double a, double b, double c, double d)
    {
        var data = stackalloc EventData[4];
        data[0] = new EventData { DataPointer = (IntPtr)(&a), Size = sizeof(double) };
        data[1] = new EventData { DataPointer = (IntPtr)(&b), Size = sizeof(double) };
        data[2] = new EventData { DataPointer = (IntPtr)(&c), Size = sizeof(double) };
        data[3] = new EventData { DataPointer = (IntPtr)(&d), Size = sizeof(double) };
        WriteEventCore(eventId, 4, data);
    }
}
