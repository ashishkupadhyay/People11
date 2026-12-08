using People.Core.Models;

namespace People.Core.Interfaces;

public interface IMessagingProvider : IDisposable
{
    string PlatformId { get; }
    string DisplayName { get; }
    ConnectionState ConnectionState { get; }
    
    event EventHandler<ConnectionStateChangedEventArgs>? ConnectionStateChanged;
    event EventHandler<MessageReceivedEventArgs>? MessageReceived;
    event EventHandler<ChatUpdatedEventArgs>? ChatUpdated;

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync();
    
    Task<IReadOnlyList<Chat>> GetChatsAsync(int offset = 0, int limit = 50, CancellationToken ct = default);
    Task<IReadOnlyList<Message>> GetMessagesAsync(string chatId, int offset = 0, int limit = 50, CancellationToken ct = default);
    Task<IReadOnlyList<Message>> GetOlderMessagesAsync(string chatId, int count = 25, DateTimeOffset? beforeTimestamp = null, string? anchorMessageId = null, bool anchorFromMe = false, CancellationToken ct = default);
    
    Task<Message> SendMessageAsync(string chatId, MessageContent content, string? clientMessageId = null, CancellationToken ct = default);
    Task MarkAsReadAsync(string chatId, string messageId, CancellationToken ct = default);
    Task<string?> DownloadMediaAsync(string chatId, string messageId, string? fileName = null, CancellationToken ct = default);
    Task<bool> SendReactionAsync(string chatId, string messageId, string emoji, CancellationToken ct = default);
    Task<bool> DeleteMessageAsync(string chatId, string messageId, bool forEveryone = false, CancellationToken ct = default);

    /// <summary>The network's attachment size limits, checked when a file is attached (UX-CHAT-33).</summary>
    Task<MediaSizeLimits> GetMediaSizeLimitsAsync(CancellationToken ct = default);
}
