using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

// Any P/Invoke in this assembly that the resolver below doesn't handle may only load from
// System32, never from the current directory or PATH (SEC-FFI-01, CA5392).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace People.Interop;

public static unsafe partial class WhatsAppNative
{
    private const string DllName = "whatsapp_bridge.dll";

    /// <summary>
    /// The bridge ABI this build was written against. Must equal <c>WA_ABI_VERSION</c> in
    /// <c>lib.rs</c> (ARCH-FFI-13).
    /// </summary>
    public const uint ExpectedAbiVersion = 3;

    static WhatsAppNative()
    {
        // SEC-FFI-01: load the bridge by absolute path from the app's own folder (the package
        // install folder when packaged), never through a DLL search.
        NativeLibrary.SetDllImportResolver(typeof(WhatsAppNative).Assembly, ResolveBridge);
    }

    private static IntPtr ResolveBridge(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        var path = Path.Combine(AppContext.BaseDirectory, DllName);
        // An absolute path is loaded as-is. The bridge only imports Windows DLLs, so its
        // dependencies are looked up in System32 alone.
        return NativeLibrary.Load(path, assembly, DllImportSearchPath.System32);
    }

    /// <summary>
    /// Checks that the loaded bridge speaks <see cref="ExpectedAbiVersion"/>. Returns
    /// <see langword="null"/> when it does, otherwise a message for the log and the UI.
    /// </summary>
    public static string? CheckAbiVersion()
    {
        try
        {
            var actual = wa_abi_version();
            return actual == ExpectedAbiVersion
                ? null
                : $"The WhatsApp bridge (whatsapp_bridge.dll) has ABI version {actual}, but this build of People needs version {ExpectedAbiVersion}. Rebuild the bridge with build_rust.bat, then rebuild People.";
        }
        catch (EntryPointNotFoundException)
        {
            return $"The WhatsApp bridge (whatsapp_bridge.dll) is older than ABI version {ExpectedAbiVersion}. Rebuild it with build_rust.bat, then rebuild People.";
        }
        catch (DllNotFoundException)
        {
            return "The WhatsApp bridge (whatsapp_bridge.dll) is missing from the app folder. Build it with build_rust.bat, then rebuild People.";
        }
        catch (BadImageFormatException)
        {
            return "The WhatsApp bridge (whatsapp_bridge.dll) is damaged or built for another processor architecture.";
        }
    }

    [LibraryImport(DllName)]
    public static partial uint wa_abi_version();

    /// <summary>
    /// Registers the completion callback for command exports. Called by <see cref="BridgeRequests"/>.
    /// The payload is valid only during the call.
    /// </summary>
    [LibraryImport(DllName)]
    internal static partial int wa_register_completion_callback(delegate* unmanaged[Cdecl]<ulong, int, byte*, nuint, void> callback);

    [LibraryImport(DllName)]
    public static partial WhatsAppClientHandle wa_create_client();

    [LibraryImport(DllName)]
    public static partial int wa_is_client_ready(WhatsAppClientHandle client);

    [LibraryImport(DllName)]
    public static partial int wa_is_runner_alive(WhatsAppClientHandle client);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_is_authenticated(string dbPath);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_clear_session(string dbPath);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_load_cache(string dbPath);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_authenticate_qr(
        WhatsAppClientHandle client,
        string dbPath,
        delegate* unmanaged[Cdecl]<IntPtr, void> qrCallback,
        delegate* unmanaged[Cdecl]<void> successCallback,
        delegate* unmanaged[Cdecl]<IntPtr, void> errorCallback);

    [LibraryImport(DllName)]
    public static partial IntPtr wa_get_chats(WhatsAppClientHandle client);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_mark_chat_read(WhatsAppClientHandle client, string chatId);

