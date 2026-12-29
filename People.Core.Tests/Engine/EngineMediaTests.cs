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
        _ => key + ":{0}:{1}",
    };

    private static MediaRow Media(MediaState state = MediaState.Here, string? name = "12.jpg", long size = 1000, long side = 800) =>
        new(state, false, "image/jpeg", null, size, side, side, null, null, name);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [TestMethod]
    public void FailedForGood_OnlyTheTwoTheCoreRemembers_AndTryAgainOnlyWhenTheBarsAnswerIsNotFinal()
    {
        Assert.IsTrue(EngineMedia.FailedForGood(Media(MediaState.Expired)));
        Assert.IsTrue(EngineMedia.FailedForGood(Media(MediaState.Unreadable)), "C3b retest 3: never tried by itself");
        Assert.IsFalse(EngineMedia.FailedForGood(Media(MediaState.Failed)), "a failed network passes");
        Assert.IsFalse(EngineMedia.FailedForGood(Media(MediaState.Remote)));
        Assert.IsFalse(EngineMedia.FailedForGood(null));

        Assert.IsFalse(EngineMedia.MayTryAgain(EngineError.Gone), "final: nobody has the file");
        Assert.IsFalse(EngineMedia.MayTryAgain(EngineError.Unreadable), "final: a click asks again after 30 days");
        Assert.IsTrue(EngineMedia.MayTryAgain(EngineError.NoAnswer), "the phone may answer this time");
        Assert.IsFalse(EngineMedia.MayTryAgain(EngineError.Network), "its words say to try again once connected");
    }

    [TestMethod]
    public async Task DownloadAsync_PassesTheUsersTryAgainToTheCore()
    {
        var engine = new FakeEngine();
        var media = new EngineMedia(engine, Folder);

        await media.DownloadAsync(5);
        await media.DownloadAsync(6, again: true);

        CollectionAssert.AreEqual(new long[] { 6 }, engine.AskedAgain);
    }

    [TestMethod]
    public void PathOf_GivesAFullPathOnlyForAPlainNameThatIsHere()
    {
        var media = new EngineMedia(new FakeEngine(), Folder);

        Assert.AreEqual(Path.Combine(Folder, "12.jpg"), media.PathOf(Media()));
        Assert.IsNull(media.PathOf(Media(MediaState.Remote)), "not downloaded");
        Assert.IsNull(media.PathOf(Media(name: @"..\..\evil.exe")), "a path is never followed (SEC-FILE-04)");
        Assert.IsNull(media.PathOf(Media(name: @"C:\other\12.jpg")), "nor a full path");
        Assert.IsNull(media.PathOf(Media(name: null)));
        Assert.IsNull(media.PathOf((MediaRow?)null));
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
    public void Policy_FollowsSettingsAutoDownloadSwitchesForPhotosAndVideos()
    {
        var asked = new List<string>();
        Func<string, bool, bool> Settings(bool photos, bool videos) => (key, fallback) =>
        {
            asked.Add(key);
            return key == EngineMedia.AutoPhotosSetting ? photos : key == EngineMedia.AutoVideosSetting ? videos : fallback;
        };

        Assert.IsFalse(EngineMedia.DownloadsBySelf(MessageKind.Image, Settings(photos: false, videos: false)), "photos off in Settings");
        Assert.IsTrue(EngineMedia.DownloadsBySelf(MessageKind.Video, Settings(photos: false, videos: true)), "videos on in Settings");
        Assert.IsTrue(EngineMedia.DownloadsBySelf(MessageKind.Image, (_, fallback) => fallback), "photos on by default");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(MessageKind.Video, (_, fallback) => fallback), "videos off by default");
        Assert.IsTrue(EngineMedia.DownloadsBySelf(MessageKind.Voice, Settings(photos: false, videos: false)), "voice notes always come");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(MessageKind.Document, Settings(photos: true, videos: true)), "by kind alone, documents wait for a click");
        CollectionAssert.AreEqual(new[] { EngineMedia.AutoPhotosSetting, EngineMedia.AutoVideosSetting }, asked.ToArray());
    }

    [TestMethod]
    public void Policy_DocumentsFollowTheirSwitchUpToTheLimitAndNeverARiskyType()
    {
        static MessageRow Document(string? name, long? size) => FakeEngine.Msg(1, 1_000) with
        {
            Kind = MessageKind.Document,
            Text = null,
            Media = new MediaRow(MediaState.Remote, false, "application/pdf", name, size, null, null, null, null, null),
        };
        Func<string, bool, bool> Documents(bool on) => (key, fallback) => key == EngineMedia.AutoDocumentsSetting ? on : fallback;

        Assert.IsTrue(EngineMedia.DownloadsBySelf(Document("made-up.pdf", 300_000), (_, fallback) => fallback), "Documents is ticked by default");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.pdf", 300_000), Documents(on: false)), "Documents unticked");
        Assert.IsTrue(EngineMedia.DownloadsBySelf(Document("made-up.pdf", EngineMedia.MaxAutoDocumentBytes), Documents(on: true)), "at the limit");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.pdf", EngineMedia.MaxAutoDocumentBytes + 1), Documents(on: true)), "over the limit");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.pdf", null), Documents(on: true)), "no size given");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.exe", 300_000), Documents(on: true)), "a type People never opens (SEC-FILE-03)");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.exe. ", 300_000), Documents(on: true)), "nor one hidden behind a trailing dot");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.pdf", 300_000) with { Media = null }, Documents(on: true)), "no file");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(Document("made-up.pdf", 300_000).Kind), "by kind alone, as in tests, a document waits");

        // The other kinds keep their own switches.
        var photo = Document(null, 300_000) with { Kind = MessageKind.Image };
        Assert.IsFalse(EngineMedia.DownloadsBySelf(photo, (key, fallback) => key == EngineMedia.AutoPhotosSetting ? false : fallback));
        Assert.IsFalse(EngineMedia.DownloadsBySelf(photo with { Kind = MessageKind.Audio }, Documents(on: true)), "audio files wait");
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

        // Every text gets the kind and the sender's name; only "ask the sender" shows the name.
        var shown = ChatRowText.PersonName(photo.Sender);
        Assert.IsNotNull(shown);
        Assert.AreEqual($"MediaDownloadPhoneDidNotAnswer:photo:{shown}", EngineMedia.FailureText(photo, EngineError.NoAnswer, Text));
        // A copy this PC can't open: the phone has it (Ashish, 26 Dec).
        Assert.AreEqual($"MediaDownloadNotOnThisPc:photo:{shown}", EngineMedia.FailureText(photo, EngineError.Unreadable, Text));
        // The phone said it no longer has it, which isn't always right: the phone first, then the sender,
        // by the name a bubble shows, in a group the one who sent it.
        Assert.AreEqual($"MediaDownloadGoneAskSender:photo:{shown}", EngineMedia.FailureText(photo, EngineError.Gone, Text));
        var unnamed = photo with { Sender = new PersonRow(5, "4922222@s.whatsapp.net", null, false) };
        Assert.AreEqual($"MediaDownloadGoneAskSender:photo:{ChatRowText.PersonName(unnamed.Sender)}", EngineMedia.FailureText(unnamed, EngineError.Gone, Text), "no name: the number");
        Assert.AreEqual("MediaDownloadGoneAskTheSender:video:", EngineMedia.FailureText(Msg(2, 1, kind: MessageKind.Video) with { Sender = new PersonRow(6, null, null, false) }, EngineError.Gone, Text));
        Assert.AreEqual("MediaDownloadGoneOwn:photo:", EngineMedia.FailureText(photo with { Sender = new PersonRow(0, null, null, false) }, EngineError.Gone, Text));
        // C3a test: offline, the button came back too fast to read as an answer.
        Assert.AreEqual("MediaDownloadNoConnection:{0}:{1}", EngineMedia.FailureText(photo, EngineError.Network, Text));
        Assert.IsNull(EngineMedia.FailureText(photo, EngineError.Other, Text), "the button coming back says enough");
        Assert.IsNull(EngineMedia.FailureText(photo, EngineError.Cancelled, Text));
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
    public void PathOfPreview_GivesAFullPathOnlyForAPlainNameThatIsHere()
    {
        var media = new EngineMedia(new FakeEngine(), Folder);

        Assert.AreEqual(Path.Combine(Folder, "12.preview.jpg"), media.PathOf(new SharpPreviewRow(MediaState.Here, 1200, 630, "12.preview.jpg")));
        Assert.IsNull(media.PathOf(new SharpPreviewRow(MediaState.Remote, 1200, 630, null)));
        Assert.IsNull(media.PathOf(new SharpPreviewRow(MediaState.Here, 1200, 630, @"..\12.preview.jpg")), "only a plain name (SEC-FILE-04)");
        Assert.IsNull(media.PathOf((SharpPreviewRow?)null));
    }

    [TestMethod]
    [DataRow(1200L, 630L, 0, 0, true, DisplayName = "A larger wide preview goes across the top")]
    [DataRow(0L, 0L, 0, 0, true, DisplayName = "A larger preview of unknown sides too")]
    [DataRow(400L, 600L, 0, 0, true, DisplayName = "A tall one too, as on Android (D2 test: a reel)")]
    public void IsWideCard_FollowsTheLargerPreview(long width, long height, int smallWidth, int smallHeight, bool wide)
    {
        var preview = new SharpPreviewRow(MediaState.Remote, width == 0 ? null : width, height == 0 ? null : height, null);

        Assert.AreEqual(wide, EngineMedia.IsWideCard(preview, smallWidth, smallHeight));
    }

    [TestMethod]
    [DataRow(300, 160, true, DisplayName = "A small picture wide enough fills the card")]
    [DataRow(140, 100, false, DisplayName = "A narrow one sits at the side, as on Android")]
    [DataRow(240, 300, true, DisplayName = "A tall one wide enough too (D2 test)")]
    public void IsWideCard_WithoutALargerPreviewFollowsTheSmallPicture(int smallWidth, int smallHeight, bool wide)
    {
        Assert.AreEqual(wide, EngineMedia.IsWideCard(null, smallWidth, smallHeight));
        Assert.AreEqual(wide, EngineMedia.IsWideCard(new SharpPreviewRow(MediaState.Expired, 1200, 630, null), smallWidth, smallHeight),
            "a preview WhatsApp no longer has counts as none");
    }

    [TestMethod]
    [DataRow("www.example.com", "example.com")]
    [DataRow("WWW.example.com", "example.com")]
    [DataRow("example.com", "example.com")]
    [DataRow("wwwexample.com", "wwwexample.com")]
    [DataRow("www.", "www.")]
    public void Site_LeavesOutWww(string host, string site)
    {
        Assert.AreEqual(site, EngineMedia.Site(host));
    }

    [TestMethod]
    public void IsOnlyLink_IsTrueOnlyForWordsThatAreTheLink()
    {
        var details = Json("""{"link":"https://example.com/a","title":"A page"}""");

        Assert.IsTrue(MessageText.IsOnlyLink(Msg(1, 1, text: " https://example.com/a ") with { Details = details }));
        Assert.IsFalse(MessageText.IsOnlyLink(Msg(1, 1, text: "see https://example.com/a") with { Details = details }), "other words stay");
        Assert.IsFalse(MessageText.IsOnlyLink(Msg(1, 1, text: "https://example.com/a")), "no preview: the words are all there is");
    }

    [TestMethod]
    public async Task PreviewAsync_AsksTheCoreForTheMessagesPreviewInTheFolder()
    {
        var engine = new FakeEngine();
        var media = new EngineMedia(engine, Folder);

        var path = await media.PreviewAsync(12);

        Assert.AreEqual(Path.Combine(Folder, "12.preview.jpg"), path);
        CollectionAssert.AreEqual(new long[] { 12 }, engine.Previews);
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
