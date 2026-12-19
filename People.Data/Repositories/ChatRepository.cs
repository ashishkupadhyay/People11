using Microsoft.EntityFrameworkCore;
using People.Core.Helpers;
using People.Core.Interfaces.Repositories;
using People.Core.Models;

namespace People.Data.Repositories;

public class ChatRepository : IChatRepository
{
    private readonly IDbContextFactory<PeopleDbContext> _contextFactory;
    private readonly DeletedMessages? _deletedMessages;

    public ChatRepository(IDbContextFactory<PeopleDbContext> contextFactory, DeletedMessages? deletedMessages = null)
    {
        _contextFactory = contextFactory;
        _deletedMessages = deletedMessages;
    }

    private bool WasDeleted(string id) => _deletedMessages?.Contains(id) == true;

    public async Task<Chat?> GetByIdAsync(string id)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var cleanId = id.StartsWith("wa_") ? id[3..] : id;
        var waId = "wa_" + cleanId;
        return await context.Chats
            .Include(c => c.Participants)
            .Include(c => c.LastMessage)
            .FirstOrDefaultAsync(c => c.Id == id || c.Id == cleanId || c.Id == waId);
    }

    public async Task<IReadOnlyList<Chat>> GetAllAsync(int offset = 0, int limit = 50)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Chats
            .Include(c => c.Participants)
            .Include(c => c.LastMessage)
            .OrderByDescending(c => c.LastMessageTime)
            .Skip(offset)
            .Take(limit)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Chat>> GetByPlatformAsync(string platformId, int offset = 0, int limit = 50)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Chats
            .Include(c => c.Participants)
            .Include(c => c.LastMessage)
            .Where(c => c.PlatformId == platformId)
            .OrderByDescending(c => c.LastMessageTime)
            .Skip(offset)
            .Take(limit)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<Dictionary<string, string>> GetPictureUrlsByPlatformAsync(string platformId)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Chats
            .AsNoTracking()
            .Where(c => c.PlatformId == platformId && !string.IsNullOrEmpty(c.PictureUrl))
            .Select(c => new { c.Id, PictureUrl = c.PictureUrl! })
            .ToDictionaryAsync(x => x.Id, x => x.PictureUrl);
    }

    public async Task SaveAsync(Chat chat)
    {
        await SaveManyAsync(new[] { chat });
    }

    public async Task SaveManyAsync(IEnumerable<Chat> chats)
    {
        var chatList = chats
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        if (chatList.Count == 0) return;

        try
        {
            await SaveManyOnceAsync(chatList);
        }
        catch (DbUpdateException ex) when (
            ex is DbUpdateConcurrencyException || IsDuplicateKey(ex) || MessageRepository.IsForeignKeyFailure(ex))
        {
            // Another writer stored one of these chats, or a last message stored below, after this
            // save looked them up: go round once more, now as updates. In the 2c retest of
            // 2026-12-11 the chat list's save of a chat raced the save of its new message, and the
            // chat's update was lost. Or a last message was deleted meanwhile (F-SYNC-07).
            await SaveManyOnceAsync(chatList);
        }
    }

    /// <summary>SQLite's primary key or unique constraint failure, as in MessageRepository.</summary>
    private static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 } sqlite
        && sqlite.SqliteExtendedErrorCode is 1555 or 2067;

    private async Task SaveManyOnceAsync(List<Chat> chatList)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var allIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lmById = new Dictionary<string, Message>(StringComparer.Ordinal);
        foreach (var c in chatList)
        {
            allIds.Add(c.Id);
            var clean = c.Id.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? c.Id[3..] : c.Id;
            allIds.Add(clean);
            allIds.Add("wa_" + clean);
            if (c.LastMessage != null && !string.IsNullOrWhiteSpace(c.LastMessage.Id) && !WasDeleted(c.LastMessage.Id))
            {
                lmById.TryAdd(c.LastMessage.Id, c.LastMessage);
            }
        }

        // Batch-query existing Chats WITHOUT Include(LastMessage) to avoid duplicate tracked Message instances
        var existingList = new List<Chat>();
        var idList = allIds.ToList();
        for (int i = 0; i < idList.Count; i += 400)
        {
            var chunk = idList.Skip(i).Take(400).ToList();
            var chunkChats = await context.Chats
                .Where(c => chunk.Contains(c.Id))
                .ToListAsync();
            existingList.AddRange(chunkChats);
        }

        var existingDict = new Dictionary<string, Chat>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in existingList)
        {
            existingDict[c.Id] = c;
            var clean = c.Id.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? c.Id[3..] : c.Id;
            existingDict.TryAdd(clean, c);
            existingDict.TryAdd("wa_" + clean, c);
        }

        // Batch-load existing LastMessages so Status/Edit/Revoke updates persist cleanly
        var existingMsgsById = new Dictionary<string, Message>(StringComparer.Ordinal);
        var lmIds = lmById.Keys.ToList();
        for (int i = 0; i < lmIds.Count; i += 400)
        {
            var chunk = lmIds.Skip(i).Take(400).ToList();
            var foundMsgs = await context.Messages
                .Where(m => chunk.Contains(m.Id))
                .ToListAsync();
            foreach (var m in foundMsgs)
            {
                existingMsgsById[m.Id] = m;
            }
        }

        var pendingLastMsgLinks = new List<(Chat TargetChat, string MessageId, Message? NewMessage)>();

        foreach (var chat in chatList)
        {
            // A preview the user deleted is neither stored nor linked again; the chat keeps the one
            // the delete moved it to.
            var incomingLm = chat.LastMessage is { } lm && WasDeleted(lm.Id) ? null : chat.LastMessage;

            if (incomingLm != null && !string.IsNullOrWhiteSpace(incomingLm.Id) &&
                existingMsgsById.TryGetValue(incomingLm.Id, out var existingDbMsg))
            {
                existingDbMsg.Status = People.Core.Helpers.MessageStatusRules.Merge(existingDbMsg.Status, incomingLm.Status);
                if (!incomingLm.IsOutgoing &&
                    People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existingDbMsg.SenderName, incomingLm.SenderName))
                {
                    existingDbMsg.SenderName = incomingLm.SenderName;
                }
                if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existingDbMsg.QuotedSender, incomingLm.QuotedSender))
                {
                    existingDbMsg.QuotedSender = incomingLm.QuotedSender;
                }
                if (incomingLm.IsEdited) existingDbMsg.IsEdited = true;
                if (incomingLm.IsRevoked)
                {
                    existingDbMsg.IsRevoked = true;
                    if (existingDbMsg.Content != null && incomingLm.Content != null)
                    {
                        existingDbMsg.Content.IsRevoked = true;
                        existingDbMsg.Content.Type = MessageContentType.Text;
                        existingDbMsg.Content.Text = incomingLm.Content.Text;
                    }
                }
            }

            if (existingDict.TryGetValue(chat.Id, out var existing))
            {
                existing.PlatformId = chat.PlatformId;
                if (chat.IsGroup)
                {
                    if (!string.IsNullOrWhiteSpace(chat.Title) && !string.Equals(chat.Title, "Group Chat", StringComparison.OrdinalIgnoreCase))
                    {
                        existing.Title = chat.Title;
                    }
                }
                else if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.Title, chat.Title))
                {
                    existing.Title = chat.Title;
                }
                existing.IsGroup = chat.IsGroup;
                existing.UnreadCount = chat.UnreadCount;
                existing.LastMessageTime = chat.LastMessageTime;
                if (!string.IsNullOrEmpty(chat.PictureUrl))
                {
                    existing.PictureUrl = chat.PictureUrl;
                }

                if (incomingLm != null && !string.IsNullOrWhiteSpace(incomingLm.Id) &&
                    !IsDeletedUnsentOwnMessage(incomingLm, existingMsgsById.ContainsKey(incomingLm.Id)))
                {
                    var dbMsg = existingMsgsById.ContainsKey(incomingLm.Id)
                        ? null
                        : CloneMessageForDb(incomingLm, existing.Id);
                    pendingLastMsgLinks.Add((existing, incomingLm.Id, dbMsg));
                }
            }
            else
            {
                var copy = new Chat
                {
                    Id = chat.Id,
                    PlatformId = chat.PlatformId,
                    Title = chat.Title,
                    IsGroup = chat.IsGroup,
                    UnreadCount = chat.UnreadCount,
                    PictureUrl = chat.PictureUrl,
                    LastMessageTime = chat.LastMessageTime
                };
                context.Chats.Add(copy);
                existingDict[copy.Id] = copy;
                var clean = copy.Id.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? copy.Id[3..] : copy.Id;
                existingDict.TryAdd(clean, copy);
                existingDict.TryAdd("wa_" + clean, copy);

                if (incomingLm != null && !string.IsNullOrWhiteSpace(incomingLm.Id) &&
                    !IsDeletedUnsentOwnMessage(incomingLm, existingMsgsById.ContainsKey(incomingLm.Id)))
                {
                    var dbMsg = existingMsgsById.ContainsKey(incomingLm.Id)
                        ? null
                        : CloneMessageForDb(incomingLm, copy.Id);
                    pendingLastMsgLinks.Add((copy, incomingLm.Id, dbMsg));
                }
            }
        }

        await context.SaveChangesAsync();

        if (pendingLastMsgLinks.Count > 0)
        {
            var addedMsgIds = new HashSet<string>(existingMsgsById.Keys, StringComparer.Ordinal);
            foreach (var (targetChat, msgId, newMsg) in pendingLastMsgLinks)
            {
                if (newMsg != null && addedMsgIds.Add(msgId))
                {
                    context.Messages.Add(newMsg);
                }
                context.Entry(targetChat).Property<string?>("LastMessageId").CurrentValue = msgId;
            }
            await context.SaveChangesAsync();
            // Deleted while this save ran: the delete may have looked before the row was there.
            foreach (var (_, msgId, newMsg) in pendingLastMsgLinks)
            {
                if (newMsg != null && WasDeleted(msgId)) await MessageRepository.DeleteAsync(_contextFactory, msgId);
            }
        }
    }

    /// <summary>
    /// True for a preview that is the user's own unsent message (sending or not sent) and isn't
    /// stored. The send stores such a message before anything else (REL-SEND-01), so a missing
    /// one was deleted, or its send hasn't stored it yet and will. A chat save stores neither and
    /// keeps the chat's current link: storing a deleted one brought it back as "Not sent" after a
    /// restart, or had the outbox send it (2b retest 3, 2026-12-12).
    /// </summary>
    internal static bool IsDeletedUnsentOwnMessage(Message lastMessage, bool stored) =>
        !stored && lastMessage.IsOutgoing &&
        lastMessage.Status is MessageStatus.Sending or MessageStatus.Failed;

    private static Message CloneMessageForDb(Message src, string targetChatId)
    {
        return new Message
        {
            Id = src.Id,
            ChatId = targetChatId,
            PlatformId = src.PlatformId,
            SenderId = src.SenderId,
            SenderName = src.SenderName,
            IsOutgoing = src.IsOutgoing,
            Timestamp = src.Timestamp,
            Status = src.Status,
            IsEdited = src.IsEdited,
            IsRevoked = src.IsRevoked,
            QuotedText = src.QuotedText,
            QuotedSender = src.QuotedSender,
            QuotedMessageId = src.QuotedMessageId,
            QuotedParticipant = src.QuotedParticipant,
            Content = src.Content == null
                ? new MessageContent()
                : new MessageContent
                {
                    Type = src.Content.Type,
                    Text = src.Content.Text,
                    MediaUrl = src.Content.MediaUrl,
                    LocalFilePath = src.Content.LocalFilePath,
                    FileName = src.Content.FileName,
                    FileSize = src.Content.FileSize,
                    MimeType = src.Content.MimeType,
                    ThumbnailUrl = src.Content.ThumbnailUrl,
                    Caption = src.Content.Caption,
                    DurationSeconds = src.Content.DurationSeconds,
                    IsRevoked = src.Content.IsRevoked
                },
            Reactions = src.Reactions?.Select(r => new MessageReaction
            {
                Emoji = r.Emoji,
                SenderId = r.SenderId,
                SenderName = r.SenderName,
                IsFromMe = r.IsFromMe,
                Timestamp = r.Timestamp
            }).ToList() ?? new List<MessageReaction>()
        };
    }

    public async Task DeleteAsync(string id)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var chat = await context.Chats.FindAsync(id);
        if (chat != null)
        {
            context.Chats.Remove(chat);
            await context.SaveChangesAsync();
        }
    }
}
