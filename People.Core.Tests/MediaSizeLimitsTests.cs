using System.Globalization;
using People.Core.Helpers;
using People.Core.Models;

namespace People.Core.Tests;

[TestClass]
public sealed class MediaSizeLimitsTests
{
    private const long Mib = 1024 * 1024;
    private static readonly MediaSizeLimits s_limits = new(16 * Mib, 64 * Mib, 16 * Mib, 2048 * Mib);

    [TestMethod]
    public void Check_LetsFilesWithinTheirTypeLimitThrough()
    {
        Assert.AreEqual(AttachmentSizeCheck.Fits, s_limits.Check(MessageContentType.Video, 50 * Mib));
        Assert.AreEqual(AttachmentSizeCheck.Fits, s_limits.Check(MessageContentType.Video, 64 * Mib));
        Assert.AreEqual(AttachmentSizeCheck.Fits, s_limits.Check(MessageContentType.Document, 2048 * Mib));
    }

    [TestMethod]
    public void Check_OffersADocumentForMediaOverItsLimit()
    {
        // The 302 MB video from the 2026-12-09 retest.
        Assert.AreEqual(AttachmentSizeCheck.SendAsDocument, s_limits.Check(MessageContentType.Video, 302 * Mib));
        Assert.AreEqual(AttachmentSizeCheck.SendAsDocument, s_limits.Check(MessageContentType.Image, 16 * Mib + 1));
        Assert.AreEqual(AttachmentSizeCheck.SendAsDocument, s_limits.Check(MessageContentType.Audio, 20 * Mib));
    }

    [TestMethod]
    public void Check_RefusesAnythingOverTheDocumentLimit()
    {
        Assert.AreEqual(AttachmentSizeCheck.TooLarge, s_limits.Check(MessageContentType.Video, 2048 * Mib + 1));
        Assert.AreEqual(AttachmentSizeCheck.TooLarge, s_limits.Check(MessageContentType.Document, 3000 * Mib));
    }

    [TestMethod]
    public void TryParse_ReadsTheBridgePayload()
    {
        var json = $$"""{"image":{{16 * Mib}},"video":{{100 * Mib}},"audio":{{16 * Mib}},"document":{{2048 * Mib}}}""";
        Assert.IsTrue(MediaSizeLimits.TryParse(json, 2048 * Mib, out var limits));
        Assert.AreEqual(new MediaSizeLimits(16 * Mib, 100 * Mib, 16 * Mib, 2048 * Mib), limits);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("""{"image":1,"video":1,"audio":1}""")] // missing document
    [DataRow("""{"image":0,"video":1,"audio":1,"document":1}""")] // not positive
    [DataRow("""{"image":-1,"video":1,"audio":1,"document":1}""")]
    [DataRow("""{"image":"1","video":1,"audio":1,"document":1}""")] // not a number
    [DataRow("""{"image":1.5,"video":1,"audio":1,"document":2}""")] // not whole
    [DataRow("""{"image":1,"video":5,"audio":1,"document":2}""")] // media above document
    [DataRow("""{"image":1,"video":1,"audio":1,"document":9999999999999}""")] // above the cap
    public void TryParse_RejectsAnythingElse(string? json)
    {
        Assert.IsFalse(MediaSizeLimits.TryParse(json, 2048 * Mib, out var limits));
        Assert.IsNull(limits);
    }

    [TestMethod]
    public void FormatSize_UsesTheLargestWholeUnit()
    {
        var c = CultureInfo.InvariantCulture;
        Assert.AreEqual("64 MB", MediaSizeLimits.FormatSize(64 * Mib, c));
        Assert.AreEqual("2 GB", MediaSizeLimits.FormatSize(2048 * Mib, c));
        Assert.AreEqual("2.4 GB", MediaSizeLimits.FormatSize((long)(2.4 * 1024 * Mib), c));
        Assert.AreEqual("302 MB", MediaSizeLimits.FormatSize(302 * Mib, c));
        Assert.AreEqual("512 bytes", MediaSizeLimits.FormatSize(512, c));
    }

    [TestMethod]
    public void VideoThumbnail_LivesInAppStorageNotBesideTheVideo()
    {
        var video = Path.Combine(Path.GetTempPath(), "Videos", "holiday.mp4");
        var thumb = VideoThumbnailCache.PathFor(video);

        Assert.AreEqual(VideoThumbnailCache.Root, Path.GetDirectoryName(thumb));
        Assert.AreNotEqual(Path.GetDirectoryName(video), Path.GetDirectoryName(thumb));
        Assert.IsFalse(thumb.Contains("holiday", StringComparison.OrdinalIgnoreCase), "the name reveals nothing about the file");
        Assert.AreEqual(thumb, VideoThumbnailCache.PathFor(video.ToUpperInvariant()), "Windows paths are case-insensitive");
        Assert.AreNotEqual(thumb, VideoThumbnailCache.PathFor(Path.Combine(Path.GetTempPath(), "Videos", "other.mp4")));
    }
}

[TestClass]
public sealed class EffectiveImagePathTests
{
    [TestMethod]
    public void DocumentsAndAudioNeverPointAnImageAtTheirFile()
    {
        // A real file, so the "file exists" checks can't be what hides it.
        var path = Path.Combine(Path.GetTempPath(), "PeopleTests-" + Guid.NewGuid().ToString("N") + ".mkv");
        File.WriteAllBytes(path, new byte[16]);
        try
        {
            var doc = new MessageContent { Type = MessageContentType.Document, LocalFilePath = path, MediaUrl = path };
            Assert.IsNull(doc.EffectiveImagePath, "a 302 MB .mkv sent as a document was decoded as an image");

            var audio = new MessageContent { Type = MessageContentType.Audio, LocalFilePath = path };
            Assert.IsNull(audio.EffectiveImagePath);

            var docWithThumb = new MessageContent { Type = MessageContentType.Document, LocalFilePath = path, ThumbnailUrl = "data:image/jpeg;base64,AAAA" };
            Assert.AreEqual("data:image/jpeg;base64,AAAA", docWithThumb.EffectiveImagePath);

            var photo = new MessageContent { Type = MessageContentType.Image, LocalFilePath = path };
            Assert.AreEqual(path, photo.EffectiveImagePath);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

[TestClass]
public sealed class MessageNotSentTests
{
    [TestMethod]
    public void IsNotSent_OnlyForFailedOutgoingMessages()
    {
        var msg = new Message { IsOutgoing = true, Status = MessageStatus.Sending };
        Assert.IsFalse(msg.IsNotSent);

        var raised = new List<string?>();
        msg.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        msg.Status = MessageStatus.Failed;
        Assert.IsTrue(msg.IsNotSent);
        CollectionAssert.Contains(raised, nameof(Message.IsNotSent), "the bubble updates when a send fails");

        Assert.IsFalse(new Message { IsOutgoing = false, Status = MessageStatus.Failed }.IsNotSent);
    }
}
