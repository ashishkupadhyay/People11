using System.Text;
using Microsoft.EntityFrameworkCore;
using People.Core.Interfaces;
using People.Core.Models;
using People.Data;
using People.Data.Repositories;
using People.Providers.WhatsApp;

namespace People.Core.Tests;

/// <summary>
/// Closing on quit (Ashish, 2026-12-18): what People already received is stored before the process
/// ends, and nothing connects again meanwhile. The disconnect itself is the bridge's and is
/// tested there.
/// </summary>
[TestClass]
public sealed class QuitTests
{
    private const string ChatId = "wa_15550000000@s.whatsapp.net";

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    [TestMethod]
    [Timeout(10000, CooperativeCancellation = true)]
    public async Task CompletingThePumpAppliesEveryBatchAlreadyReceived()
    {
        var applied = 0;
        var pump = new WhatsAppEventPump(_ => { Thread.Sleep(5); applied++; }, logger: null, CancellationToken.None);
        for (var i = 0; i < 20; i++) pump.OnBatch(Utf8("""[{"type":"authenticated"}]"""));

        await pump.CompleteAsync();

        Assert.AreEqual(20, applied);
        pump.OnBatch(Utf8("""[{"type":"authenticated"}]"""));
        await pump.CompleteAsync();
        Assert.AreEqual(20, applied, "A batch after the end is ignored.");
    }

    [TestMethod]
    public void OnlyEventsThatStoreSomethingCountWhileQuitting()
    {
        var events = WhatsAppEventPump.Decode(Utf8("""
            [
              {"type":"message","message":{"id":"M1"}},
              {"type":"chatsChanged","full":false,"more":false,"chats":[],"removed":[]},
              {"type":"chatRead","chatId":"1@s.whatsapp.net"},
              {"type":"messageDeleted","chatId":"1@s.whatsapp.net","messageId":"M1"},
              {"type":"connectionState","state":-1},
              {"type":"syncProgress","percent":-1},
              {"type":"error","message":"x"},
              {"type":"authenticated"}
            ]
            """))!;

        CollectionAssert.AreEqual(
            new[] { true, true, true, true, false, false, false, false },
            events.Select(WhatsAppProvider.IsSavedWhileShuttingDown).ToArray());
    }

#if DEBUG
    // Testing mode (Debug only) keeps the provider away from the native DLL and the real session.
    [TestMethod]
    [Timeout(20000, CooperativeCancellation = true)]
    public async Task ShutdownStoresTheMessagesStillWaitingToBeSaved()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), "PeopleTests-quit-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new ContextFactory($"Data Source={dbPath};Pooling=False");
        try
        {
            using (var context = factory.CreateDbContext()) await context.Database.EnsureCreatedAsync();
            await new ChatRepository(factory).SaveAsync(new Chat
            {
                Id = ChatId,
                PlatformId = "WhatsApp",
                Title = "Test",
                LastMessageTime = DateTimeOffset.UtcNow,
            });
            var repository = new MessageRepository(factory);
            using var provider = new WhatsAppProvider(settingsService: new TestingModeSettings(), messageRepository: repository);
            // Several batches of 64, so the loop is still saving when the shutdown starts.
            for (var i = 0; i < 300; i++) Assert.IsTrue(provider.QueueForSave(NewMessage("m" + i)));

            var shutdown = provider.ShutdownAsync();
            Assert.AreSame(shutdown, provider.ShutdownAsync(), "A second quit waits for the first.");
            await shutdown;

            using var check = factory.CreateDbContext();
            Assert.AreEqual(300, await check.Messages.CountAsync());
            Assert.AreEqual(ConnectionState.Disconnected, provider.ConnectionState);

            await provider.ConnectAsync();
            Assert.AreEqual(ConnectionState.Disconnected, provider.ConnectionState, "Nothing connects after a quit.");
        }
        finally
        {
            foreach (var path in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
            {
                try { File.Delete(path); } catch (IOException) { }
            }
        }
    }

    private static Message NewMessage(string id) => new()
    {
        Id = id,
        ChatId = ChatId,
        PlatformId = "WhatsApp",
        SenderId = "15550000000@s.whatsapp.net",
        Status = MessageStatus.Delivered,
        Timestamp = DateTimeOffset.UtcNow,
        Content = new MessageContent { Type = MessageContentType.Text, Text = id },
    };

    private sealed class ContextFactory(string connectionString) : IDbContextFactory<PeopleDbContext>
    {
        public PeopleDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PeopleDbContext>()
                .UseSqlite(connectionString)
                .AddInterceptors(SqlitePragmaInterceptor.Instance)
                .Options);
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
}
