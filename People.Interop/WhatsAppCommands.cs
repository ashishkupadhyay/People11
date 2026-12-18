using People.Core.Models;

namespace People.Interop;

/// <summary>
/// Task-returning wrappers for the bridge's asynchronous commands (plan-02 stage 1; ARCH-FFI-11).
/// None of them blocks the caller: the export only checks its arguments and starts the work.
/// </summary>
/// <remarks>
/// A disposed or invalid <see cref="WhatsAppClientHandle"/> gives <see cref="BridgeStatus.NoClient"/>
/// or <see cref="BridgeStatus.InvalidArgument"/> instead of an exception.
/// </remarks>
public static class WhatsAppCommands
{
    /// <summary>
    /// Sends a text message under <paramref name="messageId"/>, the ID the app committed it with
    /// (<see langword="null"/> makes a new one). On success the payload is the message ID, and the
    /// message was written to WhatsApp, not yet accepted: the server's ack arrives later as a
    /// message event, Sent with WhatsApp's time or Failed (plan-02 stage 2c, REL-SEND-02).
    /// Sending an ID again is safe: one still waiting for its ack is not written twice, and one
    /// already confirmed gets its message event again.
    /// </summary>
    public static Task<BridgeResult> SendMessageAsync(
        WhatsAppClientHandle client, string chatId, string text,
        string? quotedId, string? quotedText, string? quotedSender, string? messageId,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_send_message(client, id, chatId, text, quotedId, quotedText, quotedSender, messageId), ct);

    /// <summary>
    /// Uploads and sends a file: <paramref name="mediaType"/> 0 image, 1 video, 2 audio, anything
    /// else a document. The ID and the result work as for <see cref="SendMessageAsync"/>; sending
    /// an ID again after a dropped connection writes the same message without uploading it again.
    /// A photo or video can carry <paramref name="details"/> (plan-02 part 2e, ABI 8): its preview,
    /// size and length, so the other side shows them before downloading. The bridge checks each
    /// one and sends without any that fail; they never stop the send.
    /// </summary>
    public static Task<BridgeResult> SendMediaAsync(
        WhatsAppClientHandle client, string chatId, string filePath, int mediaType,
        string? caption, string? fileName, string? messageId,
        MediaSendDetails? details = null,
        CancellationToken ct = default)
    {
        var thumbnail = details?.Thumbnail is { Length: > 0 } t ? t : null;
        uint width = (uint)Math.Max(0, details?.Width ?? 0);
        uint height = (uint)Math.Max(0, details?.Height ?? 0);
        uint seconds = (uint)Math.Max(0, details?.Seconds ?? 0);
        return BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_send_media(
                client, id, chatId, filePath, mediaType, caption, fileName, messageId,
                thumbnail, (nuint)(thumbnail?.Length ?? 0), width, height, seconds), ct);
    }

    /// <summary>
    /// Reads WhatsApp's size limits per media type (UX-CHAT-33). The payload is JSON
    /// <c>{ "image", "video", "audio", "document" }</c> in bytes: the server's values once they have
    /// arrived, the bridge's fallbacks before that.
    /// </summary>
    public static Task<BridgeResult> GetMediaLimitsAsync(
        WhatsAppClientHandle client,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_get_media_limits(client, id), ct);

    /// <summary>
    /// Gets the client ready for the app to exit (ABI 9): disconnects from WhatsApp, finishes the
    /// messages being handled, writes the bridge's cache file and delivers its last events.
    /// <see cref="BridgeStatus.Timeout"/> means a step ran out of time; the others were still done.
    /// Dispose the client next: it can't connect again. Not for sign-out, which deletes that file.
    /// </summary>
    public static Task<BridgeResult> PrepareQuitAsync(WhatsAppClientHandle client)
        => BridgeRequests.StartAsync(id => WhatsAppNative.wa_prepare_quit(client, id));

    /// <summary>Sends a reaction; an empty <paramref name="emoji"/> removes the user's reaction.</summary>
    public static Task<BridgeResult> SendReactionAsync(
        WhatsAppClientHandle client, string chatId, string messageId, string? senderId, bool fromMe, string emoji,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_send_reaction(client, id, chatId, messageId, senderId, fromMe ? 1 : 0, emoji), ct);

    /// <summary>Downloads a received attachment. On success the payload is the path written.</summary>
    public static Task<BridgeResult> DownloadMediaAsync(
        WhatsAppClientHandle client, string? chatId, string messageId, string outputPath,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_download_media(client, id, chatId, messageId, outputPath), ct);

    /// <summary>Deletes one of the user's own messages for everyone.</summary>
    public static Task<BridgeResult> RevokeMessageAsync(
        WhatsAppClientHandle client, string chatId, string messageId,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_revoke_message(client, id, chatId, messageId), ct);

    /// <summary>Deletes a message on this device and syncs that to the user's other devices.</summary>
    public static Task<BridgeResult> DeleteMessageForMeAsync(
        WhatsAppClientHandle client, string chatId, string messageId, bool fromMe, long timestampMs,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_delete_message_for_me(client, id, chatId, messageId, fromMe, timestampMs), ct);

    /// <summary>
    /// Looks up a profile picture URL (<c>"self"</c> for the signed-in user). Fails with
    /// <see cref="BridgeStatus.NotFound"/> when there is none and <see cref="BridgeStatus.RateLimited"/>
    /// while WhatsApp is throttling lookups.
    /// </summary>
    public static Task<BridgeResult> GetProfilePictureAsync(
        WhatsAppClientHandle client, string jid, bool preview,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_get_profile_picture(client, id, jid, preview), ct);

    /// <summary>
    /// Looks up preview pictures for a JSON array of group JIDs. The payload is a JSON array of
    /// <c>{ "chatId", "url" }</c> objects.
    /// </summary>
    public static Task<BridgeResult> GetGroupProfilePicturesAsync(
        WhatsAppClientHandle client, string jidsJson,
        CancellationToken ct = default)
        => BridgeRequests.StartAsync(
            id => WhatsAppNative.wa_get_group_profile_pictures(client, id, jidsJson), ct);
}
