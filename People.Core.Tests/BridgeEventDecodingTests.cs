using System.Text;
using People.Providers.WhatsApp;

namespace People.Core.Tests;

/// <summary>
/// The C# side of the bridge event stream (plan-02 stage 2a): batches decode into typed events
/// in order, unknown events are skipped, and malformed input never escapes the pump.
/// </summary>
[TestClass]
public sealed class BridgeEventDecodingTests
{
    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    [TestMethod]
    public void EveryEventKindDecodesInOrder()
    {
        var batch = Utf8("""
            [
              {"type":"message","message":{"id":"M1","chatId":"1@s.whatsapp.net","text":"hi","reactionDetails":[{"emoji":"👍","senderId":"2","isFromMe":false}]}},
              {"type":"chatsChanged","full":true,"more":false,"chats":[{"id":"1@s.whatsapp.net","title":"Ana","isGroup":false,"unreadCount":2,"lastMessageTimestamp":100}],"removed":["9@s.whatsapp.net"]},
              {"type":"syncProgress","percent":42},
              {"type":"chatRead","chatId":"1@s.whatsapp.net"},
              {"type":"historyChunk","chatId":"g@g.us"},
              {"type":"connectionState","state":-1},
              {"type":"pictureUpdated","chatId":"1@s.whatsapp.net","url":""},
              {"type":"downloadProgress","messageId":"M1","written":10,"total":20},
              {"type":"qr","code":"2@abc"},
              {"type":"authenticated"},
              {"type":"error","message":"boom"},
              {"type":"uploadProgress","messageId":"3EB0AA","phase":"uploading","done":30,"total":100},
              {"type":"messageDeleted","chatId":"g@g.us","messageId":"3EB0BB"}
            ]
            """);

        var events = WhatsAppEventPump.Decode(batch);

        Assert.IsNotNull(events);
        Assert.HasCount(13, events);
        var deleted = Assert.IsInstanceOfType<MessageDeletedBridgeEvent>(events[12]);
        Assert.AreEqual(("g@g.us", "3EB0BB"), (deleted.ChatId, deleted.MessageId));
        var upload = Assert.IsInstanceOfType<UploadProgressBridgeEvent>(events[11]);
        Assert.AreEqual(("3EB0AA", "uploading", 30L, 100L), (upload.MessageId, upload.Phase, upload.Done, upload.Total));
        var message = Assert.IsInstanceOfType<MessageBridgeEvent>(events[0]);
        Assert.AreEqual("M1", message.Message.GetProperty("id").GetString());
        var chats = Assert.IsInstanceOfType<ChatsChangedBridgeEvent>(events[1]);
        Assert.IsTrue(chats.Full);
        Assert.IsFalse(chats.More);
        Assert.AreEqual("Ana", chats.Chats![0].Title);
        Assert.AreEqual(2, chats.Chats[0].UnreadCount);
        Assert.AreEqual(100L, chats.Chats[0].LastMessageTimestamp);
        Assert.AreEqual("9@s.whatsapp.net", chats.Removed![0]);
        Assert.AreEqual(42, Assert.IsInstanceOfType<SyncProgressBridgeEvent>(events[2]).Percent);
        Assert.AreEqual("1@s.whatsapp.net", Assert.IsInstanceOfType<ChatReadBridgeEvent>(events[3]).ChatId);
        Assert.AreEqual("g@g.us", Assert.IsInstanceOfType<HistoryChunkBridgeEvent>(events[4]).ChatId);
        Assert.AreEqual(-1, Assert.IsInstanceOfType<ConnectionStateBridgeEvent>(events[5]).State);
        Assert.AreEqual(string.Empty, Assert.IsInstanceOfType<PictureUpdatedBridgeEvent>(events[6]).Url);
        var progress = Assert.IsInstanceOfType<DownloadProgressBridgeEvent>(events[7]);
        Assert.AreEqual(("M1", 10L, 20L), (progress.MessageId, progress.Written, progress.Total));
        Assert.AreEqual("2@abc", Assert.IsInstanceOfType<QrBridgeEvent>(events[8]).Code);
        Assert.IsInstanceOfType<AuthenticatedBridgeEvent>(events[9]);
        Assert.AreEqual("boom", Assert.IsInstanceOfType<ErrorBridgeEvent>(events[10]).Message);
    }

    [TestMethod]
    public void AnUnknownEventTypeIsSkippedNotFatal()
    {
        var events = WhatsAppEventPump.Decode(Utf8("""[{"type":"somethingNew","x":1},{"type":"authenticated"}]"""));

        Assert.IsNotNull(events);
        Assert.HasCount(2, events);
        Assert.AreEqual(typeof(BridgeEvent), events[0].GetType());
        Assert.IsInstanceOfType<AuthenticatedBridgeEvent>(events[1]);
    }

