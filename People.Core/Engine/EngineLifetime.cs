using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// Which WhatsApp core this run of People uses. Read once at start from the setting
/// <see cref="SettingKey"/>: only one core runs at a time, so a change needs a restart (plan-09 C1).
/// </summary>
public sealed record CoreChoice(bool UseEngine)
{
    /// <summary>"Use the new engine (preview)" in Settings. Off by default.</summary>
    public const string SettingKey = "UseNewEngine";
}

/// <summary>
/// Starts and stops the new core for the app: once, in its own folder (<c>LocalState\engine</c>,
/// plan-09 C1 decision 1), and links again after the phone removed this device.
/// </summary>
/// <param name="media">Its received files, deleted when it links again (ARCH-DATA-18).</param>
/// <param name="network">Windows' network, passed on to the core (C3a retest).</param>
public sealed class EngineLifetime(IEngineClient engine, ChatListStore store, string folder, ILogger<EngineLifetime>? logger = null, EngineMedia? media = null, INetworkWatch? network = null)
{
    private readonly Lock _lock = new();
    private Task? _starting;
    private bool _watching;

    /// <summary>True once a start was asked for.</summary>
    public bool IsStarted
    {
        get { lock (_lock) return _starting is not null; }
    }

    /// <summary>Starts the core, once. A failed start can be tried again.</summary>
    public Task StartAsync()
    {
        lock (_lock)
        {
            if (_starting is { IsFaulted: false, IsCanceled: false }) return _starting;
            return _starting = StartOnceAsync();
        }
    }

    /// <summary>
    /// What is still on its way to WhatsApp, for the question before quitting (UX-NOTIF-15). Nothing
    /// when the core never started, or when it can't say within <paramref name="limit"/>: quitting
    /// loses nothing either way, as the outbox stays on the disk. HD copies the app is still making are
    /// counted either way, as a quit loses them (d16).
    /// </summary>
    public async Task<StillSending> StillSendingAsync(TimeSpan limit)
    {
        if (!IsStarted) return StillSending.None;
        StillSending read;
        try
        {
            using var timeout = new CancellationTokenSource(limit);
            read = await engine.ReadSendingAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is EngineException or OperationCanceledException)
        {
            logger?.LogInformation("What is still sending wasn't known before quitting: {Kind}", ex.GetType().Name);
            read = StillSending.None;
        }
        return media?.HdCopiesMaking is > 0 and var hd ? read with { HdPreparing = hd } : read;
    }

    /// <summary>Closes the core's files for the app's end. Nothing happens if it never started.</summary>
    public async Task ShutDownAsync()
    {
        if (!IsStarted) return;
        await engine.ShutDownAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Starts again with the same account: after a failed start, or when nobody scanned the codes
    /// in time (a new session gives new codes).
    /// </summary>
    public async Task StartAgainAsync()
    {
        if (IsStarted) await engine.ShutDownAsync().ConfigureAwait(false);
        lock (_lock) _starting = null;
        await StartAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// After the phone removed this device, or the store's key was lost: deletes the account's files
    /// (SEC-DATA-04) and its received files, and starts again, which shows a new code.
    /// </summary>
    public async Task LinkAgainAsync()
    {
        logger?.LogInformation("The new core links again: its account files are deleted.");
        await engine.ShutDownAsync().ConfigureAwait(false);
        await engine.ForgetAsync(folder).ConfigureAwait(false);
        DeleteMedia();
        store.Clear();
        lock (_lock) _starting = null;
        await StartAsync().ConfigureAwait(false);
    }

    private void DeleteMedia()
    {
        try
        {
            media?.DeleteAll();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The files stay until the next link again or "clear local data"; the new account never names them.
            logger?.LogWarning("The new core's media folder couldn't be deleted: {Kind}", ex.GetType().Name);
        }
    }

    private async Task StartOnceAsync()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await engine.StartAsync(folder).ConfigureAwait(false);
        Diagnostics.PerfLog.Stage("engine-start", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        WatchNetwork();
        // With a network the core connects anyway; without one it should know from the start.
        if (network is { HasNetwork: false }) engine.NetworkChanged(false);
    }

    private void WatchNetwork()
    {
        if (network is null) return;
        lock (_lock)
        {
            if (_watching) return;
            _watching = true;
        }
        network.Changed += (_, hasNetwork) =>
        {
            if (!IsStarted) return;
            logger?.LogInformation("Windows reports {Network}", hasNetwork ? "a network" : "no network");
            engine.NetworkChanged(hasNetwork);
        };
    }
}
