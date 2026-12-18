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

    /// <summary>
    /// Closes the provider before the app exits: disconnects from the network and finishes saving
    /// what it has received. It can't be used again afterwards. Never throws, and every step has a
    /// time limit. Calling it again returns the same task.
    /// </summary>
    Task ShutdownAsync();
    
    Task<IReadOnlyList<Chat>> GetChatsAsync(int offset = 0, int limit = 50, CancellationToken ct = default);
    Task<IReadOnlyList<Message>> GetMessagesAsync(string chatId, int offset = 0, int limit = 50, CancellationToken ct = default);
    Task<IReadOnlyList<Message>> GetOlderMessagesAsync(string chatId, int count = 25, DateTimeOffset? beforeTimestamp = null, string? anchorMessageId = null, bool anchorFromMe = false, CancellationToken ct = default);
    
    /// <summary>
    /// A new ID in the network's own format for a message about to be sent. The caller shows the
    /// message under this ID and passes it to <see cref="SendMessageAsync"/>, which commits it
    /// before sending and keeps it on every retry, so the message never changes ID (REL-SEND-01).
    /// </summary>
    string CreateMessageId();

    /// <summary>
    /// Commits <paramref name="content"/> as a message under <paramref name="clientMessageId"/>
    /// (a new ID when <see langword="null"/>) and sends it. The returned message is
    /// <see cref="MessageStatus.Sending"/> until the network confirms it; the confirmation, with the
    /// network's time, arrives later through <see cref="MessageReceived"/> (REL-SEND-02,
    /// REL-TIME-01). It is <see cref="MessageStatus.Failed"/> when it can't be sent at all.
    /// </summary>
    Task<Message> SendMessageAsync(string chatId, MessageContent content, string? clientMessageId = null, CancellationToken ct = default);

    /// <summary>
    /// Sends a failed message of the user's again, under the same ID (UX-CHAT-29). Returns
    /// <see langword="false"/> when the message isn't a failed outgoing message.
    /// </summary>
    Task<bool> RetryMessageAsync(string chatId, string messageId, CancellationToken ct = default);
    Task MarkAsReadAsync(string chatId, string messageId, CancellationToken ct = default);
    /// <summary>
    /// Downloads a received file. On failure the result says whether another try can work, or the
    /// file is gone for good (UX-CHAT-34, plan-02 stage 2d).
    /// </summary>
    Task<MediaDownloadResult> DownloadMediaAsync(string chatId, string messageId, string? fileName = null, CancellationToken ct = default);

    /// <summary>
    /// A download failure this session already knows another try would repeat: the file is
    /// gone, or the copy the phone sent again can't be opened (UX-CHAT-34). The caller says so
    /// at once instead of starting a download. <see cref="MediaDownloadFailure.None"/> when there
    /// is none, or the network keeps no such memory.
    /// </summary>
    MediaDownloadFailure KnownDownloadFailure(string messageId);
    Task<bool> SendReactionAsync(string chatId, string messageId, string emoji, CancellationToken ct = default);
    Task<bool> DeleteMessageAsync(string chatId, string messageId, bool forEveryone = false, CancellationToken ct = default);

    /// <summary>The network's attachment size limits, checked when a file is attached (UX-CHAT-33).</summary>
    Task<MediaSizeLimits> GetMediaSizeLimitsAsync(CancellationToken ct = default);
}
