using People.Core.Engine;

namespace People.Interop.Engine;

/// <summary>Sending files (plan-09 D4b): <c>engine/ffi/media_sending.rs</c>.</summary>
public sealed partial class EngineClient
{
    public event EventHandler<UploadProgress>? UploadProgressed;

    public async Task<long> SendMediaAsync(long chat, OutgoingFile file, string folder, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrEmpty(file.Path);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var options = EngineJson.WriteSendOptions(file);
        var thumbnail = file.Thumbnail;
        var result = await BridgeRequests.StartAsync(id => SendMedia(handle, chat, file.Path, folder, options, thumbnail, id), ct).ConfigureAwait(false);
        return result.Status switch
        {
            BridgeStatus.Remote => throw new EngineException(EngineError.CantWrite, "send file"),
            BridgeStatus.TooLarge => throw new EngineException(EngineError.TooLarge, "send file"),
            BridgeStatus.Unclean => throw new EngineException(EngineError.Unclean, "send file"),
            _ => EngineJson.ReadSent(Payload(result, "send file")),
        };
    }

    /// <summary>The bridge copies the small picture before it returns, so it is pinned only for the call.</summary>
    private static unsafe int SendMedia(EngineHandle handle, long chat, string path, string folder, string options, byte[]? thumbnail, ulong id)
    {
        fixed (byte* bytes = thumbnail)
        {
            return EngineNative.pe_send_media(handle, chat, path, folder, options, bytes, (nuint)(thumbnail?.Length ?? 0), id);
        }
    }

    public async Task<long> StartMediaAsync(long chat, OutgoingFile file, string folder, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrEmpty(file.Path);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var options = EngineJson.WriteSendOptions(file with { Hd = null });
        var thumbnail = file.Thumbnail;
        var result = await BridgeRequests.StartAsync(id => StartMedia(handle, chat, file.Path, folder, options, thumbnail, id), ct).ConfigureAwait(false);
        return result.Status switch
        {
            BridgeStatus.Remote => throw new EngineException(EngineError.CantWrite, "start file"),
            _ => EngineJson.ReadSent(Payload(result, "start file")),
        };
    }

    private static unsafe int StartMedia(EngineHandle handle, long chat, string path, string folder, string options, byte[]? thumbnail, ulong id)
    {
        fixed (byte* bytes = thumbnail)
        {
            return EngineNative.pe_start_media(handle, chat, path, folder, options, bytes, (nuint)(thumbnail?.Length ?? 0), id);
        }
    }

    public async Task<bool> MediaReadyAsync(long message, OutgoingFile file, string folder, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrEmpty(file.Path);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var options = EngineJson.WriteSendOptions(file);
        var thumbnail = file.Thumbnail;
        var result = await BridgeRequests.StartAsync(id => MediaReady(handle, message, file.Path, folder, options, thumbnail, id), ct).ConfigureAwait(false);
        return result.Status switch
        {
            BridgeStatus.TooLarge => throw new EngineException(EngineError.TooLarge, "file ready"),
            BridgeStatus.Unclean => throw new EngineException(EngineError.Unclean, "file ready"),
            _ => EngineJson.ReadStored(Payload(result, "file ready")),
        };
    }

    private static unsafe int MediaReady(EngineHandle handle, long message, string path, string folder, string options, byte[]? thumbnail, ulong id)
    {
        fixed (byte* bytes = thumbnail)
        {
            return EngineNative.pe_media_ready(handle, message, path, folder, options, bytes, (nuint)(thumbnail?.Length ?? 0), id);
        }
    }

    public async Task<bool> HdReadyAsync(long message, HdCopy hd, string folder, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        ArgumentNullException.ThrowIfNull(hd);
        ArgumentException.ThrowIfNullOrEmpty(hd.Path);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_hd_ready(handle, message, hd.Path, folder, hd.Width, hd.Height, id), ct).ConfigureAwait(false);
        if (result.Status == BridgeStatus.Unclean) throw new EngineException(EngineError.Unclean, "HD copy ready");
        return EngineJson.ReadStored(Payload(result, "HD copy ready"));
    }

    public Task<WhereTaken> WhereTakenAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Task.Run(() =>
        {
            var status = (BridgeStatus)EngineNative.pe_where_taken(path, out var found);
            return status switch
            {
                BridgeStatus.Ok => found == 1 ? WhereTaken.Removable : WhereTaken.Nowhere,
                BridgeStatus.Unclean => WhereTaken.Unknown,
                _ => throw Failure(status, "where taken"),
            };
        }, ct);
    }

    public async Task<string> NewAlbumAsync(long chat, int images, int videos, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_new_album(handle, chat, images, videos, id), ct).ConfigureAwait(false);
        if (result.Status == BridgeStatus.Remote) throw new EngineException(EngineError.CantWrite, "album");
        return EngineJson.ReadAlbum(Payload(result, "album"));
    }

    public async Task<bool?> CancelUploadAsync(long message, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_cancel_upload(handle, message, id), ct).ConfigureAwait(false);
        return EngineJson.ReadStopped(Payload(result, "cancel upload"));
    }

    public async Task<MediaLimits> MediaLimitsAsync(CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_media_limits(handle, id), ct).ConfigureAwait(false);
        return EngineJson.ReadLimits(Payload(result, "media limits"));
    }
}
