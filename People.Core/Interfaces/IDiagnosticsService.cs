namespace People.Core.Interfaces;

/// <summary>
/// Local diagnostics for Settings → About (plan-01 §4; SEC-LOG-02, SEC-LOG-08).
/// Nothing here uploads anything: sharing a log or report is always the user's own action.
/// </summary>
public interface IDiagnosticsService
{
    /// <summary>Folder that holds the app's rotating log files.</summary>
    string LogFolderPath { get; }

    /// <summary>Opens the log folder in File Explorer.</summary>
    Task<bool> OpenLogFolderAsync();

    /// <summary>
    /// Builds the plain-text report that "Copy diagnostics" shows to the user before copying:
    /// app and OS versions, connection state and the most recent (already redacted) log lines.
    /// </summary>
    Task<string> BuildReportAsync(CancellationToken ct = default);
}
