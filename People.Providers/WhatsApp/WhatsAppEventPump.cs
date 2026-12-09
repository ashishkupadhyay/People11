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
    private static readonly TimeSpan StatsInterval = TimeSpan.FromMinutes(1);

    private readonly Channel<byte[]> _batches = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Action<BridgeEvent> _apply;
    private readonly ILogger? _logger;

    // Decode statistics since the last stats line. Only the pump task touches them.
    private long _statBatches;
    private long _statEvents;
    private long _statBytes;
    private long _statDecodeTicks;
    private long _statMaxDecodeTicks;
    private long _statLastLogTimestamp = Stopwatch.GetTimestamp();
    private int _rejected;

    public WhatsAppEventPump(Action<BridgeEvent> apply, ILogger? logger, CancellationToken stopping)
    {
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _logger = logger;
        _ = Task.Run(() => RunAsync(stopping), CancellationToken.None);
    }

    public void OnBatch(ReadOnlySpan<byte> batch)
    {
        // Copy now: the buffer belongs to the bridge (SEC-FFI-04).
        _batches.Writer.TryWrite(batch.ToArray());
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
                    ProcessBatch(batch);
                }
                MaybeLogStats();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "The bridge event pump stopped.");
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
            try
            {
                _apply(ev);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to apply a {EventType} bridge event.", ev.GetType().Name);
            }
        }
    }

    /// <summary>Decodes a batch. Exposed for tests.</summary>
    internal static List<BridgeEvent>? Decode(byte[] batch) =>
        JsonSerializer.Deserialize(batch, WhatsAppBridgeJsonContext.Default.ListBridgeEvent);

    private void MaybeLogStats()
    {
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_statLastLogTimestamp, now) < StatsInterval) return;
        var rejected = Interlocked.Exchange(ref _rejected, 0);
        if (_statBatches > 0 || rejected > 0)
        {
            _logger?.LogInformation(
                "Bridge events in the last minute: {Batches} batches, {Events} events, {KiB} KiB; decoding took {DecodeMs:F1} ms in total, {MaxMs:F2} ms at most per batch; {Rejected} oversized batches refused.",
                _statBatches,
                _statEvents,
                _statBytes / 1024,
                _statDecodeTicks * 1000.0 / Stopwatch.Frequency,
                _statMaxDecodeTicks * 1000.0 / Stopwatch.Frequency,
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
