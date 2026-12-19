using People.Core.Models;

namespace People.Core.Interfaces.Repositories;

public interface IChatRepository
{
    Task<Chat?> GetByIdAsync(string id);
    Task<IReadOnlyList<Chat>> GetAllAsync(int offset = 0, int limit = 50);
    Task<IReadOnlyList<Chat>> GetByPlatformAsync(string platformId, int offset = 0, int limit = 50);
    Task<Dictionary<string, string>> GetPictureUrlsByPlatformAsync(string platformId);
    Task SaveAsync(Chat chat);
    Task SaveManyAsync(IEnumerable<Chat> chats);
    Task DeleteAsync(string id);
}

public interface IMessageRepository
{
    Task<Message?> GetByIdAsync(string id);
    Task<IReadOnlyList<Message>> GetByChatIdAsync(string chatId, int offset = 0, int limit = 50);
    Task<IReadOnlyList<Message>> GetOlderMessagesBeforeAsync(string chatId, DateTimeOffset beforeTimestamp, int limit = 25, string? excludeMessageId = null);
    Task<IReadOnlyList<Message>> GetPendingOutgoingMessagesAsync(string platformId);
    Task HealPersistedLegacyMessagesAsync();
    /// <summary>
    /// The user's messages in a chat that WhatsApp hasn't confirmed: still sending, or failed.
    /// The chat view merges them into what the bridge returns, so a message sent offline, which
    /// only the store has, still shows, with Retry once it failed (REL-SEND-02, UX-CHAT-29).
    /// </summary>
    Task<IReadOnlyList<Message>> GetUnconfirmedOutgoingMessagesAsync(string platformId, string chatId);

    /// <summary>Which of these messages are stored as deleted for everyone (a deletion is final).</summary>
    Task<IReadOnlySet<string>> GetRevokedIdsAsync(IEnumerable<string> ids);

    Task SaveAsync(Message message);
    Task SaveManyAsync(IEnumerable<Message> messages);

    /// <summary>
    /// Sets a failed outgoing message back to Sending for the user's Retry (UX-CHAT-29). Returns
    /// false, changing nothing, when the message is missing, not outgoing or not failed. Saves
    /// never move a message back to Sending on their own (MessageStatusRules).
    /// </summary>
    Task<bool> MarkForRetryAsync(string id);

    Task DeleteAsync(string id);

    /// <summary>Deletes those of <paramref name="ids"/> that are stored. Returns how many were.</summary>
    Task<int> DeleteManyAsync(IReadOnlyCollection<string> ids);
}

public interface IContactRepository
{
    Task<Contact?> GetByIdAsync(string id);
    Task<IReadOnlyList<Contact>> GetAllAsync();
    Task SaveAsync(Contact contact);
    Task SaveManyAsync(IEnumerable<Contact> contacts);
    Task DeleteAsync(string id);
}
