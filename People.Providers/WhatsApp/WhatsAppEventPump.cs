using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Interop;

namespace People.Providers.WhatsApp;

/// <summary>
/// Takes event batches from the bridge (plan-02 stage 2a) and applies them, in order, on one
/// background task.
/// </summary>
/// <remarks>
/// <para><see cref="OnBatch"/> runs on the bridge's <c>wa-events</c> thread. It only copies the
/// bytes into an unbounded channel and returns, so no C# work ever runs on a bridge thread
/// (ARCH-FFI-09). The channel is unbounded on purpose: message events can't be dropped, and the
/// bridge already coalesces the only droppable kind (progress) before it sends.</para>
/// <para>One reader decodes each batch with source-generated System.Text.Json and hands each
/// event to the provider. Decoding time is measured and logged once a minute while events flow,
/// so the JSON-or-binary decision can be made on numbers (Ashish, 2026-12-09).</para>
/// </remarks>
internal sealed class WhatsAppEventPump : IBridgeEventSink
{
    private static readonly TimeSpan DefaultStatsInterval = TimeSpan.FromMinutes(1);
    // An event that takes longer than this to apply is logged, by type only (no content).
    private static readonly TimeSpan SlowEventThreshold = TimeSpan.FromSeconds(1);
    // How often the stall check looks at the event being applied.
    private static readonly TimeSpan StallCheckInterval = TimeSpan.FromSeconds(10);

    private readonly Channel<byte[]> _batches = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Action<BridgeEvent> _apply;
    private readonly ILogger? _logger;
    private readonly TimeSpan _statsInterval;

    // Batches queued but not yet taken by the pump. Counted here because a single-reader unbounded
    // channel doesn't support ChannelReader.Count (it throws NotSupportedException, which stopped
    // the pump in the 2026-12-10 retest).
    private long _waiting;

    // Decode statistics since the last stats line. Only the pump task touches them.
    private long _statBatches;
    private long _statEvents;
    private long _statBytes;
    private long _statDecodeTicks;
    private long _statMaxDecodeTicks;
    private long _statLastLogTimestamp = Stopwatch.GetTimestamp();
    private int _rejected;

    // The event being applied right now, for the stall check (written by the pump task only).
    private long _currentEventStart;
    private string? _currentEventType;
    private long _stallReportedFor;
    private readonly Timer _stallTimer;
    private readonly Task _running;

    public WhatsAppEventPump(Action<BridgeEvent> apply, ILogger? logger, CancellationToken stopping)
        : this(apply, logger, stopping, DefaultStatsInterval)
    {
    }

    /// <summary>For tests: a shorter stats interval.</summary>
    internal WhatsAppEventPump(Action<BridgeEvent> apply, ILogger? logger, CancellationToken stopping, TimeSpan statsInterval)
    {
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _logger = logger;
        _statsInterval = statsInterval;
        _stallTimer = new Timer(_ => CheckForStall(), null, StallCheckInterval, StallCheckInterval);
        _running = Task.Run(() => RunAsync(stopping), CancellationToken.None);
    }

    public void OnBatch(ReadOnlySpan<byte> batch)
    {
        // Copy now: the buffer belongs to the bridge (SEC-FFI-04).
        if (_batches.Writer.TryWrite(batch.ToArray()))
        {
            Interlocked.Increment(ref _waiting);
        }
    }

    /// <summary>
    /// Takes no more batches and returns once the ones already here have been applied (quit).
    /// </summary>
    public async Task CompleteAsync()
    {
        _batches.Writer.TryComplete();
        await _running.ConfigureAwait(false);
        _stallTimer.Dispose();
    }

    public void OnBatchRejected(nuint length)
    {
        Interlocked.Increment(ref _rejected);
    }

