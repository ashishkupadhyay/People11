using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace People.Interop;

/// <summary>
/// Receives batches from the bridge's event stream. Implementations run on the bridge's
/// <c>wa-events</c> thread: they must copy the bytes, return quickly, never throw and never
/// call back into the bridge.
/// </summary>
public interface IBridgeEventSink
{
    /// <summary>One batch: a UTF-8 JSON array of events, valid only during the call.</summary>
    void OnBatch(ReadOnlySpan<byte> batch);

    /// <summary>A batch was refused (too large). For diagnostics only.</summary>
    void OnBatchRejected(nuint length);
}

/// <summary>
/// Connects the bridge's event stream to one <see cref="IBridgeEventSink"/> (plan-02 stage 2a;
/// ARCH-FFI-06, ARCH-FFI-09). The bridge calls back with batches of events instead of one
/// call per event kind; the sink copies each batch and decodes it off the bridge thread.
/// </summary>
public static unsafe class BridgeEvents
{
    /// <summary>Largest batch accepted (SEC-FFI-02). The bridge caps a batch at 4 MiB unless one event is larger.</summary>
    public const int MaxBatchBytes = 64 * 1024 * 1024;

    private static readonly Lock s_registerLock = new();
    private static GCHandle s_sinkHandle;

    /// <summary>
    /// Registers <paramref name="sink"/> for the rest of the process. A second call with another
    /// sink replaces the first. Throws when the bridge refuses the callback.
    /// </summary>
    public static void Register(IBridgeEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (s_registerLock)
        {
            // The handle stays allocated: the bridge may still hold the old user_data while a
            // batch is in flight, so a replaced handle is never freed (one per process in practice).
            s_sinkHandle = GCHandle.Alloc(sink);
            var status = (BridgeStatus)WhatsAppNative.wa_register_event_callback(&OnBatch, (void*)GCHandle.ToIntPtr(s_sinkHandle));
            if (status != BridgeStatus.Ok)
            {
                throw new InvalidOperationException($"The WhatsApp bridge refused the event callback ({status}).");
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnBatch(void* userData, byte* batch, nuint length)
    {
        // No exception may cross into Rust (ARCH-FFI-08).
        try
        {
            if (userData == null || batch == null || length == 0)
            {
                return;
            }

            if (GCHandle.FromIntPtr((IntPtr)userData).Target is not IBridgeEventSink sink)
            {
                return;
            }

            if (length > MaxBatchBytes)
            {
                sink.OnBatchRejected(length);
                return;
            }

            sink.OnBatch(new ReadOnlySpan<byte>(batch, (int)length));
        }
        catch
        {
            // Nothing else is safe to do on a Rust thread.
        }
    }
}