    [LibraryImport(DllName)]
    public static partial IntPtr wa_get_contacts(WhatsAppClientHandle client);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_get_contact_name(string chatId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_get_push_name(string chatId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_get_phone_number(string chatId);

    // Async command (see BridgeRequests); use WhatsAppCommands.GetProfilePictureAsync.
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_get_profile_picture(WhatsAppClientHandle client, ulong requestId, string jid, [MarshalAs(UnmanagedType.I1)] bool preview);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_get_messages(WhatsAppClientHandle client, string chatId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_chat_ids_match(string id1, string id2);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_canonicalize_chat_id(string chatId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_is_self_chat(WhatsAppClientHandle client, string chatId);

    // Async commands (see BridgeRequests); call them through WhatsAppCommands.
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_send_message(WhatsAppClientHandle client, ulong requestId, string chatId, string text, string? quotedId, string? quotedText, string? quotedSender);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_revoke_message(WhatsAppClientHandle client, ulong requestId, string chatId, string messageId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_delete_message_for_me(WhatsAppClientHandle client, ulong requestId, string chatId, string messageId, [MarshalAs(UnmanagedType.I1)] bool fromMe, long timestampMs);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_download_media(WhatsAppClientHandle client, ulong requestId, string? chatId, string messageId, string outputPath);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_fetch_older_messages(WhatsAppClientHandle client, string chatId, int count, string? anchorId, [MarshalAs(UnmanagedType.I1)] bool anchorFromMe, long anchorTsMs);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_subscribe_presence(WhatsAppClientHandle client, string chatId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_get_messages_paginated(WhatsAppClientHandle client, string chatId, long beforeTs, int limit);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr wa_get_messages_paginated_before(WhatsAppClientHandle client, string chatId, long beforeTs, string? excludeId, int limit);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_get_message_count(WhatsAppClientHandle client, string chatId);

    [LibraryImport(DllName)]
    public static partial int wa_register_history_chunk_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<IntPtr, void> callback);

    [LibraryImport(DllName)]
    public static partial int wa_register_connection_state_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<int, void> callback);

    [LibraryImport(DllName)]
    public static partial int wa_register_message_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<IntPtr, void> callback);

    [LibraryImport(DllName)]
    public static partial int wa_register_sync_progress_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<int, void> callback);

    [LibraryImport(DllName)]
    public static partial int wa_register_chats_updated_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<void> callback);

    [LibraryImport(DllName)]
    public static partial int wa_register_chat_read_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<IntPtr, void> callback);

    [LibraryImport(DllName)]
    public static partial int wa_register_download_progress_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<IntPtr, long, long, void> callback);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_send_media(
        WhatsAppClientHandle client,
        ulong requestId,
        string chatId,
        string filePath,
        int mediaType,
        string? caption,
        string? fileName);

    [LibraryImport(DllName)]
    internal static partial int wa_get_media_limits(WhatsAppClientHandle client, ulong requestId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_send_reaction(
        WhatsAppClientHandle client,
        ulong requestId,
        string chatId,
        string messageId,
        string? senderId,
        int fromMe,
        string emoji);

    /// <summary>
    /// Frees the native client. Call only from <see cref="WhatsAppClientHandle"/>, which makes sure
    /// no other native call is still using the pointer. Returns at once; the disconnect runs on a
    /// bridge thread and commands still in flight complete with <see cref="BridgeStatus.Cancelled"/>.
    /// </summary>
    [LibraryImport(DllName)]
    internal static partial void wa_destroy_client(IntPtr clientPtr);

    /// <summary>
    /// Registers the sink for bridge diagnostics, including Rust panics caught at the FFI edge
    /// (plan-01 §3). The callback gets a <c>Microsoft.Extensions.Logging.LogLevel</c> value and a
    /// UTF-8 string that is valid only during the call, and may run on any thread.
    /// </summary>
    [LibraryImport(DllName)]
    public static partial int wa_register_log_callback(delegate* unmanaged[Cdecl]<int, IntPtr, void> callback);

    [LibraryImport(DllName)]
    public static partial void wa_free_string(IntPtr ptr);

    [LibraryImport(DllName)]
    public static unsafe partial int wa_register_picture_updated_callback(
        WhatsAppClientHandle client,
        delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> callback);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_get_group_profile_pictures(WhatsAppClientHandle client, ulong requestId, string jidsJson);

    [LibraryImport(DllName)]
    public static partial IntPtr wa_get_sync_status(WhatsAppClientHandle client);
}
