using System.Runtime.InteropServices;

namespace People.Interop.Engine;

/// <summary>
/// The new core's exports in <c>whatsapp_bridge.dll</c> (<c>engine/ffi/mod.rs</c> and <c>messages.rs</c>,
/// plan-09 stages C1 to C3).
/// They follow the bridge's conventions: a request export returns <see cref="BridgeStatus.Ok"/> and
/// later completes through <see cref="BridgeRequests"/>, or returns the error and never completes.
/// </summary>
internal static unsafe partial class EngineNative
{
    private const string DllName = "whatsapp_bridge.dll";

    /// <summary>Must equal <c>PE_ABI_VERSION</c> in <c>engine/ffi/mod.rs</c> (ARCH-FFI-13).</summary>
    public const uint ExpectedAbiVersion = 4;

    static EngineNative()
    {
        // The DLL is loaded by absolute path through WhatsAppNative's resolver (SEC-FFI-01).
        WhatsAppNative.EnsureResolver();
    }

    [LibraryImport(DllName)]
    public static partial uint pe_abi_version();

    [LibraryImport(DllName)]
    public static partial EngineHandle pe_create();

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_start(EngineHandle engine, string folder, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_chat_page(
        EngineHandle engine, int folder, int hasAfter, long pinnedTsMs, long lastTsMs, long chatId, int count, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_changes(EngineHandle engine, long rev, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_unread(EngineHandle engine, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_open_chat(EngineHandle engine, long chat, int count, ulong requestId);

    /// <summary><paramref name="part"/>: 1 before the place, 2 from it on.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_message_page(EngineHandle engine, long chat, int part, long tsMs, long id, int count, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_message_changes(EngineHandle engine, long chat, long tsMs, long id, long rev, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_thumbnail(EngineHandle engine, long message, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_mark_read(EngineHandle engine, long chat, long tsMs, long id, ulong requestId);

    /// <summary><paramref name="folder"/>: the media folder, absolute. Answers <c>{"path": …}</c>.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_download(EngineHandle engine, long message, string folder, ulong requestId);

    /// <summary>Not a request: OK, or NotFound when no download of the message was running.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_cancel_download(EngineHandle engine, long message);

    [LibraryImport(DllName)]
    public static partial int pe_reconnect_now(EngineHandle engine);

    [LibraryImport(DllName)]
    public static partial int pe_shut_down(EngineHandle engine, ulong requestId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_forget(EngineHandle engine, string folder, ulong requestId);

    /// <summary>Frees the engine. Only <see cref="EngineHandle"/> calls it.</summary>
    [LibraryImport(DllName)]
    public static partial void pe_destroy(IntPtr engine);
}

/// <summary>
/// Owns one engine made by <c>pe_create</c>. Every call holds a reference, so <c>pe_destroy</c> runs
/// only after the last call returned (ARCH-FFI-03), as with <see cref="WhatsAppClientHandle"/>.
/// </summary>
public sealed class EngineHandle : SafeHandle
{
    public EngineHandle() : base(IntPtr.Zero, ownsHandle: true)
    {
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        EngineNative.pe_destroy(handle);
        return true;
    }
}
