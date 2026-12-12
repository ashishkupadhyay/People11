using Microsoft.EntityFrameworkCore;
using People.Core.Models;
using People.Data;
using People.Data.Repositories;

namespace People.Core.Tests;

/// <summary>
/// Deleting a message that is a chat's preview, and chat saves that carry a deleted message
/// (2b retest 3, 2026-12-12). A real SQLite file with the app's pragmas, foreign keys included.
/// </summary>
[TestClass]
public sealed class RepositoryDeleteTests
{
    private const string ChatId = "wa_15550000000@s.whatsapp.net";

    private string _dbPath = string.Empty;
    private IDbContextFactory<PeopleDbContext> _factory = null!;

    [TestInitialize]
    public async Task SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "PeopleTests-db-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new TestContextFactory($"Data Source={_dbPath};Pooling=False");
        using var context = await _factory.CreateDbContextAsync();
        await context.Database.EnsureCreatedAsync();
    }

    [TestCleanup]
    public void TearDown()
    {
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task DeleteAsync_PreviewMessage_IsDeletedAndThePreviewMovesToTheNewestOther()
    {
        var messages = new MessageRepository(_factory);
        var chats = new ChatRepository(_factory);
        var older = NewMessage("older", minutesAgo: 10, MessageStatus.Sent);
        var newest = NewMessage("newest", minutesAgo: 1, MessageStatus.Failed);
        await chats.SaveAsync(NewChat(lastMessage: null));
        await messages.SaveAsync(older);
        await messages.SaveAsync(newest);
        await chats.SaveAsync(NewChat(lastMessage: newest));
        Assert.AreEqual("newest", await LastMessageIdAsync());

        await messages.DeleteAsync("newest");

        Assert.IsNull(await messages.GetByIdAsync("newest"), "SQLite refused this delete before the fix.");
        Assert.AreEqual("older", await LastMessageIdAsync());
    }

    [TestMethod]
    public async Task DeleteAsync_OnlyMessage_LeavesTheChatWithoutAPreview()
    {
        var messages = new MessageRepository(_factory);
        var chats = new ChatRepository(_factory);
        var only = NewMessage("only", minutesAgo: 1, MessageStatus.Failed);
        await chats.SaveAsync(NewChat(lastMessage: null));
        await messages.SaveAsync(only);
        await chats.SaveAsync(NewChat(lastMessage: only));

        await messages.DeleteAsync("only");

        Assert.IsNull(await messages.GetByIdAsync("only"));
        Assert.IsNull(await LastMessageIdAsync());
    }

    [TestMethod]
    public async Task DeleteAsync_TwoDeletesOfOneMessage_BothFinish()
    {
        var messages = new MessageRepository(_factory);
        var chats = new ChatRepository(_factory);
        var msg = NewMessage("twice", minutesAgo: 1, MessageStatus.Failed);
        await chats.SaveAsync(NewChat(lastMessage: null));
        await messages.SaveAsync(msg);
        await chats.SaveAsync(NewChat(lastMessage: msg));

        // The conversation and the provider both delete it (DeleteForMeAsync).
        await Task.WhenAll(messages.DeleteAsync("twice"), messages.DeleteAsync("twice"));

        Assert.IsNull(await messages.GetByIdAsync("twice"));
    }

    [TestMethod]
    public async Task ChatSave_WithADeletedUnsentPreview_DoesNotStoreItAgain()
    {
        var messages = new MessageRepository(_factory);
        var chats = new ChatRepository(_factory);
        var older = NewMessage("older", minutesAgo: 10, MessageStatus.Sent);
        await chats.SaveAsync(NewChat(lastMessage: null));
        await messages.SaveAsync(older);
        await chats.SaveAsync(NewChat(lastMessage: older));

        // A chat object still holding a "Not sent" message the user deleted.
        var deleted = NewMessage("deleted", minutesAgo: 1, MessageStatus.Failed);
        await chats.SaveAsync(NewChat(lastMessage: deleted));

        Assert.IsNull(await messages.GetByIdAsync("deleted"));
        Assert.AreEqual("older", await LastMessageIdAsync(), "The chat keeps its stored preview.");
    }

    [TestMethod]
    public async Task ChatSave_WithAPreviewNotStoredYet_StillStoresIt()
    {
        var chats = new ChatRepository(_factory);
        var messages = new MessageRepository(_factory);
        // A preview from the bridge that the app doesn't have: still stored, as before.
        var incoming = NewMessage("incoming", minutesAgo: 1, MessageStatus.Delivered);
        incoming.IsOutgoing = false;
        await chats.SaveAsync(NewChat(lastMessage: incoming));

        Assert.IsNotNull(await messages.GetByIdAsync("incoming"));
        Assert.AreEqual("incoming", await LastMessageIdAsync());
    }

    [TestMethod]
    public async Task SaveAsync_OlderCopyOfADeletedMessage_StaysDeleted()
    {
        var messages = new MessageRepository(_factory);
        var chats = new ChatRepository(_factory);
        await chats.SaveAsync(NewChat(lastMessage: null));
        var video = NewMessage("video", minutesAgo: 5, MessageStatus.Read);
        video.Content = new MessageContent { Type = MessageContentType.Video, FileName = "clip.mp4" };
        await messages.SaveAsync(video);

        var deleted = NewMessage("video", minutesAgo: 5, MessageStatus.Read);
        deleted.Content = new MessageContent { Type = MessageContentType.Text, Text = "You deleted this message", IsRevoked = true };
        await messages.SaveAsync(deleted);

        // The bridge's cache, from before the deletion, after a restart.
        var stale = NewMessage("video", minutesAgo: 5, MessageStatus.Read);
        stale.Content = new MessageContent { Type = MessageContentType.Video, FileName = "clip.mp4" };
        await messages.SaveManyAsync(new[] { stale });

        var stored = await messages.GetByIdAsync("video");
        Assert.IsNotNull(stored);
        Assert.IsTrue(stored.IsRevoked);
        Assert.AreEqual(MessageContentType.Text, stored.Content.Type);
        CollectionAssert.AreEquivalent(new[] { "video" }, (await messages.GetRevokedIdsAsync(new[] { "video", "other" })).ToArray());
    }

    [TestMethod]
    [DataRow(MessageStatus.Sending, true, false, true)]
    [DataRow(MessageStatus.Failed, true, false, true)]
    [DataRow(MessageStatus.Failed, true, true, false)]
    [DataRow(MessageStatus.Sent, true, false, false)]
    [DataRow(MessageStatus.Sending, false, false, false)]
    public void IsDeletedUnsentOwnMessage_OnlyForAMissingUnsentOwnMessage(
        MessageStatus status, bool outgoing, bool stored, bool expected)
    {
        var msg = NewMessage("m", minutesAgo: 1, status);
        msg.IsOutgoing = outgoing;

        Assert.AreEqual(expected, ChatRepository.IsDeletedUnsentOwnMessage(msg, stored));
    }

    private async Task<string?> LastMessageIdAsync()
    {
        using var context = await _factory.CreateDbContextAsync();
        return await context.Chats
            .Where(c => c.Id == ChatId)
            .Select(c => EF.Property<string?>(c, "LastMessageId"))
            .SingleAsync();
    }

    private static Chat NewChat(Message? lastMessage) => new()
    {
        Id = ChatId,
        PlatformId = "WhatsApp",
        Title = "Test",
        LastMessage = lastMessage,
        LastMessageTime = lastMessage?.Timestamp ?? DateTimeOffset.UtcNow,
    };

    private static Message NewMessage(string id, int minutesAgo, MessageStatus status) => new()
    {
        Id = id,
        ChatId = ChatId,
        PlatformId = "WhatsApp",
        SenderId = "me",
        IsOutgoing = true,
        Status = status,
        Timestamp = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        Content = new MessageContent { Type = MessageContentType.Text, Text = id },
    };

    private sealed class TestContextFactory(string connectionString) : IDbContextFactory<PeopleDbContext>
    {
        private readonly DbContextOptions<PeopleDbContext> _options = new DbContextOptionsBuilder<PeopleDbContext>()
            .UseSqlite(connectionString)
            .AddInterceptors(SqlitePragmaInterceptor.Instance)
            .Options;

        public PeopleDbContext CreateDbContext() => new(_options);
    }
}
