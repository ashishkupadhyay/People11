using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using People.Core.Models;
using People.Data;
using People.Data.Repositories;

namespace People.Core.Tests;

/// <summary>
/// Another save storing one message of a batch between the batch's lookup and its insert. In
/// Ashish's launch of 2026-12-18 that failed a whole batch of 42 messages ("UNIQUE constraint
/// failed: Messages.Id"). A real SQLite file with the app's pragmas.
/// </summary>
[TestClass]
public sealed class MessageSaveRaceTests
{
    private const string ChatId = "wa_15550000000@s.whatsapp.net";

    private string _dbPath = string.Empty;
    private RacingContextFactory _factory = null!;

    [TestInitialize]
    public async Task SetUp()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "PeopleTests-race-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new RacingContextFactory($"Data Source={_dbPath};Pooling=False");
        using var context = _factory.CreateDbContext();
        await context.Database.EnsureCreatedAsync();
        await new ChatRepository(_factory).SaveAsync(new Chat
        {
            Id = ChatId,
            PlatformId = "WhatsApp",
            Title = "Test",
            LastMessageTime = DateTimeOffset.UtcNow,
        });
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
    public async Task SaveManyAsync_AnotherSaveStoresOneMessageFirst_StoresTheWholeBatch()
    {
        _factory.InsertBeforeNextSave.Enqueue(NewMessage("raced", MessageStatus.Sent));
        var repository = new MessageRepository(_factory);

        await repository.SaveManyAsync(new[]
        {
            NewMessage("first", MessageStatus.Delivered),
            NewMessage("raced", MessageStatus.Read),
            NewMessage("last", MessageStatus.Delivered),
        });

        Assert.IsEmpty(_factory.InsertBeforeNextSave, "The race happened.");
        Assert.IsNotNull(await repository.GetByIdAsync("first"));
        Assert.IsNotNull(await repository.GetByIdAsync("last"));
        Assert.AreEqual(MessageStatus.Read, (await repository.GetByIdAsync("raced"))?.Status, "The batch's copy is applied as an update.");
    }

    [TestMethod]
    public async Task SaveManyAsync_TwoMessagesStoredFirstOneAfterTheOther_StoresTheWholeBatch()
    {
        _factory.InsertBeforeNextSave.Enqueue(NewMessage("one", MessageStatus.Sent));
        _factory.InsertBeforeNextSave.Enqueue(NewMessage("two", MessageStatus.Sent));
        var repository = new MessageRepository(_factory);

        await repository.SaveManyAsync(new[]
        {
            NewMessage("one", MessageStatus.Delivered),
            NewMessage("two", MessageStatus.Delivered),
            NewMessage("three", MessageStatus.Delivered),
        });

        Assert.IsEmpty(_factory.InsertBeforeNextSave, "Both races happened.");
        Assert.IsNotNull(await repository.GetByIdAsync("three"));
    }

    private static Message NewMessage(string id, MessageStatus status) => new()
    {
        Id = id,
        ChatId = ChatId,
        PlatformId = "WhatsApp",
        SenderId = "me",
        IsOutgoing = true,
        Status = status,
        Timestamp = DateTimeOffset.UtcNow,
        Content = new MessageContent { Type = MessageContentType.Text, Text = id },
    };

    /// <summary>
    /// Stores a queued message through a second connection just before a context saves, which is
    /// after that context looked up which messages exist.
    /// </summary>
    private sealed class RacingContextFactory : IDbContextFactory<PeopleDbContext>
    {
        private readonly DbContextOptions<PeopleDbContext> _options;
        private readonly DbContextOptions<PeopleDbContext> _otherWriter;

        public RacingContextFactory(string connectionString)
        {
            _otherWriter = Options(connectionString).Options;
            _options = Options(connectionString).AddInterceptors(new OtherWriter(this)).Options;
        }

        public Queue<Message> InsertBeforeNextSave { get; } = new();

        public PeopleDbContext CreateDbContext() => new(_options);

        private static DbContextOptionsBuilder<PeopleDbContext> Options(string connectionString) =>
            new DbContextOptionsBuilder<PeopleDbContext>()
                .UseSqlite(connectionString)
                .AddInterceptors(SqlitePragmaInterceptor.Instance);

        private sealed class OtherWriter(RacingContextFactory factory) : SaveChangesInterceptor
        {
            public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (factory.InsertBeforeNextSave.TryDequeue(out var message))
                {
                    using var other = new PeopleDbContext(factory._otherWriter);
                    other.Messages.Add(message);
                    await other.SaveChangesAsync(cancellationToken);
                }
                return result;
            }
        }
    }
}
