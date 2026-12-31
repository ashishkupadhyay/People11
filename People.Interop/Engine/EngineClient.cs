using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.Interop.Engine;

/// <summary>
/// Runs the new core in <c>whatsapp_bridge.dll</c> (plan-09 stages C1 to C3). Calls become tasks through
/// <see cref="BridgeRequests"/>; their JSON is decoded on the thread pool (ARCH-THREAD-01). The
/// core's events come on the bridge's event stream, so this class is the stream's sink while the
/// preview is on (the old provider isn't made then).
/// </summary>
public sealed partial class EngineClient : IEngineClient, IBridgeEventSink, IDisposable
{
    private static ILogger? s_nativeLogger;

    private readonly ILogger<EngineClient>? _logger;
    private readonly Lock _lock = new();
    private EngineHandle? _handle;
    private EngineStatus _status = EngineStatus.Starting;
    private long _latestRev = -1;
    private int _batchesRejected;

    public EngineClient(ILogger<EngineClient>? logger = null)
    {
        _logger = logger;
    }

    public EngineStatus Status { get { lock (_lock) return _status; } }

    public event EventHandler<EngineStatus>? StatusChanged;
    public event EventHandler<long>? RevisionChanged;
    public event EventHandler<DownloadProgress>? DownloadProgressed;
    public event EventHandler<IReadOnlyList<ChatTyping>>? TypingChanged;
    public event EventHandler<IReadOnlyList<IncomingMessage>>? MessagesArrived;
    public event EventHandler<IReadOnlyList<ChangeRefusal>>? ChangeRefused;

