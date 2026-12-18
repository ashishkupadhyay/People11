using System.Runtime.InteropServices;

namespace People.Core.Diagnostics;

/// <summary>
/// This process's private working set: the RAM only it uses, without the shared DLL pages that
/// <see cref="Environment.WorkingSet"/> includes. .NET has no property for it.
/// </summary>
/// <remarks>
/// Windows reports it in PROCESS_MEMORY_COUNTERS_EX2, from Windows 10 and 11 22H2 with the
/// September 2023 update on
/// (https://learn.microsoft.com/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2).
/// </remarks>
internal static partial class ProcessMemory
{
    /// <summary>Bytes, or 0 when this Windows version doesn't report it.</summary>
    public static long PrivateWorkingSet()
    {
        if (!OperatingSystem.IsWindows()) return 0;

        var counters = new Counters { Size = (uint)Marshal.SizeOf<Counters>() };
        return GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size)
            ? (long)counters.PrivateWorkingSetSize
            : 0;
    }

    /// <summary>PROCESS_MEMORY_COUNTERS_EX2 (psapi.h).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    /// <summary>A pseudo-handle, which needs no closing.</summary>
    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessMemoryInfo(nint process, ref Counters counters, uint size);
}
