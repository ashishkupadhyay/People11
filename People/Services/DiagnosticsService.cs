using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using People.Core.Diagnostics;
using People.Core.Interfaces;

namespace People.Services;

/// <summary>
/// Settings → About diagnostics (plan-01 §4; SEC-LOG-02, SEC-LOG-08). Reads only what the
/// file logger already wrote (redacted) plus non-identifying app and OS facts.
/// Nothing is uploaded: the user sees the report and copies it themselves.
/// </summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private const int ReportLogLines = 100;

    private readonly RollingFileLoggerProvider _logs;
    private readonly IEnumerable<IMessagingProvider> _providers;

    public DiagnosticsService(RollingFileLoggerProvider logs, IEnumerable<IMessagingProvider> providers)
    {
        _logs = logs;
        _providers = providers;
    }

    public string LogFolderPath => _logs.LogDirectory;

    public async Task<bool> OpenLogFolderAsync()
    {
        Directory.CreateDirectory(_logs.LogDirectory);
        return await Windows.System.Launcher.LaunchFolderPathAsync(_logs.LogDirectory);
    }

    public Task<string> BuildReportAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        _logs.Flush();
        ct.ThrowIfCancellationRequested();

        var sb = new StringBuilder();
        sb.AppendLine("People diagnostics report");
        sb.AppendLine($"Created: {DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ}");
        sb.AppendLine($"App version: {GetAppVersion()}");
        sb.AppendLine($"Windows: {Environment.OSVersion.Version}");
        sb.AppendLine($"Architecture: {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        foreach (var provider in _providers)
        {
            sb.AppendLine($"{provider.PlatformId}: {provider.ConnectionState}");
        }

        // Plan-09 A1: this run's measurements, numbers and fixed labels only (SEC-LOG-01).
        sb.AppendLine();
        sb.AppendLine("Performance (this run, numbers only):");
        PerfLog.MemorySnapshot("diagnostics-report");
        foreach (var line in PerfLog.RecentLines())
        {
            ct.ThrowIfCancellationRequested();
            sb.AppendLine(line);
        }

        sb.AppendLine();
        sb.AppendLine($"Last {ReportLogLines} log lines (identifiers are hashed, text and paths removed):");
        foreach (var line in _logs.ReadRecentLines(ReportLogLines))
        {
            ct.ThrowIfCancellationRequested();
            sb.AppendLine(line);
        }
        return sb.ToString();
    }, ct);

    private static string GetAppVersion()
    {
        try
        {
            var v = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
        }
        catch (InvalidOperationException)
        {
            return typeof(DiagnosticsService).Assembly.GetName().Version?.ToString() ?? "unknown";
        }
    }
}
