using Microsoft.EntityFrameworkCore;
using People.Core.Helpers;
using People.Core.Interfaces;
using People.Core.Models;
using People.Data;
using People.Data.Repositories;
using People.Providers.WhatsApp;

namespace People.Core.Tests;

/// <summary>
/// "Delete for me" made on the phone (F-SYNC-07, Ashish, 2026-12-19): the message leaves the
/// database, and no copy already on its way puts it back. A real SQLite file with the app's pragmas.
/// </summary>
[TestClass]
public sealed class DeletedForMeTests
{
    private const string ChatId = "wa_15550000000@s.whatsapp.net";

    private string _dbPath = string.Empty;
    private IDbContextFactory<PeopleDbContext> _factory = null!;
    private DeletedMessages _deleted = null!;
    private MessageRepository _messages = null!;
    private ChatRepository _chats = null!;

    [TestInitialize]
    public async Task SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "PeopleTests-dfm-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new TestContextFactory($"Data Source={_dbPath};Pooling=False");
        using (var context = await _factory.CreateDbContextAsync()) await context.Database.EnsureCreatedAsync();
        _deleted = new DeletedMessages();
        _messages = new MessageRepository(_factory, _deleted);
        _chats = new ChatRepository(_factory, _deleted);
        await _chats.SaveAsync(NewChat(lastMessage: null));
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
    public async Task ADeletedMessageIsNotStoredAgainByAnySave()
    {
        _deleted.Add("gone");

        await _messages.SaveAsync(NewMessage("gone", minutesAgo: 1));
        await _messages.SaveManyAsync([NewMessage("gone", minutesAgo: 1), NewMessage("kept", minutesAgo: 2)]);

        Assert.IsNull(await _messages.GetByIdAsync("gone"));
        Assert.IsNotNull(await _messages.GetByIdAsync("kept"), "The rest of the batch is stored.");
    }

    [TestMethod]
    public async Task AChatWhoseBridgePreviewWasDeletedKeepsTheOneTheDeleteMovedItTo()
    {
        await _messages.SaveAsync(NewMessage("older", minutesAgo: 10));
        var received = NewMessage("newest", minutesAgo: 1);
        await _messages.SaveAsync(received);
        await _chats.SaveAsync(NewChat(received));

        _deleted.Add("newest");
        Assert.AreEqual(1, await _messages.DeleteManyAsync(["newest", "never-had-it"]));
        // The bridge's chat list from just before the delete.
        await _chats.SaveAsync(NewChat(NewMessage("newest", minutesAgo: 1)));

        Assert.IsNull(await _messages.GetByIdAsync("newest"));
        Assert.AreEqual("older", await LastMessageIdAsync());
    }

    [TestMethod]
    public async Task DeletesRacingSavesOfTheSameMessagesLeaveNoneBehind()
    {
        var ids = Enumerable.Range(0, 60).Select(i => "race" + i).ToList();

        var saves = ids.Select(id => Task.Run(() => _messages.SaveManyAsync([NewMessage(id, minutesAgo: 1)])));
        var chatSaves = ids.Take(10).Select(id => Task.Run(() => _chats.SaveAsync(NewChat(NewMessage(id, minutesAgo: 1)))));
        var deletes = ids.Select(id => Task.Run(async () =>
        {
            _deleted.Add(id);
            await _messages.DeleteManyAsync([id]);
        }));
        await Task.WhenAll(saves.Concat(chatSaves).Concat(deletes));

        using var context = await _factory.CreateDbContextAsync();
        Assert.AreEqual(0, await context.Messages.CountAsync());
    }

    [TestMethod]
    public void TheRecordIsBoundedAndForgetsTheOldestFirst()
    {
        for (var i = 0; i <= DeletedMessages.Capacity; i++) _deleted.Add("m" + i);
        _deleted.Add("m1");

        Assert.IsFalse(_deleted.Contains("m0"));
        Assert.IsTrue(_deleted.Contains("m1"));
        Assert.IsTrue(_deleted.Contains("m" + DeletedMessages.Capacity));
        Assert.IsFalse(_deleted.Contains(null));
        _deleted.Clear();
        Assert.IsFalse(_deleted.Contains("m1"));
    }

#if DEBUG
    // Testing mode (Debug only) keeps the provider away from the native DLL and the real session.
    [TestMethod]
    [Timeout(20000, CooperativeCancellation = true)]
    public async Task ThePhonesDeleteReachesTheDatabaseTheOpenChatAndTheQuit()
    {
        await _messages.SaveAsync(NewMessage("older", minutesAgo: 10));
        await _messages.SaveAsync(NewMessage("deleted", minutesAgo: 1));
        using var provider = new WhatsAppProvider(
            settingsService: new TestingModeSettings(), messageRepository: _messages, deletedMessages: _deleted);
        var heard = new List<(string, string)>();
        provider.MessageDeleted += (_, e) => heard.Add(e);

        provider.ApplyBridgeEvent(new MessageDeletedBridgeEvent { ChatId = "15550000000@s.whatsapp.net", MessageId = "deleted" });
        // A bad ID from the bridge is ignored (SEC-FFI-02).
        provider.ApplyBridgeEvent(new MessageDeletedBridgeEvent { ChatId = "15550000000@s.whatsapp.net", MessageId = "a\nb" });
        // A copy of it that was still waiting to be saved.
        provider.QueueForSave(NewMessage("deleted", minutesAgo: 1));
        // Quitting right away still applies it.
        await provider.ShutdownAsync();

        CollectionAssert.AreEqual(new[] { ("15550000000@s.whatsapp.net", "deleted") }, heard);
        Assert.IsNull(await _messages.GetByIdAsync("deleted"));
        Assert.IsNotNull(await _messages.GetByIdAsync("older"));
    }

    private sealed class TestingModeSettings : ISettingsService
    {
        public event EventHandler<string>? SettingChanged { add { } remove { } }

        public T? GetValue<T>(string key, T? defaultValue = default) =>
            key == "WhatsAppTestingMode" ? (T)(object)true : defaultValue;

        public void SetValue<T>(string key, T value) { }
        public bool ContainsKey(string key) => key == "WhatsAppTestingMode";
        public void Remove(string key) { }
    }
#endif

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

    private static Message NewMessage(string id, int minutesAgo) => new()
    {
        Id = id,
        ChatId = ChatId,
        PlatformId = "WhatsApp",
        SenderId = "15550000000@s.whatsapp.net",
        Status = MessageStatus.Delivered,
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
