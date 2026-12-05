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
    event EventHandler<string>? HistoryMessagesUpdated;
    event EventHandler<(string ChatId, string? PictureUrl)>? ChatPictureUpdated;
    event EventHandler<(string MessageId, long BytesReceived, long TotalBytes)>? MediaDownloadProgress;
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
    void ResolveParticipantsInfo(string chatId, System.Collections.Generic.IEnumerable<string> participantIds);
}
