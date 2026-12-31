using People.Core.Engine;
using People.ViewModels.Engine;

namespace People.AppTests;

/// <summary>
/// What a bubble shows of its file (UX-CHAT-40, UX-CHAT-118): the "no test" rows of the d15 video test
/// in confirmed-behaviour.md. Made-up messages and files only.
/// </summary>
[TestClass]
public sealed class MessageFileStateTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "people-app-tests-" + Guid.NewGuid().ToString("N"));

    [ClassInitialize]
    public static void MakeFolder(TestContext _) => Directory.CreateDirectory(Folder);

    [ClassCleanup]
    public static void DeleteFolder() => Directory.Delete(Folder, recursive: true);

    private static MessageRow OwnVideo(long id, MessageAck ack, long? sendError = null) =>
        new(id, $"3EB0{id}", 1_000, TimeSource.WhatsApp, MessageKind.Video, null, null, null, null, 0, ack, sendError, 0, 0,
            false, false, true, new PersonRow(0, null, null, true), null,
            new MediaRow(MediaState.Remote, false, "video/mp4", null, 60_000, 1280, 720, 3_000, null, null), null, []);

    private static MessageItemViewModel Item(MessageRow row, FakeMessageItemHost host) =>
        new(new ConversationEntry(EntryKind.Message, row.Id, row), new ConversationContext(false, TimeZoneInfo.Utc, new DateOnly(2026, 12, 31)), host);

    [UITestMethod]
    public void AnOwnFileThatNeverReachedTheServer_NeverShowsDownload()
    {
        // d14 test: after Cancel the bubble showed Download, and then "Can't be downloaded on this PC".
        var item = Item(OwnVideo(1, MessageAck.Pending, sendError: 1), new FakeMessageItemHost(Folder));

        Assert.AreEqual(FileShow.Missing, item.File);
        Assert.IsFalse(item.ShowPill);
    }

    [UITestMethod]
    public void AnOwnVideoCancelledWhileItsCopiesAreMade_KeepsItsFileAndShowsTryAgain()
    {
        var file = Path.Combine(Folder, "made-up.mp4");
        File.WriteAllBytes(file, [0, 0, 0, 24]);
        var host = new FakeMessageItemHost(Folder);
        host.Media.Preparing(2, file, null);

        var item = Item(OwnVideo(2, MessageAck.Pending, sendError: 1), host);

        Assert.AreEqual(FileShow.Here, item.File);
        Assert.IsTrue(item.ShowsRetry);
        Assert.IsFalse(item.ShowPill);
    }

    [UITestMethod]
    public void AnOwnVideoBeingPrepared_SaysSoUnderItsRing_ThenHowMuchWent()
    {
        // 31 Dec: "Preparing the video to send in HD…" stood under the message box, unseen; the ring looked
        // like a slow upload. The pill under the ring says it now (UX-CHAT-32).
        var file = Path.Combine(Folder, "made-up-prepared.mp4");
        File.WriteAllBytes(file, [0, 0, 0, 24]);
        var host = new FakeMessageItemHost(Folder);
        host.Media.Preparing(4, file, null);
        var row = OwnVideo(4, MessageAck.Pending) with { Media = OwnVideo(4, MessageAck.Pending).Media! with { Uploading = true } };

        var item = Item(row, host);
        Assert.AreEqual(FileShow.Uploading, item.File);
        Assert.AreEqual("Preparing…", item.TransferText, "from the start");

        item.SetUploadProgress(UploadPhase.Copying, 37, 100);
        Assert.AreEqual("Preparing… 37%", item.TransferText, "while its copies are made");

        item.SetUploadProgress(UploadPhase.Preparing, 0, 0);
        Assert.AreEqual("Preparing…", item.TransferText, "while the core makes its encrypted copy");

        item.SetUploadProgress(UploadPhase.Uploading, 1_000_000, 4_000_000);
        Assert.AreEqual($"{MessageText.Size(1_000_000)} of {MessageText.Size(4_000_000)}", item.TransferText, "then how much went");
    }

    [UITestMethod]
    public void SomeoneElsesVideoNotHereYet_ShowsDownload()
    {
        var row = OwnVideo(3, MessageAck.Server) with { Sender = new PersonRow(7, "491111@s.whatsapp.net", "Ana Silva", true) };

        var item = Item(row, new FakeMessageItemHost(Folder));

        Assert.AreEqual(FileShow.Pill, item.File);
        Assert.IsTrue(item.ShowPill);
    }
}