using System;
using System.Threading;
using System.Threading.Tasks;
using People.Core.Models;

namespace People.Core.Interfaces;

public interface IWhatsAppProvider : IMessagingProvider
{
    bool IsAuthenticated { get; }
    bool IsClientReady { get; }
    event EventHandler<string>? QrCodeReceived;
    event EventHandler<int>? SyncProgressChanged;
    event EventHandler<string>? ChatMarkedRead;

    /// <summary>
    /// The user deleted a message for themselves, on another device or here (F-SYNC-07). Raised on
    /// a background thread, also for messages this PC never had.
    /// </summary>
    event EventHandler<(string ChatId, string MessageId)>? MessageDeleted;

    event EventHandler<string>? HistoryMessagesUpdated;
    event EventHandler<(string ChatId, string? PictureUrl)>? ChatPictureUpdated;
    event EventHandler<(string MessageId, long BytesReceived, long TotalBytes)>? MediaDownloadProgress;

    /// <summary>
    /// The upload of one of the user's media messages changed (plan-02 stage 2b, UX-CHAT-32).
    /// Raised on a background thread.
    /// </summary>
    event EventHandler<MediaUploadProgress>? MediaUploadProgressChanged;

    /// <summary>
    /// What the upload of <paramref name="messageId"/> is doing now, for a bubble that appears
    /// after the last <see cref="MediaUploadProgressChanged"/>.
    /// </summary>
    MediaUploadProgress GetMediaUploadProgress(string messageId);

    /// <summary>
    /// Stops sending a media message whose upload hasn't finished; it then shows "Not sent" with
    /// Retry. False when it's too late: the server has the file and the message goes.
    /// </summary>
    Task<bool> CancelMediaUploadAsync(string messageId);

    Task AuthenticateAsync(CancellationToken ct = default);
    Task SignOutAsync(CancellationToken ct = default);
    Task ReauthenticateAsync(CancellationToken ct = default);
    Task<System.Collections.Generic.IReadOnlyList<Contact>> GetContactsAsync(CancellationToken ct = default);
    System.Collections.Generic.IReadOnlyList<Chat> GetCachedChats();
    System.Collections.Generic.IReadOnlyList<Message> GetCachedMessages(string chatId, int limit = 30);
    System.Collections.Generic.IReadOnlyList<Message> GetMemoryCachedMessages(string chatId, int limit = 30);
    string? GetContactName(string chatId);
    string? GetPushName(string chatId);
    string? GetPhoneNumber(string chatId);
    string? TryGetCachedProfilePicture(string chatId);
    Task<string?> GetProfilePictureUrlAsync(string chatId, CancellationToken ct = default);
    Task RefreshMissingProfilePicturesAsync(System.Collections.Generic.IReadOnlyList<Chat> chats, CancellationToken ct = default);
    Task PrewarmTopMemoryCachesAsync(System.Collections.Generic.IReadOnlyList<Chat> chats, int count = 10, CancellationToken ct = default);
    (bool IsSyncing, int Progress) GetNativeSyncStatus();
    Task MarkChatAsReadAsync(string chatId, CancellationToken ct = default);
    void SubscribePresence(string chatId);
}
