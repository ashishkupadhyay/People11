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
    public const uint ExpectedAbiVersion = 11;

    static WhatsAppNative()
    {
        // SEC-FFI-01: load the bridge by absolute path from the app's own folder (the package
        // install folder when packaged), never through a DLL search.
        NativeLibrary.SetDllImportResolver(typeof(WhatsAppNative).Assembly, ResolveBridge);
    }

    /// <summary>
    /// Runs the static constructor, which sets the resolver for the whole assembly. Other classes
    /// that import from the bridge (<c>Engine.EngineNative</c>) call it before their first call.
    /// </summary>
    internal static void EnsureResolver()
    {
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

    // Async command (see BridgeRequests); use WhatsAppCommands.PrepareQuitAsync.
    [LibraryImport(DllName)]
    internal static partial int wa_prepare_quit(WhatsAppClientHandle client, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int wa_is_client_ready(WhatsAppClientHandle client);

    [LibraryImport(DllName)]
    public static partial int wa_is_runner_alive(WhatsAppClientHandle client);

    /// <summary>
    /// Asks the bridge to try to reconnect now instead of waiting out WhatsApp's reconnect backoff
    /// (plan-02 stage 2c retest). <paramref name="reason"/> is a <see cref="ReconnectReason"/>.
    /// Returns at once and does nothing while connected. 0 when the request was taken, otherwise
    /// a <c>BridgeStatus</c> code.
    /// </summary>
    [LibraryImport(DllName)]
    public static partial int wa_reconnect_now(WhatsAppClientHandle client, int reason);

    /// <summary>
    /// Stops the upload of the media message <paramref name="messageId"/> (plan-02 stage 2b, ABI 7).
    /// Returns at once. <see cref="BridgeStatus.Ok"/>: it was uploading, and its send completes
    /// with <see cref="BridgeStatus.Cancelled"/>. <see cref="BridgeStatus.NotFound"/>: no upload
    /// was running; the caller stops the message itself. <see cref="BridgeStatus.Busy"/>: the
    /// server already has the file and the message goes. Use <see cref="CancelUpload"/>.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_cancel_upload(string messageId);

    /// <summary>
    /// Stops the upload of the media message <paramref name="messageId"/>; see
    /// <see cref="wa_cancel_upload"/>. An ID the bridge wouldn't send under returns
    /// <see cref="BridgeStatus.InvalidArgument"/> without a call.
    /// </summary>
    public static BridgeStatus CancelUpload(string? messageId)
    {
        if (!IsValidOutgoingMessageId(messageId))
        {
            return BridgeStatus.InvalidArgument;
        }

        var status = wa_cancel_upload(messageId);
        // SEC-FFI-02: only the documented answers.
        return status switch
        {
            (int)BridgeStatus.Ok => BridgeStatus.Ok,
            (int)BridgeStatus.NotFound => BridgeStatus.NotFound,
            (int)BridgeStatus.Busy => BridgeStatus.Busy,
            (int)BridgeStatus.InvalidArgument => BridgeStatus.InvalidArgument,
            (int)BridgeStatus.Panic => BridgeStatus.Panic,
            _ => BridgeStatus.InvalidResponse,
        };
    }

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_is_authenticated(string dbPath);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_clear_session(string dbPath);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_load_cache(string dbPath);

    /// <summary>
    /// Starts connecting with the session at <paramref name="dbPath"/>. The QR code, success and
    /// fatal errors arrive as <c>qr</c>, <c>authenticated</c> and <c>error</c> events on the event
    /// stream (see <see cref="BridgeEvents"/>).
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int wa_authenticate_qr(WhatsAppClientHandle client, string dbPath);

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

    /// <summary>
    /// A new WhatsApp message ID (<c>3EB0</c> and 18 hex digits) for a message the app is about
    /// to commit and send (REL-SEND-01). Needs no client. Free the result with
    /// <see cref="wa_free_string"/>; <see cref="IntPtr.Zero"/> only if the bridge failed.
    /// Use <see cref="NewMessageId"/>.
    /// </summary>
    [LibraryImport(DllName)]
    internal static partial IntPtr wa_new_message_id();

    /// <summary>
    /// A new WhatsApp message ID from the bridge, checked before use (SEC-FFI-02), or
    /// <see langword="null"/> when the bridge returned nothing usable.
    /// </summary>
    public static string? NewMessageId()
    {
        var ptr = wa_new_message_id();
        if (ptr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var id = Marshal.PtrToStringUTF8(ptr);
            return IsValidOutgoingMessageId(id) ? id : null;
        }
        finally
        {
            wa_free_string(ptr);
        }
    }

    /// <summary>
    /// True for an ID the bridge accepts for a message to send: 8 to 64 ASCII letters and
    /// digits. Matches <c>is_valid_outgoing_message_id</c> in the bridge.
    /// </summary>
    public static bool IsValidOutgoingMessageId([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id)
    {
        if (id is null || id.Length < 8 || id.Length > 64)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    // Async commands (see BridgeRequests); call them through WhatsAppCommands.
    // wa_send_message and wa_send_media write the message under messageId (null makes a new ID).
    // Success means it was written; the server's ack arrives later as a message event with status
    // Sent and WhatsApp's time, or Failed (plan-02 stage 2c).
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_send_message(WhatsAppClientHandle client, ulong requestId, string chatId, string text, string? quotedId, string? quotedText, string? quotedSender, string? messageId);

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

    /// <summary>
    /// Registers the event stream callback (plan-02 stage 2a). Called by <see cref="BridgeEvents"/>.
    /// The batch is valid only during the call; <paramref name="userData"/> comes back unchanged.
    /// </summary>
    [LibraryImport(DllName)]
    internal static partial int wa_register_event_callback(delegate* unmanaged[Cdecl]<void*, byte*, nuint, void> callback, void* userData);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_send_media(
        WhatsAppClientHandle client,
        ulong requestId,
        string chatId,
        string filePath,
        int mediaType,
        string? caption,
        string? fileName,
        string? messageId,
        byte[]? thumbnail,
        nuint thumbnailLen,
        uint width,
        uint height,
        uint seconds);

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


    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int wa_get_group_profile_pictures(WhatsAppClientHandle client, ulong requestId, string jidsJson);

    [LibraryImport(DllName)]
    public static partial IntPtr wa_get_sync_status(WhatsAppClientHandle client);
}

/// <summary>Why the app asks for a reconnect (<see cref="WhatsAppNative.wa_reconnect_now"/>); values match <c>reconnect.rs</c>.</summary>
public enum ReconnectReason
{
    /// <summary>Windows reported a network change.</summary>
    NetworkChanged = 1,

    /// <summary>A message is waiting to be sent.</summary>
    MessageWaiting = 2,
}
