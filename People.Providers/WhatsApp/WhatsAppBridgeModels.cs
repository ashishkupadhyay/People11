using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using People.Core.Models;

namespace People.Providers.WhatsApp;

// Shapes of the JSON the bridge sends, read with source-generated System.Text.Json (no
// reflection, trim-safe). Property names match the bridge's camelCase fields.

internal sealed class NativePictureItemDto
{
    public string? ChatId { get; set; }
    public string? Url { get; set; }
}

internal sealed class NativeContactDto
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? PhoneNumber { get; set; }
    public string? PlatformId { get; set; }
}

internal sealed class NativeChatDto
{
    public string? Id { get; set; }
    public string? PlatformId { get; set; }
    public string? Title { get; set; }
    public bool IsGroup { get; set; }
    public int UnreadCount { get; set; }
    public long LastMessageTimestamp { get; set; }
    public NativeMessageDto? LastMessage { get; set; }
    public string? PictureUrl { get; set; }
}

internal sealed class NativeMessageDto
{
    public string? Id { get; set; }
    public string? ChatId { get; set; }
    public string? SenderId { get; set; }
    public string? SenderName { get; set; }
    public bool IsOutgoing { get; set; }
    public string? Text { get; set; }
    public string? MediaType { get; set; }
    public string? QuotedText { get; set; }
    public string? QuotedSender { get; set; }
    public string? QuotedMessageId { get; set; }
    public string? QuotedParticipant { get; set; }
    public List<string>? Reactions { get; set; }
    public List<MessageReaction>? ReactionDetails { get; set; }
    public long Timestamp { get; set; }
    public int Status { get; set; }
    public string? MediaUrl { get; set; }
    public string? FileName { get; set; }
    public long? FileSize { get; set; }
    public string? MimeType { get; set; }
    public string? ThumbnailBase64 { get; set; }
    public string? Caption { get; set; }
    public int? DurationSeconds { get; set; }
    public bool IsEdited { get; set; }
    public bool IsRevoked { get; set; }
    /// <summary>The sender sent it in HD and its HD copy arrived (plan-02 part 2e, ABI 8).</summary>
    public bool IsHd { get; set; }
}

/// <summary>
/// One event from the bridge's event stream (plan-02 stage 2a). The <c>type</c> field picks the
/// subclass; an event type this build doesn't know decodes as a plain <see cref="BridgeEvent"/>
/// and is ignored, so a newer bridge can add events without breaking an older app.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", IgnoreUnrecognizedTypeDiscriminators = true)]
[JsonDerivedType(typeof(MessageBridgeEvent), "message")]
[JsonDerivedType(typeof(ChatsChangedBridgeEvent), "chatsChanged")]
[JsonDerivedType(typeof(SyncProgressBridgeEvent), "syncProgress")]
[JsonDerivedType(typeof(ChatReadBridgeEvent), "chatRead")]
[JsonDerivedType(typeof(MessageDeletedBridgeEvent), "messageDeleted")]
[JsonDerivedType(typeof(HistoryChunkBridgeEvent), "historyChunk")]
[JsonDerivedType(typeof(ConnectionStateBridgeEvent), "connectionState")]
[JsonDerivedType(typeof(PictureUpdatedBridgeEvent), "pictureUpdated")]
[JsonDerivedType(typeof(DownloadProgressBridgeEvent), "downloadProgress")]
[JsonDerivedType(typeof(UploadProgressBridgeEvent), "uploadProgress")]
[JsonDerivedType(typeof(QrBridgeEvent), "qr")]
[JsonDerivedType(typeof(AuthenticatedBridgeEvent), "authenticated")]
[JsonDerivedType(typeof(ErrorBridgeEvent), "error")]
internal class BridgeEvent
{
}

/// <summary>A new or changed message. Kept as raw JSON for the message parser.</summary>
internal sealed class MessageBridgeEvent : BridgeEvent
{
    public JsonElement Message { get; set; }
}

/// <summary>
/// Chats that changed since the last event. A long change comes in parts: <see cref="More"/> is
/// true on all but the last. <see cref="Full"/> means the parts together are the whole list.
/// </summary>
internal sealed class ChatsChangedBridgeEvent : BridgeEvent
{
    public bool Full { get; set; }
    public bool More { get; set; }
    public List<NativeChatDto>? Chats { get; set; }
    public List<string>? Removed { get; set; }
}

internal sealed class SyncProgressBridgeEvent : BridgeEvent
{
    public int Percent { get; set; }
}

internal sealed class ChatReadBridgeEvent : BridgeEvent
{
    public string? ChatId { get; set; }
}

/// <summary>
/// The user deleted a message for themselves, on another device or here (ABI 10). It comes
/// whether or not the bridge still had the message.
/// </summary>
internal sealed class MessageDeletedBridgeEvent : BridgeEvent
{
    public string? ChatId { get; set; }
    public string? MessageId { get; set; }
}

internal sealed class HistoryChunkBridgeEvent : BridgeEvent
{
    public string? ChatId { get; set; }
}

internal sealed class ConnectionStateBridgeEvent : BridgeEvent
{
    public int State { get; set; }
}

internal sealed class PictureUpdatedBridgeEvent : BridgeEvent
{
    public string? ChatId { get; set; }
    public string? Url { get; set; }
}

internal sealed class DownloadProgressBridgeEvent : BridgeEvent
{
    public string? MessageId { get; set; }
    public long Written { get; set; }
    public long Total { get; set; }
}

/// <summary>
/// The upload of one of the user's media messages (plan-02 stage 2b, ABI 7). <see cref="Phase"/>
/// is "preparing" (an attempt started: waiting for the upload slot or encrypting), "uploading"
/// (<see cref="Done"/> of <see cref="Total"/> bytes sent), "uploaded" (the server has the file)
/// or "stopped" (the attempt ended without it). The phases are never merged or dropped; byte
/// counts are, so only the latest one arrives.
/// </summary>
internal sealed class UploadProgressBridgeEvent : BridgeEvent
{
    public string? MessageId { get; set; }
    public string? Phase { get; set; }
    public long Done { get; set; }
    public long Total { get; set; }
}

internal sealed class QrBridgeEvent : BridgeEvent
{
    public string? Code { get; set; }
}

internal sealed class AuthenticatedBridgeEvent : BridgeEvent
{
}

internal sealed class ErrorBridgeEvent : BridgeEvent
{
    public string? Message { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    MaxDepth = 32)]
[JsonSerializable(typeof(List<BridgeEvent>))]
[JsonSerializable(typeof(List<NativeChatDto>))]
[JsonSerializable(typeof(List<NativeMessageDto>))]
[JsonSerializable(typeof(List<NativeContactDto>))]
[JsonSerializable(typeof(List<NativePictureItemDto>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(MessageReaction))]
internal sealed partial class WhatsAppBridgeJsonContext : JsonSerializerContext
{
}
