using System.Text;
using System.Text.Json;
using People.Core.Engine;
using People.Core.Helpers;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>The new core's received files in the app (plan-09 C3a), with made-up data (SEC-REL-03).</summary>
[TestClass]
public sealed class EngineMediaTests
{
    private const string Folder = @"C:\made-up\media";

    private static readonly Func<string, string> Text = key => key switch
    {
        "MediaKindPhoto" => "photo",
        "MediaKindVideo" => "video",
        "MediaKindFile" => "file",
        _ => key.StartsWith("MediaDownloadUnavailable", StringComparison.Ordinal) ? key + ":{0}:{1}" : key + ":{0}",
    };

    private static MediaRow Media(MediaState state = MediaState.Here, string? name = "12.jpg", long size = 1000, long side = 800) =>
        new(state, false, "image/jpeg", null, size, side, side, null, null, name);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [TestMethod]
    public void PathOf_GivesAFullPathOnlyForAPlainNameThatIsHere()
    {
        var media = new EngineMedia(new FakeEngine(), Folder);

        Assert.AreEqual(Path.Combine(Folder, "12.jpg"), media.PathOf(Media()));
        Assert.IsNull(media.PathOf(Media(MediaState.Remote)), "not downloaded");
        Assert.IsNull(media.PathOf(Media(name: @"..\..\evil.exe")), "a path is never followed (SEC-FILE-04)");
        Assert.IsNull(media.PathOf(Media(name: @"C:\other\12.jpg")), "nor a full path");
        Assert.IsNull(media.PathOf(Media(name: null)));
        Assert.IsNull(media.PathOf(null));
    }

