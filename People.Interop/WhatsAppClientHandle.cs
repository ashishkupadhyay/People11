using System.Runtime.InteropServices;

namespace People.Interop;

/// <summary>
/// Owns the native WhatsApp client created by <c>wa_create_client</c> (plan-01 §3; ARCH-FFI-03).
/// </summary>
/// <remarks>
/// <para>Every P/Invoke that takes this handle adds a reference for the duration of the call
/// (the <c>LibraryImport</c> marshaller calls <c>DangerousAddRef</c>/<c>DangerousRelease</c>).
/// <see cref="ReleaseHandle"/>, which calls <c>wa_destroy_client</c>, therefore runs only after the
/// last in-flight native call has returned, so a disconnect can no longer free the client while
/// another thread is still using it.</para>
/// <para>After <see cref="SafeHandle.Dispose()"/>, new calls with this handle throw
/// <see cref="ObjectDisposedException"/> instead of touching freed memory.</para>
/// <para><c>wa_destroy_client</c> returns at once: the disconnect runs on a bridge thread
/// (plan-02 stage 1). Asynchronous commands still in flight then complete with
/// <see cref="BridgeStatus.Cancelled"/>.</para>
/// </remarks>
public sealed class WhatsAppClientHandle : SafeHandle
{
    /// <summary>Called by the P/Invoke marshaller and by <see cref="CreateInvalid"/>.</summary>
    public WhatsAppClientHandle() : base(IntPtr.Zero, ownsHandle: true)
    {
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>True when the handle refers to a live native client.</summary>
    public bool IsUsable => !IsInvalid && !IsClosed;

    /// <summary>A placeholder for "no client". Passing it to the bridge sends a null pointer, which every export rejects.</summary>
    public static WhatsAppClientHandle CreateInvalid() => new();

    protected override bool ReleaseHandle()
    {
        WhatsAppNative.wa_destroy_client(handle);
        return true;
    }
}
