using Microsoft.EntityFrameworkCore;
using People.Core.Helpers;
using People.Core.Interfaces.Repositories;
using People.Core.Models;

namespace People.Data.Repositories;

public class MessageRepository : IMessageRepository
{
    private readonly IDbContextFactory<PeopleDbContext> _contextFactory;
    private readonly DeletedMessages? _deletedMessages;

    public MessageRepository(IDbContextFactory<PeopleDbContext> contextFactory, DeletedMessages? deletedMessages = null)
    {
        _contextFactory = contextFactory;
        _deletedMessages = deletedMessages;
    }

    private bool WasDeleted(string id) => _deletedMessages?.Contains(id) == true;

    public async Task<Message?> GetByIdAsync(string id)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Messages.FirstOrDefaultAsync(m => m.Id == id);
    }

    private static List<string> GetCandidateChatIds(string chatId)
    {
        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId.Substring(3) : chatId;
        var list = new List<string> { cleanId, "wa_" + cleanId };
        if (cleanId.Contains('@'))
        {
            var parts = cleanId.Split('@');
            var user = parts[0];
            var domain = parts[1];
            var bareUser = user.Split(':')[0];
            list.Add($"{bareUser}@{domain}");
            list.Add($"wa_{bareUser}@{domain}");
            list.Add($"{bareUser}:0@{domain}");
            list.Add($"wa_{bareUser}:0@{domain}");
        }
        else
        {
            list.Add($"{cleanId}@s.whatsapp.net");
            list.Add($"wa_{cleanId}@s.whatsapp.net");
            list.Add($"{cleanId}@g.us");
            list.Add($"wa_{cleanId}@g.us");
        }
        return list.Distinct().ToList();
    }

    public async Task<IReadOnlyList<Message>> GetByChatIdAsync(string chatId, int offset = 0, int limit = 50)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var candidates = GetCandidateChatIds(chatId);
        var msgs = await context.Messages
            .Where(m => candidates.Contains(m.ChatId!))
            .OrderByDescending(m => m.Timestamp)
            .Skip(offset)
            .Take(limit)
            .AsNoTracking()
            .ToListAsync();
        msgs.Reverse();
        foreach (var m in msgs)
        {
            HealLegacyMessage(m);
        }
        return msgs;
    }

    public async Task<IReadOnlyList<Message>> GetOlderMessagesBeforeAsync(
        string chatId,
        DateTimeOffset beforeTimestamp,
        int limit = 25,
        string? excludeMessageId = null)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var candidates = GetCandidateChatIds(chatId);
        // Include boundary timestamp when excludeMessageId is provided so same-second messages are never skipped.
        int fetchLimit = string.IsNullOrEmpty(excludeMessageId) ? limit : limit + 15;
        IQueryable<Message> query = string.IsNullOrEmpty(excludeMessageId)
            ? context.Messages.Where(m => candidates.Contains(m.ChatId!) && m.Timestamp < beforeTimestamp)
            : context.Messages.Where(m => candidates.Contains(m.ChatId!) && m.Timestamp <= beforeTimestamp && m.Id != excludeMessageId);

        var msgs = await query
            .OrderByDescending(m => m.Timestamp)
            .ThenByDescending(m => m.Id)
            .Take(fetchLimit)
            .AsNoTracking()
            .ToListAsync();

        if (!string.IsNullOrEmpty(excludeMessageId))
        {
            msgs = msgs
                .Where(m => m.Timestamp < beforeTimestamp ||
                            (m.Timestamp == beforeTimestamp && string.CompareOrdinal(m.Id, excludeMessageId) < 0))
                .Take(limit)
                .ToList();
        }

        msgs.Reverse();
        foreach (var m in msgs)
        {
            HealLegacyMessage(m);
        }
        return msgs;
    }

    private static void HealLegacyMessage(Message m)
    {
        if (m.Content == null) return;
        if (m.Content.Type == MessageContentType.Text && !string.IsNullOrWhiteSpace(m.Content.Text))
        {
            var text = m.Content.Text.Trim();
            if (text == "📷 Photo" || text.StartsWith("📷 Photo:"))
            {
                m.Content.Type = MessageContentType.Image;
                if (text.Length > 9 && text.StartsWith("📷 Photo: "))
                {
                    m.Content.Caption = text[10..].Trim();
                }
                m.Content.Text = string.Empty;
            }
            else if (text == "🎥 Video" || text.StartsWith("🎥 Video:"))
            {
                m.Content.Type = MessageContentType.Video;
                if (text.Length > 9 && text.StartsWith("🎥 Video: "))
                {
                    m.Content.Caption = text[10..].Trim();
                }
                m.Content.Text = string.Empty;
            }
            else if (text.StartsWith("📄 "))
            {
                m.Content.Type = MessageContentType.Document;
                m.Content.FileName = text.Length > 2 ? text[2..].Trim() : "Document";
                m.Content.Text = string.Empty;
            }
            else if (text == "🎤 Voice message" || text == "🎵 Audio")
            {
                m.Content.Type = MessageContentType.Audio;
                m.Content.Text = string.Empty;
            }
        }
    }

    public async Task HealPersistedLegacyMessagesAsync()
    {
        try
        {
            using var context = await _contextFactory.CreateDbContextAsync();

            var conn = context.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
            {
                await conn.OpenAsync();
            }

            int userVersion = 0;
            await using (var verCmd = conn.CreateCommand())
            {
                verCmd.CommandText = "PRAGMA user_version;";
                var scalar = await verCmd.ExecuteScalarAsync();
                if (scalar != null && scalar != DBNull.Value)
                {
                    userVersion = Convert.ToInt32(scalar);
                }
            }

            if (userVersion >= 2)
            {
                return;
            }

            var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var colCmd = conn.CreateCommand())
            {
                colCmd.CommandText = "PRAGMA table_info(Messages);";
                await using var reader = await colCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    existingCols.Add(reader.GetString(1));
                }
            }

            if (!existingCols.Contains("IsEdited"))
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE Messages ADD COLUMN IsEdited INTEGER NOT NULL DEFAULT 0;");
            }
            if (!existingCols.Contains("QuotedMessageId"))
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE Messages ADD COLUMN QuotedMessageId TEXT NULL;");
            }
            if (!existingCols.Contains("QuotedParticipant"))
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE Messages ADD COLUMN QuotedParticipant TEXT NULL;");
            }

            await context.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_Messages_PlatformId_IsOutgoing_Status\" ON \"Messages\" (\"PlatformId\", \"IsOutgoing\", \"Status\");");

            var candidates = await context.Messages
                .Where(m => m.Content != null)
                .ToListAsync();

            bool anyChanged = false;
            foreach (var m in candidates)
            {
                if (m.Content != null && m.Content.Type == MessageContentType.Text && !string.IsNullOrWhiteSpace(m.Content.Text))
                {
                    var oldText = m.Content.Text;
                    HealLegacyMessage(m);
                    if (m.Content.Type != MessageContentType.Text || m.Content.Text != oldText)
                    {
                        anyChanged = true;
                        context.Entry(m).Property(e => e.Content).IsModified = true;
                    }
                }
            }

            if (anyChanged)
            {
                await context.SaveChangesAsync();
            }

            await context.Database.ExecuteSqlRawAsync("PRAGMA user_version = 2;");
        }
        catch { }
    }

    public async Task<IReadOnlyList<Message>> GetPendingOutgoingMessagesAsync(string platformId)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        // SQLite can't ORDER BY a DateTimeOffset column (EF throws NotSupportedException), and
        // pending sends are few, so sort them after loading.
        var pending = await context.Messages
            .Where(m => m.PlatformId == platformId && m.IsOutgoing && m.Status == MessageStatus.Sending)
            .AsNoTracking()
            .ToListAsync();
        return pending.OrderBy(m => m.Timestamp).ToList();
    }

    /// <summary>
    /// Which of <paramref name="ids"/> are stored as deleted for everyone. A deletion is final, so a
    /// copy from the bridge's cache that predates it must not be shown (2026-12-12).
    /// </summary>
    public async Task<IReadOnlySet<string>> GetRevokedIdsAsync(IEnumerable<string> ids)
    {
        var idList = ids.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        var revoked = new HashSet<string>(StringComparer.Ordinal);
        if (idList.Count == 0) return revoked;
        using var context = await _contextFactory.CreateDbContextAsync();
        for (int i = 0; i < idList.Count; i += 400)
        {
            var batch = idList.Skip(i).Take(400).ToList();
            // IsRevoked lives in the Content JSON, so it is read here, not in SQL.
            var rows = await context.Messages
                .Where(m => batch.Contains(m.Id))
                .Select(m => new { m.Id, m.Content })
                .AsNoTracking()
                .ToListAsync();
            foreach (var row in rows)
            {
                if (row.Content?.IsRevoked == true) revoked.Add(row.Id);
            }
        }
        return revoked;
    }

    public async Task<IReadOnlyList<Message>> GetUnconfirmedOutgoingMessagesAsync(string platformId, string chatId)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var candidates = GetCandidateChatIds(chatId);
        // The (PlatformId, IsOutgoing, Status) index finds the few unconfirmed messages; the chat
        // filter then runs over those. Sorted after loading, as above.
        var unconfirmed = await context.Messages
            .Where(m => m.PlatformId == platformId && m.IsOutgoing &&
                        (m.Status == MessageStatus.Sending || m.Status == MessageStatus.Failed) &&
                        candidates.Contains(m.ChatId!))
            .AsNoTracking()
            .ToListAsync();
        foreach (var m in unconfirmed)
        {
            HealLegacyMessage(m);
        }
        return unconfirmed.OrderBy(m => m.Timestamp).ToList();
    }

    public async Task SaveAsync(Message message)
    {
        // Deleted for the user: a copy that was already on its way is not stored again (F-SYNC-07).
        if (WasDeleted(message.Id)) return;

        // Two passes at most: another writer can insert the same ID between the lookup and the
        // insert (a sent message is saved by the provider while the conversation saves its chat,
        // whose LastMessage is that message). The second pass finds that row and updates it.
        for (var pass = 0; ; pass++)
        {
            using var context = await _contextFactory.CreateDbContextAsync();
            await EnsureValidChatIdsAsync(context, new[] { message });
            var existing = await context.Messages.FindAsync(message.Id);

            if (existing == null)
            {
                context.Messages.Add(message);
            }
            else
            {
                ApplyMessageUpdates(existing, message);
            }

            try
            {
                await context.SaveChangesAsync();
                // Deleted while this save ran: the delete may have looked before the row was there.
                if (WasDeleted(message.Id)) await DeleteAsync(message.Id);
                return;
            }
            catch (DbUpdateConcurrencyException) when (WasDeleted(message.Id))
            {
                return;
            }
            catch (DbUpdateException ex) when (pass == 0 && existing == null && IsDuplicateKey(ex))
            {
                // Inserted meanwhile by another writer: go round once more as an update.
            }
        }
    }

    /// <summary>SQLite's primary key or unique constraint failure (SQLITE_CONSTRAINT_PRIMARYKEY / _UNIQUE).</summary>
    private static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 } sqlite
        && sqlite.SqliteExtendedErrorCode is 1555 or 2067;

    public async Task SaveManyAsync(IEnumerable<Message> messages)
    {
        var msgList = messages
            .Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .GroupBy(m => m.Id, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToList();
        if (msgList.Count == 0) return;

        // As in SaveAsync, another writer (a chat save storing its last message, or a chat's page)
        // can insert one of these IDs between the lookup and the insert. One such row fails the
        // whole batch, so go round again: the next pass finds it and updates it. In the launch of
        // 2026-12-18 a batch of 42 messages was dropped this way.
        for (var pass = 1; ; pass++)
        {
            // Deleted for the user: copies already on their way are not stored again (F-SYNC-07).
            msgList.RemoveAll(m => WasDeleted(m.Id));
            if (msgList.Count == 0) return;
            try
            {
                await SaveManyOnceAsync(msgList);
                // Deleted while this save ran: the delete may have looked before the rows were there.
                await DeleteManyAsync(msgList.Where(m => WasDeleted(m.Id)).Select(m => m.Id).ToList());
                return;
            }
            catch (DbUpdateException ex) when (pass < MaxSavePasses && (ex is DbUpdateConcurrencyException || IsDuplicateKey(ex)))
            {
                // Inserted, or deleted, by another writer meanwhile.
            }
        }
    }

    /// <summary>Each pass can lose to one more writer; more than a few in a row is another fault.</summary>
    private const int MaxSavePasses = 4;

    private async Task SaveManyOnceAsync(List<Message> msgList)
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        // Batch-resolve Chat foreign keys and create any missing stubs in one round-trip
        await EnsureValidChatIdsAsync(context, msgList);

        // Batch-load existing messages in chunks of 400 to avoid SQLite parameter limit
        var existingById = new Dictionary<string, Message>(StringComparer.Ordinal);
        for (int i = 0; i < msgList.Count; i += 400)
        {
            var chunkIds = msgList.Skip(i).Take(400).Select(m => m.Id).ToList();
            var existingChunk = await context.Messages
                .Where(m => chunkIds.Contains(m.Id))
                .ToListAsync();
            foreach (var ex in existingChunk)
            {
                existingById[ex.Id] = ex;
            }
        }

        foreach (var message in msgList)
        {
            if (existingById.TryGetValue(message.Id, out var existing))
            {
                ApplyMessageUpdates(existing, message);
            }
            else
            {
                context.Messages.Add(message);
                existingById[message.Id] = message;
            }
        }

        await context.SaveChangesAsync();
    }

    public async Task<bool> MarkForRetryAsync(string id)
    {
        using var context = await _contextFactory.CreateDbContextAsync();
        var existing = await context.Messages.FindAsync(id);
        if (existing == null || !existing.IsOutgoing || !People.Core.Helpers.MessageStatusRules.CanRetry(existing.Status))
        {
            return false;
        }

        // The one way back to Sending: SaveAsync's merge never moves a message there.
        existing.Status = MessageStatus.Sending;
        await context.SaveChangesAsync();
        return true;
    }

    private static void ApplyMessageUpdates(Message existing, Message incoming)
    {
        // A sent message keeps its PC time until a copy WhatsApp confirmed brings WhatsApp's time
        // (REL-TIME-01), so read the copy's status before the merge below changes it.
        bool takeTimestamp = People.Core.Helpers.MessageStatusRules.ShouldTakeTimestamp(
            existing.IsOutgoing || incoming.IsOutgoing, incoming.Status);

        // Status never moves backwards, and a read message never turns Failed (plan-01 §6, D7).
        var mergedStatus = People.Core.Helpers.MessageStatusRules.Merge(existing.Status, incoming.Status);
        incoming.Status = mergedStatus;
        if (existing.Status != mergedStatus) existing.Status = mergedStatus;
        if (existing.IsRevoked && !incoming.IsRevoked)
        {
            // A deletion is final: a stale copy from before it (the bridge's
            // cache after a restart) must not bring back the video it replaced (2026-12-12).
            if (takeTimestamp && incoming.Timestamp != default && existing.Timestamp != incoming.Timestamp) existing.Timestamp = incoming.Timestamp;
            return;
        }
        if (existing.SenderName != incoming.SenderName &&
            People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.SenderName, incoming.SenderName))
        {
            existing.SenderName = incoming.SenderName;
        }
        if (existing.IsEdited != incoming.IsEdited) existing.IsEdited = incoming.IsEdited;
        if (incoming.Content != null)
        {
            var prevLocal = existing.Content?.LocalFilePath;
            var prevThumb = existing.Content?.ThumbnailUrl;
            var prev = existing.Content;
            existing.Content = incoming.Content;
            if (!incoming.IsRevoked && prev != null && prev.Type == incoming.Content.Type)
            {
                // Part 2e: an older copy (the bridge's cache, history sync) never takes away "HD",
                // and the preview and size this PC read for a photo or video it sends stay for a
                // resend (MediaSendDetails.From).
                if (prev.IsHd) existing.Content.IsHd = true;
                existing.Content.ThumbnailData ??= prev.ThumbnailData;
                existing.Content.MediaWidth ??= prev.MediaWidth;
                existing.Content.MediaHeight ??= prev.MediaHeight;
                existing.Content.DurationSeconds ??= prev.DurationSeconds;
            }
            if (!incoming.IsRevoked)
            {
                if (string.IsNullOrEmpty(existing.Content.LocalFilePath) && !string.IsNullOrEmpty(prevLocal))
                {
                    existing.Content.LocalFilePath = prevLocal;
                }
                if (string.IsNullOrEmpty(existing.Content.ThumbnailUrl) && !string.IsNullOrEmpty(prevThumb))
                {
                    existing.Content.ThumbnailUrl = prevThumb;
                }
            }
        }
        if (takeTimestamp && incoming.Timestamp != default && existing.Timestamp != incoming.Timestamp) existing.Timestamp = incoming.Timestamp;
        if (!string.IsNullOrEmpty(incoming.QuotedText)) existing.QuotedText = incoming.QuotedText;
        if (!string.IsNullOrEmpty(incoming.QuotedSender) &&
            People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.QuotedSender, incoming.QuotedSender))
        {
            existing.QuotedSender = incoming.QuotedSender;
        }
        if (!string.IsNullOrEmpty(incoming.QuotedMessageId)) existing.QuotedMessageId = incoming.QuotedMessageId;
        if (!string.IsNullOrEmpty(incoming.QuotedParticipant)) existing.QuotedParticipant = incoming.QuotedParticipant;
        if (incoming.Reactions != null && (incoming.Reactions.Count > 0 || (existing.Reactions?.Count > 0 && incoming.Status != MessageStatus.Sending)))
        {
            existing.Reactions = incoming.Reactions;
        }
    }

    private static async Task EnsureValidChatIdsAsync(PeopleDbContext context, IEnumerable<Message> messages)
    {
        var candidateKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byOriginalChat = new List<Message>();
        foreach (var m in messages)
        {
            m.Chat = null;
            if (!string.IsNullOrWhiteSpace(m.ChatId))
            {
                byOriginalChat.Add(m);
                var cleanId = m.ChatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? m.ChatId[3..] : m.ChatId;
                candidateKeys.Add(m.ChatId);
                candidateKeys.Add(cleanId);
                candidateKeys.Add("wa_" + cleanId);
            }
        }
        if (candidateKeys.Count == 0) return;

        var keyList = candidateKeys.ToList();
        var chatLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < keyList.Count; i += 400)
        {
            var chunk = keyList.Skip(i).Take(400).ToList();
            var foundIds = await context.Chats
                .AsNoTracking()
                .Where(c => chunk.Contains(c.Id))
                .Select(c => c.Id)
                .ToListAsync();
            foreach (var id in foundIds)
            {
                chatLookup[id] = id;
                var clean = id.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? id[3..] : id;
                chatLookup.TryAdd(clean, id);
                chatLookup.TryAdd("wa_" + clean, id);
            }
        }

        var missingChats = new List<Chat>();
        foreach (var m in byOriginalChat)
        {
            if (chatLookup.TryGetValue(m.ChatId!, out var resolvedChatId))
            {
                m.ChatId = resolvedChatId;
            }
            else
            {
                bool isGroupStub = m.ChatId!.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
                var stub = new Chat
                {
                    Id = m.ChatId!,
                    PlatformId = m.PlatformId ?? "WhatsApp",
                    IsGroup = isGroupStub,
                    Title = isGroupStub ? "Group Chat" : string.Empty,
                    LastMessageTime = m.Timestamp
                };
                missingChats.Add(stub);
                var clean = stub.Id.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? stub.Id[3..] : stub.Id;
                chatLookup[stub.Id] = stub.Id;
                chatLookup.TryAdd(clean, stub.Id);
                chatLookup.TryAdd("wa_" + clean, stub.Id);
            }
        }

        if (missingChats.Count > 0)
        {
            context.Chats.AddRange(missingChats);
            await context.SaveChangesAsync();
            foreach (var stub in missingChats)
            {
                context.Entry(stub).State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// Deletes a message. A chat whose preview is this message (<c>Chats.LastMessageId</c>, a
    /// foreign key with no delete action) first moves to the chat's newest other message, or to
    /// none, in the same save. Before, SQLite refused the delete while a chat still pointed at the
    /// message, the callers swallowed the error, and the message came back on the next start: the
    /// "Not sent" videos of the 2b retest 3 (2026-12-12). Two messages of one chat deleted at the
    /// same moment can each pick the other as the new preview, so a refusal is tried again.
    /// </summary>
    public Task DeleteAsync(string id) => DeleteAsync(_contextFactory, id);

    public async Task<int> DeleteManyAsync(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0) return 0;
        // Most of a sync's deletes name messages this PC never had, so look first.
        var stored = new List<string>();
        using (var context = await _contextFactory.CreateDbContextAsync())
        {
            foreach (var batch in ids.Distinct(StringComparer.Ordinal).Chunk(400))
            {
                var wanted = batch.ToList();
                stored.AddRange(await context.Messages
                    .Where(m => wanted.Contains(m.Id))
                    .Select(m => m.Id)
                    .ToListAsync());
            }
        }
        foreach (var id in stored) await DeleteAsync(id);
        return stored.Count;
    }

    /// <summary>Also for ChatRepository, which stores a chat's last message.</summary>
    internal static async Task DeleteAsync(IDbContextFactory<PeopleDbContext> contextFactory, string id)
    {
        for (var pass = 0; ; pass++)
        {
            try
            {
                await DeleteOnceAsync(contextFactory, id);
                return;
            }
            catch (DbUpdateException ex) when (pass < 2 && (ex is DbUpdateConcurrencyException || IsForeignKeyFailure(ex)))
            {
                // The chosen preview went meanwhile, or another delete of the same message (the
                // conversation's and the provider's) got there first: look again.
            }
        }
    }

    /// <summary>SQLite's foreign key failure (SQLITE_CONSTRAINT_FOREIGNKEY).</summary>
    internal static bool IsForeignKeyFailure(DbUpdateException ex) =>
        ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 } sqlite
        && sqlite.SqliteExtendedErrorCode == 787;

    private static async Task DeleteOnceAsync(IDbContextFactory<PeopleDbContext> contextFactory, string id)
    {
        using var context = await contextFactory.CreateDbContextAsync();
        var message = await context.Messages.FindAsync(id);
        if (message == null) return;

        var previewing = await context.Chats
            .Where(c => EF.Property<string?>(c, "LastMessageId") == id)
            .ToListAsync();
        foreach (var chat in previewing)
        {
            var candidates = GetCandidateChatIds(chat.Id);
            // SQLite can't ORDER BY a DateTimeOffset, so the newest is picked here.
            var others = await context.Messages
                .Where(m => candidates.Contains(m.ChatId!) && m.Id != id)
                .Select(m => new { m.Id, m.Timestamp })
                .ToListAsync();
            var replacement = others.Count == 0 ? null : others.MaxBy(m => m.Timestamp)!.Id;
            context.Entry(chat).Property<string?>("LastMessageId").CurrentValue = replacement;
        }

        context.Messages.Remove(message);
        await context.SaveChangesAsync();
    }
}