    [TestMethod]
    public void Policy_PhotosAndStickersDownloadBySelfAndVideosWait()
    {
        Assert.IsTrue(EngineMedia.DownloadsBySelf(MessageKind.Image));
        Assert.IsTrue(EngineMedia.DownloadsBySelf(MessageKind.Sticker));
        Assert.IsFalse(EngineMedia.DownloadsBySelf(MessageKind.Video), "plan C3 decision 1");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(MessageKind.Document));
        Assert.IsTrue(EngineMedia.OpensInViewer(MessageKind.Video));
        Assert.IsFalse(EngineMedia.OpensInViewer(MessageKind.Sticker));
    }

    [TestMethod]
    public void MayDecode_RefusesPicturesTooLargeToDecode()
    {
        Assert.IsTrue(EngineMedia.MayDecode(Media()));
        Assert.IsFalse(EngineMedia.MayDecode(Media(size: EngineMedia.MaxPictureBytes + 1)), "SEC-FILE-08");
        Assert.IsFalse(EngineMedia.MayDecode(Media(side: EngineMedia.MaxPictureSide + 1)));
        Assert.IsFalse(EngineMedia.MayDecode(null));
    }

    [TestMethod]
    public void FailureText_TellsTheFailuresWorthTelling()
    {
        var photo = Msg(1, 1, kind: MessageKind.Image);

        Assert.AreEqual("MediaDownloadPhoneDidNotAnswer:{0}", EngineMedia.FailureText(photo, false, EngineError.NoAnswer, Text));
        Assert.AreEqual("MediaDownloadCopyCantBeOpened:photo", EngineMedia.FailureText(photo, false, EngineError.Unreadable, Text));
        StringAssert.Contains(EngineMedia.FailureText(photo, true, EngineError.Gone, Text), "photo");
        // C3a test: offline, the button came back too fast to read as an answer.
        Assert.AreEqual("MediaDownloadNoConnection:{0}", EngineMedia.FailureText(photo, false, EngineError.Network, Text));
        Assert.IsNull(EngineMedia.FailureText(photo, false, EngineError.Other, Text), "the button coming back says enough");
        Assert.IsNull(EngineMedia.FailureText(photo, false, EngineError.Cancelled, Text));
    }

    [TestMethod]
    public async Task DownloadAsync_DownloadsIntoTheFolder()
    {
        var engine = new FakeEngine();
        var media = new EngineMedia(engine, Folder);

        var path = await media.DownloadAsync(5);

        Assert.AreEqual(Path.Combine(Folder, "5.jpg"), path);
        Assert.IsTrue(media.Cancel(5));
        CollectionAssert.AreEqual(new long[] { 5 }, engine.Cancelled);
    }

    [TestMethod]
    public void ReadDownloaded_AcceptsOnlyAFullPath()
    {
        Assert.AreEqual(@"C:\made-up\media\5.jpg", EngineJson.ReadDownloaded("""{"path":"C:\\made-up\\media\\5.jpg"}"""));
        Assert.AreEqual(EngineError.InvalidResponse,
            Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadDownloaded("""{"path":"5.jpg"}""")).Error);
        Assert.AreEqual(EngineError.InvalidResponse,
            Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadDownloaded("""{"path":""}""")).Error);
    }

    [TestMethod]
    public void ReadEvents_ReadsDownloadProgressAndSkipsBadOnes()
    {
        var batch = Encoding.UTF8.GetBytes("""
            [{"type":"downloadProgress","messageId":"42","written":10,"total":100},
             {"type":"downloadProgress","messageId":"abc","written":1,"total":2},
             {"type":"downloadProgress","messageId":"-3","written":1,"total":2},
             {"type":"downloadProgress","messageId":"7","written":-1,"total":2}]
            """);

        var events = EngineJson.ReadEvents(batch);

        var progress = ((EngineEvent.Download)events.Single()).Progress;
        Assert.AreEqual(new DownloadProgress(42, 10, 100), progress);
    }

    [TestMethod]
    public async Task LinkAgainAsync_DeletesTheReceivedFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), "people-tests-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "1.jpg"), "made-up");
        try
        {
            var engine = new FakeEngine();
            using var store = new ChatListStore(engine);
            var lifetime = new EngineLifetime(engine, store, @"C:\made-up\engine", media: new EngineMedia(engine, folder));
            await lifetime.StartAsync();

            await lifetime.LinkAgainAsync();

            Assert.IsFalse(Directory.Exists(folder), "ARCH-DATA-18");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(MapService.Google, "https://www.google.com/maps/search/?api=1&query=52.52,13.405")]
    [DataRow(MapService.Bing, "https://www.bing.com/maps?cp=52.52~13.405&lvl=16&sp=point.52.52_13.405")]
    [DataRow(MapService.OpenStreetMap, "https://www.openstreetmap.org/?mlat=52.52&mlon=13.405#map=16/52.52/13.405")]
    public void MapLinks_ForEachService(MapService service, string expected)
    {
        Assert.AreEqual(new Uri(expected), MapLinks.For(service, 52.52, 13.405));
    }

    [TestMethod]
    public void MapLinks_RefusesNumbersThatAreNoPlaceAndDefaultsToGoogle()
    {
        Assert.IsNull(MapLinks.For(MapService.Google, 91, 0));
        Assert.IsNull(MapLinks.For(MapService.Google, 0, double.NaN));
        Assert.AreEqual(MapService.Google, MapLinks.Parse(null));
        Assert.AreEqual(MapService.Google, MapLinks.Parse("Somewhere"));
        Assert.AreEqual(MapService.Google, MapLinks.Parse("7"), "a number outside the list");
        Assert.AreEqual(MapService.Bing, MapLinks.Parse("Bing"));
    }

    [TestMethod]
    public void Link_IsAWebLinkWithItsRealHost()
    {
        var text = Msg(1, 1, text: "see https://example.com/a") with { Details = Json("""{"link":"https://xn--exmple-cua.com/a","title":"A page","description":"About it"}""") };

        var link = MessageText.Link(text)!;

        Assert.AreEqual("xn--exmple-cua.com", link.Host, "a look-alike name shows as what it is (SEC-FILE-05)");
        Assert.AreEqual("A page", link.Title);
        Assert.AreEqual("About it", link.Description);
        Assert.AreEqual("https", link.Link.Scheme);
    }

    [TestMethod]
    public void Link_RefusesOtherSchemesAndAddsHttpsToABareHost()
    {
        Assert.IsNull(MessageText.Link(Msg(1, 1) with { Details = Json("""{"link":"file:///C:/Windows/notepad.exe"}""") }));
        Assert.IsNull(MessageText.Link(Msg(1, 1) with { Details = Json("""{"link":"ms-settings:privacy"}""") }));
        Assert.IsNull(MessageText.Link(Msg(1, 1) with { Details = Json("""{"title":"no link"}""") }));
        Assert.AreEqual("https://example.com/", MessageText.Link(Msg(1, 1) with { Details = Json("""{"link":"example.com"}""") })!.Link.ToString());
    }

    [TestMethod]
    public void Place_ReadsTheNumbersOfALocation()
    {
        var place = Msg(1, 1, kind: MessageKind.Location) with { Details = Json("""{"latitude":52.52,"longitude":13.405,"name":"A park"}""") };

        Assert.AreEqual((52.52, 13.405), MessageText.Place(place));
        Assert.IsNull(MessageText.Place(place with { Details = Json("""{"name":"no numbers"}""") }));
        Assert.IsNull(MessageText.Place(Msg(1, 1) with { Details = Json("""{"latitude":1,"longitude":2}""") }), "only a location");
    }
}
