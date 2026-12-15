using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using People.Core.Models;
using People.Data;
using People.Data.Repositories;
using People.Providers.WhatsApp;

namespace People.Core.Tests;

/// <summary>
/// Plan-02 part 2e: what a sent photo or video carries (preview, size, length) and the "HD" mark
/// on received ones (UX-CHAT-35, F-MED-13, F-MED-14).
/// </summary>
[TestClass]
public sealed class MediaDetailsAndHdTests
{
    private const string ChatId = "wa_15550000000@s.whatsapp.net";

    [TestMethod]
    public void From_TakesAPhotosPreviewAndSize_AndNoLength()
    {
        var preview = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xD9 };
        var content = new MessageContent
        {
            Type = MessageContentType.Image,
            ThumbnailData = preview,
            MediaWidth = 3000,
            MediaHeight = 4000,
            DurationSeconds = 12,
        };

        var details = MediaSendDetails.From(content);

        Assert.IsNotNull(details);
        Assert.AreSame(preview, details.Thumbnail);
        Assert.AreEqual(3000, details.Width);
        Assert.AreEqual(4000, details.Height);
        Assert.AreEqual(0, details.Seconds, "A photo has no length.");
    }

    [TestMethod]
    public void From_TakesAVideosLength()
    {
        var content = new MessageContent { Type = MessageContentType.Video, DurationSeconds = 42 };

        Assert.AreEqual(42, MediaSendDetails.From(content)?.Seconds);
    }

    [TestMethod]
    public void From_GivesNothingForOtherTypesOrWhenNothingWasRead()
    {
        Assert.IsNull(MediaSendDetails.From(null));
        Assert.IsNull(MediaSendDetails.From(new MessageContent { Type = MessageContentType.Document, MediaWidth = 10, MediaHeight = 10 }));
        Assert.IsNull(MediaSendDetails.From(new MessageContent { Type = MessageContentType.Image }));
    }

    [TestMethod]
    public void From_LeavesOutAPreviewOverTheBridgesLimit()
    {
        var content = new MessageContent
        {
            Type = MessageContentType.Image,
            ThumbnailData = new byte[MediaSendDetails.MaxThumbnailBytes + 1],
            MediaWidth = 100,
            MediaHeight = 100,
        };

        var details = MediaSendDetails.From(content);

        Assert.IsNotNull(details);
        Assert.IsNull(details.Thumbnail);
        Assert.AreEqual(100, details.Width);
    }

    [TestMethod]
    [DataRow(4000, 3000, 72, 54)]
    [DataRow(1080, 1920, 40, 72)]
    [DataRow(50, 30, 50, 30)]
    [DataRow(10000, 1, 72, 1)]
    [DataRow(0, 100, 0, 0)]
    public void PreviewSize_KeepsTheShapeWithTheLongestSideAt72(int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.AreEqual((expectedWidth, expectedHeight), MediaSendDetails.PreviewSize(width, height));
    }

    [TestMethod]
    [DataRow(0, "")]
    [DataRow(5, "0:05")]
    [DataRow(42, "0:42")]
    [DataRow(605, "10:05")]
    [DataRow(3910, "1:05:10")]
    public void FormattedDuration_ReadsLikeThePhone(int seconds, string expected)
    {
        var content = new MessageContent { Type = MessageContentType.Video, DurationSeconds = seconds };

        Assert.AreEqual(expected, content.FormattedDuration);
    }

    [TestMethod]
    public void DurationSeconds_TellsTheBadgeWhenItArrives()
    {
        var content = new MessageContent { Type = MessageContentType.Video };
        var changed = new List<string?>();
        content.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        content.DurationSeconds = 30;

        CollectionAssert.Contains(changed, nameof(MessageContent.FormattedDuration));
    }

    [TestMethod]
    public void HdFileName_GivesTheHdDownloadItsOwnName()
    {
        Assert.AreEqual("IMG_3EB0_HD.jpg", WhatsAppProvider.HdFileName("IMG_3EB0.jpg"));
        Assert.AreEqual("IMG_3EB0_HD.jpg", WhatsAppProvider.HdFileName("IMG_3EB0_HD.jpg"), "Never twice.");
        Assert.IsTrue(WhatsAppProvider.IsHdFileName(@"C:\Media\3EB0\VID_3EB0_HD.mp4"));
        Assert.IsFalse(WhatsAppProvider.IsHdFileName(@"C:\Media\3EB0\VID_3EB0.mp4"));
    }

    [TestMethod]
    public void BridgeMessage_MarkedHd_IsHdOnlyForPhotosAndVideos()
    {
        Assert.IsTrue(Convert("""{"id":"A","chatId":"c","mediaType":"image","text":"📷 Photo","isHd":true}""").Content.IsHd);
        Assert.IsTrue(Convert("""{"id":"B","chatId":"c","mediaType":"video","text":"🎥 Video","isHd":true}""").Content.IsHd);
        Assert.IsFalse(Convert("""{"id":"C","chatId":"c","mediaType":"image","text":"📷 Photo"}""").Content.IsHd, "A bridge that doesn't send it means not HD.");
        Assert.IsFalse(Convert("""{"id":"D","chatId":"c","mediaType":"document","text":"📄 a.pdf","isHd":true}""").Content.IsHd);
        Assert.IsFalse(Convert("""{"id":"E","chatId":"c","mediaType":"image","text":"x","isHd":true,"isRevoked":true}""").Content.IsHd);

        static Message Convert(string json)
        {
            var dto = JsonSerializer.Deserialize("[" + json + "]", WhatsAppBridgeJsonContext.Default.ListNativeMessageDto)![0];
            return WhatsAppProvider.ConvertDtoToMessage(dto, "c")!;
        }
    }

    [TestMethod]
    public async Task SaveAsync_AnOlderCopy_NeverTakesAwayHdOrTheSentDetails()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), "PeopleTests-db-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            IDbContextFactory<PeopleDbContext> factory = new TestContextFactory($"Data Source={dbPath};Pooling=False");
            using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.EnsureCreatedAsync();
            }
            var chats = new ChatRepository(factory);
            var messages = new MessageRepository(factory);
            await chats.SaveAsync(new Chat { Id = ChatId, PlatformId = "WhatsApp", Title = "Test", LastMessageTime = DateTimeOffset.UtcNow });

            var preview = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
            await messages.SaveAsync(NewVideo(content =>
            {
                content.IsHd = true;
                content.ThumbnailData = preview;
                content.MediaWidth = 1080;
                content.MediaHeight = 1920;
                content.DurationSeconds = 42;
            }));
            // The bridge's copy: no HD mark, no raw preview, no size, no length.
            await messages.SaveAsync(NewVideo(_ => { }));

            var stored = await messages.GetByIdAsync("hd-video");
            Assert.IsNotNull(stored);
            Assert.IsTrue(stored.Content.IsHd);
            CollectionAssert.AreEqual(preview, stored.Content.ThumbnailData);
            Assert.AreEqual(1080, stored.Content.MediaWidth);
            Assert.AreEqual(1920, stored.Content.MediaHeight);
            Assert.AreEqual(42, stored.Content.DurationSeconds);
        }
        finally
        {
            foreach (var path in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
            {
                try { File.Delete(path); } catch (IOException) { }
            }
        }

        static Message NewVideo(Action<MessageContent> fill)
        {
            var content = new MessageContent { Type = MessageContentType.Video };
            fill(content);
            return new Message
            {
                Id = "hd-video",
                ChatId = ChatId,
                PlatformId = "WhatsApp",
                SenderId = "peer",
                Status = MessageStatus.Delivered,
                Timestamp = DateTimeOffset.UtcNow,
                Content = content,
            };
        }
    }

    private sealed class TestContextFactory(string connectionString) : IDbContextFactory<PeopleDbContext>
    {
        private readonly DbContextOptions<PeopleDbContext> _options = new DbContextOptionsBuilder<PeopleDbContext>()
            .UseSqlite(connectionString)
            .AddInterceptors(SqlitePragmaInterceptor.Instance)
            .Options;

        public PeopleDbContext CreateDbContext() => new(_options);
    }
}