    public async Task StartAsync(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Open();
        // A new session: the last one's end doesn't apply to it.
        lock (_lock) _status = EngineStatus.Starting;
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_start(handle, folder, id), ct).ConfigureAwait(false);
        Check(result, "start");
    }

    public async Task<ChatPage> ReadChatsAsync(ChatFolder folder, ChatPlace? after, int count, CancellationToken ct = default)
    {
        var handle = Handle();
        var place = after ?? default;
        var result = await BridgeRequests.StartAsync(
            id => EngineNative.pe_chat_page(handle, (int)folder, after is null ? 0 : 1, place.PinnedTsMs, place.LastTsMs, place.Id, count, id),
            ct).ConfigureAwait(false);
        return EngineJson.ReadPage(Payload(result, "chat page"));
    }

    public async Task<ChatRow?> ReadChatAsync(long id, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(request => EngineNative.pe_chat(handle, id, request), ct).ConfigureAwait(false);
        var page = EngineJson.ReadPage(Payload(result, "chat"));
        return page.Chats.Count == 1 ? page.Chats[0] : null;
    }

    public async Task<ChatChanges> ReadChangesAsync(long rev, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_changes(handle, rev, id), ct).ConfigureAwait(false);
        return EngineJson.ReadChanges(Payload(result, "changes"));
    }

    public async Task<UnreadCounts> ReadUnreadAsync(CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_unread(handle, id), ct).ConfigureAwait(false);
        return EngineJson.ReadUnread(Payload(result, "unread"));
    }

    public async Task<StillSending> ReadSendingAsync(CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_sending(handle, id), ct).ConfigureAwait(false);
        return EngineJson.ReadSending(Payload(result, "sending"));
    }

    public async Task<ChatOpening?> OpenChatAsync(long chat, int count, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_open_chat(handle, chat, count, id), ct).ConfigureAwait(false);
        Check(result, "open chat");
        return EngineJson.ReadOpening(result.Payload ?? string.Empty);
    }

    public async Task<MessagePage> ReadMessagesAsync(long chat, MessagePart part, MessagePlace place, int count, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(
            id => EngineNative.pe_message_page(handle, chat, (int)part, place.TsMs, place.Id, count, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMessagePage(Payload(result, "message page"));
    }

    public async Task<MessageChanges> ReadMessageChangesAsync(long chat, MessagePlace from, long rev, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(
            id => EngineNative.pe_message_changes(handle, chat, from.TsMs, from.Id, rev, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMessageChanges(Payload(result, "message changes"));
    }

    public async Task<byte[]?> ReadThumbnailAsync(long message, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_thumbnail(handle, message, id), ct).ConfigureAwait(false);
        return EngineJson.ReadThumbnail(Payload(result, "thumbnail"));
    }

    public async Task<bool> MarkReadAsync(long chat, MessagePlace upTo, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(
            id => EngineNative.pe_mark_read(handle, chat, upTo.TsMs, upTo.Id, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMarked(Payload(result, "mark read"));
    }

    public async Task<bool> MarkPlayedAsync(long message, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_mark_played(handle, message, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMarked(Payload(result, "mark played"));
    }

    public async Task<string> DownloadAsync(long message, string folder, bool again = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_download(handle, message, folder, again ? 1 : 0, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDownloaded(Payload(result, "download"));
    }

    public async Task<string> PreviewAsync(long message, string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_preview(handle, message, folder, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDownloaded(Payload(result, "preview"));
    }

    public async Task<string?> PictureAsync(long chat, string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_picture(handle, chat, folder, id), ct).ConfigureAwait(false);
        return EngineJson.ReadPicture(Payload(result, "picture"));
    }

    public async Task<PersonPhoto> PersonPhotoAsync(string jid, string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(jid);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_person_picture(handle, jid, folder, id), ct).ConfigureAwait(false);
        return EngineJson.ReadPersonPhoto(Payload(result, "person photo"));
    }

    public async Task<MessageInfo?> MessageInfoAsync(long message, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_message_info(handle, message, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMessageInfo(Payload(result, "message info"));
    }

    public async Task<ChatMedia> ChatMediaAsync(long chat, CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_chat_media(handle, chat, id), ct).ConfigureAwait(false);
        return EngineJson.ReadChatMedia(Payload(result, "chat media"));
    }

    public async Task<ChatMedia> FreeChatMediaAsync(long chat, string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_free_chat_media(handle, chat, folder, id), ct).ConfigureAwait(false);
        return EngineJson.ReadChatMedia(Payload(result, "free chat media"));
    }

    public async Task<bool> FrameKeptAsync(long message, long bytes, string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_frame_kept(handle, message, bytes, folder, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMarked(Payload(result, "frame kept"));
    }

    public async Task<long> SendTextAsync(long chat, string text, long quoted = 0, SentLink? link = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentOutOfRangeException.ThrowIfNegative(quoted);
        var handle = Handle();
        var linkJson = link is null ? null : EngineJson.WriteSentLink(link);
        var (small, large) = (link?.Thumbnail, link?.Picture);
        var result = await BridgeRequests.StartAsync(id => SendText(handle, chat, text, quoted, linkJson, small, large, id), ct).ConfigureAwait(false);
        return result.Status switch
        {
            BridgeStatus.Remote => throw new EngineException(EngineError.CantWrite, "send"),
            BridgeStatus.TooLarge => throw new EngineException(EngineError.TooLong, "send"),
            _ => EngineJson.ReadSent(Payload(result, "send")),
        };
    }

    /// <summary>The bridge copies the pictures before it returns, so they are pinned only for the call.</summary>
    private static unsafe int SendText(EngineHandle handle, long chat, string text, long quoted, string? link, byte[]? small, byte[]? large, ulong id)
    {
        fixed (byte* smallBytes = small)
        fixed (byte* largeBytes = large)
        {
            return EngineNative.pe_send_text(handle, chat, text, quoted, link, smallBytes, (nuint)(small?.Length ?? 0),
                largeBytes, (nuint)(large?.Length ?? 0), id);
        }
    }

    public void SetPresent(bool present, long chat)
    {
        if (TryHandle() is not { } handle) return;
        try
        {
            EngineNative.pe_present(handle, present ? 1 : 0, Math.Max(chat, 0));
        }
        catch (ObjectDisposedException)
        {
            // Shut down meanwhile.
        }
    }

    public void SetTyping(long chat, bool typing)
    {
        if (chat <= 0 || TryHandle() is not { } handle) return;
        try
        {
            EngineNative.pe_typing(handle, chat, typing ? 1 : 0);
        }
        catch (ObjectDisposedException)
        {
            // Shut down meanwhile.
        }
    }

    private EngineHandle? TryHandle()
    {
        lock (_lock) return _handle;
    }

    public async Task<bool> UnsentAsync(long message, bool again, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_unsent(handle, message, again ? 1 : 0, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMarked(Payload(result, again ? "try again" : "delete unsent"));
    }

    public async Task SaveDraftAsync(long chat, string text, long quoted = 0, bool leaving = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(quoted);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_save_draft(handle, chat, text, quoted, leaving ? 1 : 0, id), ct).ConfigureAwait(false);
        if (result.Status == BridgeStatus.TooLarge) throw new EngineException(EngineError.TooLong, "draft");
        Check(result, "draft");
    }

    public async Task<bool> ReactAsync(long message, string emoji, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        ArgumentNullException.ThrowIfNull(emoji);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_react(handle, message, emoji, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "react"));
    }

    public async Task<bool> ReactAlbumAsync(long item, string emoji, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(item);
        ArgumentNullException.ThrowIfNull(emoji);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_react_album(handle, item, emoji, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "react"));
    }

    public async Task<EditResult> EditAsync(long message, string text, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        ArgumentNullException.ThrowIfNull(text);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_edit(handle, message, text, id), ct).ConfigureAwait(false);
        if (result.Status == BridgeStatus.TooLarge) throw new EngineException(EngineError.TooLong, "edit");
        return EngineJson.ReadEdited(Payload(result, "edit"));
    }

    public async Task<bool> DeleteAsync(long message, DeleteScope scope, long undoMs = 0, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_delete(handle, message, (int)scope, Math.Max(undoMs, 0), id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "delete"));
    }

    public async Task<bool> UndoDeleteAsync(long message, bool undo, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_undo_delete(handle, message, undo ? 1 : 0, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "undo delete"));
    }

    public async Task<bool> MuteAsync(long chat, long untilMs, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentOutOfRangeException.ThrowIfLessThan(untilMs, -1);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_mute(handle, chat, untilMs, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "mute"));
    }

    public async Task<bool> StarAsync(long message, bool starred, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_star(handle, message, starred ? 1 : 0, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "star"));
    }

    public async Task<bool> KeepAsync(long message, bool kept, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_keep(handle, message, kept ? 1 : 0, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "keep"));
    }

    public async Task<bool> PinAsync(long message, long durationS, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_pin(handle, message, durationS, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "pin"));
    }

    public async Task<bool> PinAlbumAsync(long item, long durationS, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(item);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_pin_album(handle, item, durationS, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "pin"));
    }

    public async Task<bool> UnpinAsync(long message, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_unpin(handle, message, id), ct).ConfigureAwait(false);
        return EngineJson.ReadDone(Payload(result, "unpin"));
    }

    public bool CancelDownload(long message)
    {
        EngineHandle? handle;
        lock (_lock) handle = _handle;
        if (handle is null) return false;
        try
        {
            return EngineNative.pe_cancel_download(handle, message) == (int)BridgeStatus.Ok;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public void ReconnectNow()
    {
        EngineHandle? handle;
        lock (_lock) handle = _handle;
        if (handle is null) return;
        try
        {
            EngineNative.pe_reconnect_now(handle);
        }
        catch (ObjectDisposedException)
        {
            // Shut down meanwhile.
        }
    }

    public void NetworkChanged(bool hasNetwork)
    {
        EngineHandle? handle;
        lock (_lock) handle = _handle;
        if (handle is null) return;
        try
        {
            EngineNative.pe_network(handle, hasNetwork ? 1 : 0);
        }
        catch (ObjectDisposedException)
        {
            // Shut down meanwhile.
        }
    }

    public async Task ShutDownAsync()
    {
        EngineHandle? handle;
        lock (_lock) handle = _handle;
        if (handle is null) return;
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_shut_down(handle, id)).ConfigureAwait(false);
        if (!result.IsSuccess) _logger?.LogWarning("The new core's shut-down answered {Status}.", result.Status);
    }

    public async Task ForgetAsync(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Open();
        // It deletes a few files on the calling thread: not the UI thread.
        var result = await Task.Run(() => BridgeRequests.StartAsync(id => EngineNative.pe_forget(handle, folder, id))).ConfigureAwait(false);
        Check(result, "forget");
        lock (_lock) _latestRev = -1;
    }

    public void Dispose()
    {
        EngineHandle? handle;
        lock (_lock)
        {
            handle = _handle;
            _handle = null;
        }
        handle?.Dispose();
    }

    void IBridgeEventSink.OnBatch(ReadOnlySpan<byte> batch)
    {
        // On the bridge's thread: copy and return (ARCH-FFI-09).
        var copy = batch.ToArray();
        ThreadPool.UnsafeQueueUserWorkItem(static state => state.client.Dispatch(state.copy), (client: this, copy), preferLocal: false);
    }

    void IBridgeEventSink.OnBatchRejected(nuint length)
    {
        Interlocked.Increment(ref _batchesRejected);
        _logger?.LogWarning("The bridge sent an event batch over the limit ({Bytes} bytes).", length);
    }

    private void Dispatch(byte[] batch)
    {
        try
        {
            foreach (var engineEvent in EngineJson.ReadEvents(batch))
            {
                switch (engineEvent)
                {
                    case EngineEvent.StatusChanged changed:
                        lock (_lock) _status = changed.Status;
                        _logger?.LogInformation("New core: {Status}", changed.Status);
                        StatusChanged?.Invoke(this, changed.Status);
                        break;
                    case EngineEvent.Revision revision:
                        bool newer;
                        lock (_lock)
                        {
                            newer = revision.Rev > _latestRev;
                            if (newer) _latestRev = revision.Rev;
                        }
                        if (newer) RevisionChanged?.Invoke(this, revision.Rev);
                        break;
                    case EngineEvent.Download download:
                        DownloadProgressed?.Invoke(this, download.Progress);
                        break;
                    case EngineEvent.Upload upload:
                        UploadProgressed?.Invoke(this, upload.Progress);
                        break;
                    case EngineEvent.Typing typing:
                        TypingChanged?.Invoke(this, typing.Chats);
                        break;
                    case EngineEvent.Incoming incoming:
                        MessagesArrived?.Invoke(this, incoming.Messages);
                        break;
                    case EngineEvent.Refused refused:
                        _logger?.LogInformation("WhatsApp refused {Count} changes: {Kinds}", refused.Changes.Count,
                            string.Join(",", refused.Changes.Select(change => change.Kind)));
                        ChangeRefused?.Invoke(this, refused.Changes);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "An event of the new core failed.");
        }
    }

    /// <summary>The engine, made with its threads and the event stream the first time.</summary>
    private EngineHandle Open()
    {
        lock (_lock)
        {
            if (_handle is { IsInvalid: false, IsClosed: false }) return _handle;

            if (CheckBridge() is { } problem)
            {
                _logger?.LogError("The new core can't run: {Problem}", problem);
                throw new EngineException(EngineError.BridgeMissing, problem);
            }

            BridgeRequests.EnsureRegistered();
            BridgeEvents.Register(this);
            RegisterNativeLog(_logger);
            var handle = EngineNative.pe_create();
            if (handle.IsInvalid)
            {
                handle.Dispose();
                throw new EngineException(EngineError.Other, "no threads");
            }
            _handle = handle;
            return handle;
        }
    }

    private EngineHandle Handle()
    {
        lock (_lock) return _handle ?? throw new EngineException(EngineError.NotStarted);
    }

    /// <summary>Both ABI versions, or why the bridge can't be used (ARCH-FFI-13).</summary>
    private static string? CheckBridge()
    {
        if (WhatsAppNative.CheckAbiVersion() is { } problem) return problem;
        try
        {
            var version = EngineNative.pe_abi_version();
            return version == EngineNative.ExpectedAbiVersion
                ? null
                : $"the bridge's new core has version {version}, this People needs {EngineNative.ExpectedAbiVersion}. Rebuild the bridge with build_rust.bat.";
        }
        catch (EntryPointNotFoundException)
        {
            return "the bridge was built without the new core. Rebuild it with build_rust.bat.";
        }
    }

    private static void Check(BridgeResult result, string what)
    {
        if (!result.IsSuccess) throw Failure(result.Status, what);
    }

    private static string Payload(BridgeResult result, string what)
    {
        Check(result, what);
        return result.Payload ?? throw new EngineException(EngineError.InvalidResponse, what);
    }

    private static EngineException Failure(BridgeStatus status, string what) => new(
        status switch
        {
            BridgeStatus.NoClient => EngineError.NotStarted,
            BridgeStatus.Busy => EngineError.Busy,
            BridgeStatus.KeyLost => EngineError.KeyLost,
            BridgeStatus.TooNew => EngineError.TooNew,
            BridgeStatus.Io => EngineError.Io,
            BridgeStatus.InvalidResponse => EngineError.InvalidResponse,
            BridgeStatus.NotFound => EngineError.Gone,
            BridgeStatus.Timeout => EngineError.NoAnswer,
            BridgeStatus.Remote => EngineError.Unreadable,
            BridgeStatus.Network or BridgeStatus.NotConnected => EngineError.Network,
            BridgeStatus.Cancelled => EngineError.Cancelled,
            _ => EngineError.Other,
        },
        $"{what}: {status}");

    private static unsafe void RegisterNativeLog(ILogger? logger)
    {
        if (logger is null || s_nativeLogger is not null) return;
        s_nativeLogger = logger;
        try
        {
            WhatsAppNative.wa_register_log_callback(&OnNativeLog);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The bridge's log callback couldn't be registered.");
        }
    }

    /// <summary>The bridge's own lines: kinds and numbers only (SEC-LOG-01).</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeLog(int level, IntPtr message)
    {
        try
        {
            if (message == IntPtr.Zero || s_nativeLogger is not { } logger) return;
            var text = Marshal.PtrToStringUTF8(message);
            if (string.IsNullOrEmpty(text)) return;
            var logLevel = level is >= (int)LogLevel.Trace and <= (int)LogLevel.Critical ? (LogLevel)level : LogLevel.Information;
            logger.Log(logLevel, "Bridge: {Detail}", text);
        }
        catch
        {
            // Nothing else is safe on a Rust thread.
        }
    }
}
