using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace People.Interop;

/// <summary>
/// Turns the bridge's asynchronous commands into tasks (plan-02 stage 1; ARCH-FFI-11).
/// </summary>
/// <remarks>
/// <para>Each command gets a request ID and a <see cref="TaskCompletionSource{TResult}"/>. The export
/// checks its arguments, starts the work on the Rust runtime and returns at once. When the work ends,
/// the bridge calls <see cref="OnCompleted"/> exactly once with the same ID, on a runtime thread, and
/// possibly before the export has returned.</para>
/// <para>The callback only copies the payload and completes the task. The task is created with
/// <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>, so awaiting code resumes on the
/// thread pool and never runs on the Rust thread (ARCH-FFI-09).</para>
/// </remarks>
public static unsafe class BridgeRequests
{
    /// <summary>Largest completion payload accepted (SEC-FFI-02). Real payloads are IDs, paths, URLs and small JSON arrays.</summary>
    private const int MaxPayloadBytes = 16 * 1024 * 1024;

    private static readonly ConcurrentDictionary<ulong, TaskCompletionSource<BridgeResult>> s_pending = new();
    private static readonly Lock s_registerLock = new();
    private static long s_nextRequestId;
    private static volatile bool s_registered;

    /// <summary>Number of commands waiting for their completion. For diagnostics and tests.</summary>
    public static int PendingCount => s_pending.Count;

    /// <summary>Registers the completion callback with the bridge. Safe to call more than once.</summary>
    public static void EnsureRegistered()
    {
        if (s_registered) return;
        lock (s_registerLock)
        {
            if (s_registered) return;
            var status = (BridgeStatus)WhatsAppNative.wa_register_completion_callback(&OnCompleted);
            if (status != BridgeStatus.Ok)
            {
                throw new InvalidOperationException($"The WhatsApp bridge refused the completion callback ({status}).");
            }
            s_registered = true;
        }
    }

    /// <summary>
    /// Starts one command. <paramref name="start"/> receives the request ID, calls the export and
    /// returns its status.
    /// </summary>
    /// <remarks>
    /// Cancelling <paramref name="ct"/> stops the wait, not the native work: the bridge finishes or
    /// times the command out on its own, and its late completion is ignored.
    /// </remarks>
    public static Task<BridgeResult> StartAsync(Func<ulong, int> start, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        EnsureRegistered();

        var requestId = (ulong)Interlocked.Increment(ref s_nextRequestId);
        var tcs = new TaskCompletionSource<BridgeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        s_pending[requestId] = tcs;

        int status;
        try
        {
            status = start(requestId);
        }
        catch (ObjectDisposedException)
        {
            // The client handle was disposed (sign-out or reconnect) before the call.
            s_pending.TryRemove(requestId, out _);
            return Task.FromResult(new BridgeResult(BridgeStatus.NoClient, null));
        }
        catch
        {
            s_pending.TryRemove(requestId, out _);
            throw;
        }

        if (status != (int)BridgeStatus.Ok)
        {
            // Rejected: the bridge never calls back for this ID.
            s_pending.TryRemove(requestId, out _);
            return Task.FromResult(new BridgeResult((BridgeStatus)status, null));
        }

        return ct.CanBeCanceled ? tcs.Task.WaitAsync(ct) : tcs.Task;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnCompleted(ulong requestId, int status, byte* payload, nuint payloadLength)
    {
        // No exception may cross into Rust (ARCH-FFI-08).
        TaskCompletionSource<BridgeResult>? tcs = null;
        try
        {
            if (!s_pending.TryRemove(requestId, out tcs))
            {
                return;
            }

            if (payloadLength == 0 || payload == null)
            {
                tcs.TrySetResult(new BridgeResult((BridgeStatus)status, null));
                return;
            }

            if (payloadLength > MaxPayloadBytes)
            {
                tcs.TrySetResult(new BridgeResult(BridgeStatus.InvalidResponse, null));
                return;
            }

            // Copy now: the buffer belongs to the bridge and is freed when this call returns (SEC-FFI-04).
            var text = Encoding.UTF8.GetString(payload, (int)payloadLength);
            tcs.TrySetResult(new BridgeResult((BridgeStatus)status, text));
        }
        catch
        {
            try
            {
                tcs?.TrySetResult(new BridgeResult(BridgeStatus.InvalidResponse, null));
            }
            catch
            {
                // Nothing else is safe to do on a Rust thread.
            }
        }
    }
}