    private async Task RunAsync(CancellationToken stopping)
    {
        try
        {
            while (await _batches.Reader.WaitToReadAsync(stopping).ConfigureAwait(false))
            {
                while (_batches.Reader.TryRead(out var batch))
                {
                    Interlocked.Decrement(ref _waiting);
                    ProcessBatch(batch);
                    // Also while a backlog is being worked off, so a slow pump still shows up.
                    MaybeLogStats();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // ProcessBatch and MaybeLogStats never throw, so this is only reachable through a bug
            // in the channel itself; every later event would be lost, so say so loudly.
            _logger?.LogCritical(ex, "The bridge event pump stopped; no more bridge events will be applied.");
        }
    }

    /// <summary>Decodes one batch and applies its events. Never throws.</summary>
    internal void ProcessBatch(byte[] batch)
    {
        var start = Stopwatch.GetTimestamp();
        List<BridgeEvent>? events;
        try
        {
            events = Decode(batch);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // SEC-FFI-02: a malformed batch is dropped whole; log its size and the error kind only,
            // never its content (SEC-LOG-01).
            _logger?.LogError("Dropped a malformed bridge event batch ({Bytes} bytes): {ErrorKind}.", batch.Length, ex.GetType().Name);
            return;
        }
        var decodeTicks = Stopwatch.GetTimestamp() - start;

        _statBatches++;
        _statBytes += batch.Length;
        _statDecodeTicks += decodeTicks;
        if (decodeTicks > _statMaxDecodeTicks) _statMaxDecodeTicks = decodeTicks;
        if (events == null) return;
        _statEvents += events.Count;

        foreach (var ev in events)
        {
            if (ev == null) continue;
            var applyStart = Stopwatch.GetTimestamp();
            _currentEventType = ev.GetType().Name;
            Volatile.Write(ref _currentEventStart, applyStart);
            try
            {
                _apply(ev);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to apply a {EventType} bridge event.", ev.GetType().Name);
            }
            finally
            {
                Volatile.Write(ref _currentEventStart, 0);
            }
            var applyTime = Stopwatch.GetElapsedTime(applyStart);
            if (applyTime >= SlowEventThreshold)
            {
                _logger?.LogWarning("Applying a {EventType} bridge event took {Ms:F0} ms.", ev.GetType().Name, applyTime.TotalMilliseconds);
            }
        }
    }

    /// <summary>Decodes a batch. Exposed for tests.</summary>
    internal static List<BridgeEvent>? Decode(byte[] batch) =>
        JsonSerializer.Deserialize(batch, WhatsAppBridgeJsonContext.Default.ListBridgeEvent);

    /// <summary>
    /// Logs, once per event, when the pump has been applying the same event for a long time, so a
    /// stuck handler shows up in the log while it is stuck (no content, type and time only).
    /// </summary>
    private void CheckForStall()
    {
        try
        {
            var start = Volatile.Read(ref _currentEventStart);
            if (start == 0 || start == Volatile.Read(ref _stallReportedFor)) return;
            var running = Stopwatch.GetElapsedTime(start);
            if (running < StallCheckInterval) return;
            Volatile.Write(ref _stallReportedFor, start);
            _logger?.LogWarning(
                "The bridge event pump has been applying a {EventType} event for {Seconds:F0} s; {Waiting} batches are waiting.",
                _currentEventType,
                running.TotalSeconds,
                Interlocked.Read(ref _waiting));
        }
        catch
        {
        }
    }

    /// <summary>Logs the per-minute stats line when it's due. Never throws.</summary>
    private void MaybeLogStats()
    {
        try
        {
            LogStatsIfDue();
        }
        catch
        {
            // A diagnostics line must never stop the pump.
        }
    }

    private void LogStatsIfDue()
    {
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_statLastLogTimestamp, now) < _statsInterval) return;
        var rejected = Interlocked.Exchange(ref _rejected, 0);
        if (_statBatches > 0 || rejected > 0)
        {
            _logger?.LogInformation(
                "Bridge events in the last minute: {Batches} batches, {Events} events, {KiB} KiB; decoding took {DecodeMs:F1} ms in total, {MaxMs:F2} ms at most per batch; {Waiting} batches waiting; {Rejected} oversized batches refused.",
                _statBatches,
                _statEvents,
                _statBytes / 1024,
                _statDecodeTicks * 1000.0 / Stopwatch.Frequency,
                _statMaxDecodeTicks * 1000.0 / Stopwatch.Frequency,
                Interlocked.Read(ref _waiting),
                rejected);
        }
        _statBatches = 0;
        _statEvents = 0;
        _statBytes = 0;
        _statDecodeTicks = 0;
        _statMaxDecodeTicks = 0;
        _statLastLogTimestamp = now;
    }
}
