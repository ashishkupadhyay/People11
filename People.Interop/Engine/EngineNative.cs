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
    public const uint ExpectedAbiVersion = 21;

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
    public static partial int pe_chat(EngineHandle engine, long chat, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_changes(EngineHandle engine, long rev, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_unread(EngineHandle engine, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_sending(EngineHandle engine, ulong requestId);

    [LibraryImport(DllName)]
    public static unsafe partial int pe_forward(EngineHandle engine, long message, long* chats, nuint count, ulong requestId);

    /// <summary>"Frequently contacted" in the forward picker (fix 5): <c>{chats}</c>, IDs only.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_frequent_chats(EngineHandle engine, ulong requestId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_is_member(EngineHandle engine, long chat, string jid, ulong requestId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_add_member(EngineHandle engine, long chat, string jid, ulong requestId);

    /// <summary>Older messages from the phone (E3): <c>{older, added}</c>.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_request_older(EngineHandle engine, long chat, ulong requestId);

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
    /// <summary>Answers <c>{"marked": …}</c>.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_mark_played(EngineHandle engine, long message, ulong requestId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_download(EngineHandle engine, long message, string folder, int again, ulong requestId);

    /// <summary>A link's or document's larger preview, into the media folder. Answers <c>{"path": …}</c>.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_preview(EngineHandle engine, long message, string folder, ulong requestId);

    /// <summary>The user's own message's info (D3). Answers <c>{"group", "sentMs", "people"}</c> or <c>null</c>.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_message_info(EngineHandle engine, long id, ulong requestId);

    /// <summary>A chat's downloaded files. Answers <c>{"files": …, "bytes": …}</c>.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_chat_media(EngineHandle engine, long chat, ulong requestId);

    /// <summary>Free up space: deletes a chat's downloaded files. Answers as <see cref="pe_chat_media"/>.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_free_chat_media(EngineHandle engine, long chat, string folder, ulong requestId);

    /// <summary>A video's first frame was kept beside it (ABI 7). Answers <c>{"marked": …}</c>: false when the video is no longer here.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_frame_kept(EngineHandle engine, long message, long bytes, string folder, ulong requestId);

    /// <summary>A person's profile photo by their JID (ABI 8, C3c). Answers <c>{"path": …, "chat": …}</c>, each null without one.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_person_picture(EngineHandle engine, string jid, string folder, ulong requestId);

    /// <summary>A chat's profile photo, into the avatars folder. Answers <c>{"path": …}</c>, null without one.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_picture(EngineHandle engine, long chat, string folder, ulong requestId);

    /// <summary>
    /// A text the user sent (ABI 9, D1), answering message <paramref name="quoted"/>, 0 none (ABI 10, D2), with
    /// a link's preview: <paramref name="link"/> JSON or null, and its JPEG, null and 0 without one (ABI 11); its larger
    /// JPEG in <paramref name="picture"/>, with its sides in the JSON (D2 test), null and 0 without one.
    /// Answers <c>{"id": …}</c>; NotFound without the chat, Remote where the user can't write, TooLarge over WhatsApp's limit.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_send_text(
        EngineHandle engine, long chat, string text, long quoted, string? link, byte* thumbnail, nuint thumbnailLength,
        byte* picture, nuint pictureLength, ulong requestId);

    /// <summary>Not a request (ABI 11): the user is at the window (1) or not (0), with chat <paramref name="chat"/> open, 0 none.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_present(EngineHandle engine, int present, long chat);

    /// <summary>Not a request (ABI 11): the user types in the chat's box (1) or stopped (0).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_typing(EngineHandle engine, long chat, int typing);

    /// <summary><paramref name="again"/>: 1 Try again, 0 Delete, on a message that wasn't sent. Answers <c>{"marked": …}</c>.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_unsent(EngineHandle engine, long message, int again, ulong requestId);

    /// <summary>A chat's draft and the message its reply bar answers (0 none); both empty forget it. <paramref name="leaving"/> 1: the chat list shows it now (ABI 10, D2). Answers <c>{"marked": true}</c>.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_save_draft(EngineHandle engine, long chat, string text, long quoted, int leaving, ulong requestId);

    /// <summary>The user's reaction to a message (ABI 12, D2b), empty to take it back. Answers <c>{"done": …}</c>.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_react(EngineHandle engine, long message, string emoji, ulong requestId);

    /// <summary>The user's reaction to the whole album <paramref name="item"/> is in, by its header (ABI 17, d9 retest).</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_react_album(EngineHandle engine, long item, string emoji, ulong requestId);

    /// <summary>The user's new words for their own text (ABI 12). Answers <c>{"done": …, "why": …}</c>; TooLarge: too long.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_edit(EngineHandle engine, long message, string text, ulong requestId);

    /// <summary><paramref name="scope"/> 1 for everyone, 2 for the user, which waits <paramref name="undoMs"/> for Undo (ABI 12).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_delete(EngineHandle engine, long message, int scope, long undoMs, ulong requestId);

    /// <summary><paramref name="undo"/> 1: the message comes back; 0: the delete for me goes now (ABI 12).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_undo_delete(EngineHandle engine, long message, int undo, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_star(EngineHandle engine, long message, int starred, ulong requestId);

    /// <summary>Keeps a disappearing message (<paramref name="kept"/> 1) or undoes the user's keep (0) (ABI 19, E2).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_keep(EngineHandle engine, long message, int kept, ulong requestId);

    /// <summary>Mutes a chat until <paramref name="untilMs"/> (-1: always) or unmutes it (0) (ABI 18).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_mute(EngineHandle engine, long chat, long untilMs, ulong requestId);

    /// <summary>Pins for <paramref name="durationS"/> seconds: a day, 7 or 30 days (ABI 12).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_pin(EngineHandle engine, long message, long durationS, ulong requestId);

    [LibraryImport(DllName)]
    public static partial int pe_unpin(EngineHandle engine, long message, ulong requestId);

    /// <summary>Pins the whole album <paramref name="item"/> is in, by its header (joined-build test).</summary>
    [LibraryImport(DllName)]
    public static partial int pe_pin_album(EngineHandle engine, long item, long durationS, ulong requestId);

    /// <summary>
    /// A file the user sent (ABI 14, D4b): <paramref name="path"/> is only read; <paramref name="options"/> is
    /// <c>{"kind", "caption", "quoted", "fileName", "width", "height", "durationMs", "waveform", "album"}</c>;
    /// the small JPEG beside, null and 0 without one. Answers <c>{"id": …}</c>; TooLarge over WhatsApp's
    /// limit, Io when the file can't be read, NotFound without the chat, Remote where the user can't write.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_send_media(
        EngineHandle engine, long chat, string path, string folder, string options, byte* thumbnail, nuint thumbnailLength, ulong requestId);

    /// <summary>
    /// A photo or video stored before its copies are made (ABI 17, d9 retest): <c>path</c> is the user's own
    /// file, only named for its type. Answers <c>{"id": …}</c>; the file follows with <see cref="pe_media_ready"/>.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_start_media(
        EngineHandle engine, long chat, string path, string folder, string options, byte* thumbnail, nuint thumbnailLength, ulong requestId);

    /// <summary>
    /// The file of a message <see cref="pe_start_media"/> stored (ABI 17), with the arguments of
    /// <see cref="pe_send_media"/>. Answers <c>{"stored": …}</c>: false when the user deleted it meanwhile.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_media_ready(
        EngineHandle engine, long message, string path, string folder, string options, byte* thumbnail, nuint thumbnailLength, ulong requestId);

    /// <summary>
    /// The HD copy of a photo or video, made after its message went on its way (ABI 20): <c>path</c> is the
    /// copy, only read. Answers <c>{"stored": …}</c>: false when the message can't take it any more.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_hd_ready(EngineHandle engine, long message, string path, string folder, long width, long height, ulong requestId);

    /// <summary>
    /// Whether a photo or video says where it was taken (ABI 20): <paramref name="found"/> 1 or 0. Unclean when
    /// its structure can't be read. Blocking, a few KB read, no engine: call it off the UI thread.
    /// </summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int pe_where_taken(string path, out int found);

    /// <summary>A new album of 2 to 30 photos and videos (ABI 14). Answers <c>{"album": …}</c>.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_new_album(EngineHandle engine, long chat, int images, int videos, ulong requestId);

    /// <summary>Cancel on an upload (ABI 14). Answers <c>{"stopped": …}</c>: true, false (too late) or null.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_cancel_upload(EngineHandle engine, long message, ulong requestId);

    /// <summary>WhatsApp's size limits (ABI 14). Answers <c>{"image", "video", "audio", "document"}</c> in bytes.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_media_limits(EngineHandle engine, ulong requestId);

    /// <summary>Not a request: OK, or NotFound when no download of the message was running.</summary>
    [LibraryImport(DllName)]
    public static partial int pe_cancel_download(EngineHandle engine, long message);

    [LibraryImport(DllName)]
    public static partial int pe_reconnect_now(EngineHandle engine);

    [LibraryImport(DllName)]
    public static partial int pe_network(EngineHandle engine, int hasNetwork);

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