    [TestMethod]
    public void PumpAppliesEventsInOrderAndSurvivesBadInput()
    {
        var applied = new List<string>();
        using var cts = new CancellationTokenSource();
        var pump = new WhatsAppEventPump(ev => applied.Add(ev.GetType().Name), logger: null, cts.Token);

        // Malformed and truncated batches are dropped whole, without throwing.
        pump.ProcessBatch(Utf8("not json"));
        pump.ProcessBatch(Utf8("""[{"type":"qr","code":"x"}"""));
        pump.ProcessBatch(Utf8("""{"type":"authenticated"}"""));
        // A handler that throws doesn't stop the events after it.
        var throwing = new WhatsAppEventPump(ev => throw new InvalidOperationException(), logger: null, cts.Token);
        throwing.ProcessBatch(Utf8("""[{"type":"authenticated"},{"type":"authenticated"}]"""));

        pump.ProcessBatch(Utf8("""[{"type":"syncProgress","percent":1},{"type":"authenticated"},{"type":"chatRead","chatId":"a"}]"""));

        CollectionAssert.AreEqual(
            new[] { nameof(SyncProgressBridgeEvent), nameof(AuthenticatedBridgeEvent), nameof(ChatReadBridgeEvent) },
            applied);
        cts.Cancel();
    }

    [TestMethod]
    public void RandomBytesNeverEscapeThePump()
    {
        var rng = new Random(20261209);
        var pump = new WhatsAppEventPump(_ => { }, logger: null, CancellationToken.None);
        for (var i = 0; i < 2000; i++)
        {
            var bytes = new byte[rng.Next(0, 256)];
            rng.NextBytes(bytes);
            if (i % 3 == 0 && bytes.Length > 2)
            {
                // Make some of them look like the start of a batch so the parser goes deeper.
                bytes[0] = (byte)'[';
                bytes[1] = (byte)'{';
            }
            pump.ProcessBatch(bytes);
        }
    }

    [TestMethod]
    [Timeout(10000, CooperativeCancellation = true)]
    public async Task ThePumpKeepsApplyingEventsAfterItsStatsLine()
    {
        // The 2026-12-10 retest: the first stats line threw and stopped the pump, so every later
        // event was lost. Run batches through the real channel with stats due on every batch.
        var logger = new CapturingLogger();
        var applied = 0;
        var allApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var pump = new WhatsAppEventPump(
            _ => { if (Interlocked.Increment(ref applied) == 50) allApplied.TrySetResult(); },
            logger,
            cts.Token,
            statsInterval: TimeSpan.Zero);

        for (var i = 0; i < 50; i++)
        {
            pump.OnBatch(Utf8("""[{"type":"authenticated"}]"""));
            if (i % 10 == 0) await Task.Delay(20);
        }

        await allApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(50, applied);
        Assert.IsTrue(logger.Lines.Any(l => l.StartsWith("Bridge events in the last minute", StringComparison.Ordinal)));
        Assert.IsFalse(logger.Lines.Any(l => l.Contains("pump stopped", StringComparison.Ordinal)));
        cts.Cancel();
    }

    [TestMethod]
    public void ChatsHandedOutAreCopiesNotTheIndexEntries()
    {
        var entry = new People.Core.Models.Chat
        {
            Id = "1@s.whatsapp.net",
            Title = "Ana",
            UnreadCount = 2,
            PictureUrl = @"C:\avatars\1.jpg",
            LastMessage = new People.Core.Models.Message { Id = "M1", Status = People.Core.Models.MessageStatus.Sent },
        };

        var copy = WhatsAppProvider.CopyChat(entry);
        copy.Title = "Changed";
        copy.PictureUrl = null;
        copy.LastMessage!.Status = People.Core.Models.MessageStatus.Read;

        Assert.AreNotSame(entry, copy);
        Assert.AreNotSame(entry.LastMessage, copy.LastMessage);
        Assert.AreEqual("Ana", entry.Title);
        Assert.AreEqual(@"C:\avatars\1.jpg", entry.PictureUrl);
        Assert.AreEqual(People.Core.Models.MessageStatus.Sent, entry.LastMessage.Status);
        Assert.AreEqual(2, copy.UnreadCount);
    }

    [TestMethod]
    public void ASlowEventIsLoggedByTypeOnly()
    {
        var logger = new CapturingLogger();
        var pump = new WhatsAppEventPump(_ => Thread.Sleep(1100), logger, CancellationToken.None);

        pump.ProcessBatch(Utf8("""[{"type":"chatRead","chatId":"secret-chat-id"}]"""));

        var line = logger.Lines.Single(l => l.Contains("took", StringComparison.Ordinal));
        StringAssert.Contains(line, nameof(ChatReadBridgeEvent));
        Assert.DoesNotContain("secret-chat-id", line);
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add(formatter(state, exception));
        }
    }

    [TestMethod]
    public void DeeplyNestedInputIsRejected()
    {
        var deep = "[" + string.Concat(Enumerable.Repeat("{\"type\":\"message\",\"message\":", 100)) + "{}" + new string('}', 100) + "]";
        var applied = 0;
        var pump = new WhatsAppEventPump(_ => applied++, logger: null, CancellationToken.None);

        pump.ProcessBatch(Utf8(deep));

        Assert.AreEqual(0, applied);
    }
}
