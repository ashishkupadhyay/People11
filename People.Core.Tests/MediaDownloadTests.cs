using People.Core.Helpers;
using People.Core.Models;
using People.Interop;
using People.Providers.WhatsApp;

namespace People.Core.Tests;

/// <summary>
/// A received file that couldn't be downloaded (plan-02 stage 2d, UX-CHAT-34): which failures
/// can be retried, and what the bubble and its flyout say.
/// </summary>
[TestClass]
public sealed class MediaDownloadTests
{
    [TestMethod]
    public void NotFound_MeansTheFileIsGone()
    {
        Assert.AreEqual(MediaDownloadFailure.Unavailable, WhatsAppProvider.DownloadFailureFor(BridgeStatus.NotFound));
    }

    [TestMethod]
    public void Timeout_MeansThePhoneDidNotAnswer()
    {
        // The bridge returns it only when the phone, asked to send the file again, stays silent for 35 s.
        Assert.AreEqual(MediaDownloadFailure.PhoneDidNotAnswer, WhatsAppProvider.DownloadFailureFor(BridgeStatus.Timeout));
    }

    [TestMethod]
    public void Remote_MeansThePhonesCopyCantBeOpened()
    {
        // The bridge returns it only when the copy the phone sent again fails its MAC under the
        // message's key (2d retest 4); the user is told, since another try gets the same.
        Assert.AreEqual(MediaDownloadFailure.CopyCantBeOpened, WhatsAppProvider.DownloadFailureFor(BridgeStatus.Remote));
        Assert.IsTrue(MediaDownloadResult.Failed(MediaDownloadFailure.CopyCantBeOpened).NeedsTelling);
    }

    [TestMethod]
    [DataRow(BridgeStatus.Busy)]
    [DataRow(BridgeStatus.Network)]
    [DataRow(BridgeStatus.Cancelled)]
    [DataRow(BridgeStatus.Io)]
    public void OtherFailures_CanBeTriedAgain(BridgeStatus status)
    {
        Assert.AreEqual(MediaDownloadFailure.TryAgain, WhatsAppProvider.DownloadFailureFor(status));
        Assert.IsFalse(MediaDownloadResult.Failed(WhatsAppProvider.DownloadFailureFor(status)).NeedsTelling);
    }

    [TestMethod]
    public void Result_IsASuccessOnlyWithAPath()
    {
        Assert.IsTrue(MediaDownloadResult.Success(@"C:\media\a.jpg").IsSuccess);
        Assert.AreEqual(MediaDownloadFailure.None, MediaDownloadResult.Success(@"C:\media\a.jpg").Failure);
        Assert.IsFalse(MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain).IsSuccess);
        Assert.IsNull(MediaDownloadResult.Failed(MediaDownloadFailure.Unavailable).Path);
    }


    [TestMethod]
    [DataRow(MediaDownloadFailure.CopyCantBeOpened, false, true, "MediaDownloadNotOnThisPc")]
    [DataRow(MediaDownloadFailure.CopyCantBeOpened, true, false, "MediaDownloadNotOnThisPc")]
    [DataRow(MediaDownloadFailure.Unavailable, false, true, "MediaDownloadGoneAskSender")]
    [DataRow(MediaDownloadFailure.Unavailable, false, false, "MediaDownloadGoneAskTheSender")]
    [DataRow(MediaDownloadFailure.Unavailable, true, false, "MediaDownloadGoneOwn")]
    [DataRow(MediaDownloadFailure.PhoneDidNotAnswer, false, true, "MediaDownloadPhoneDidNotAnswer")]
    [DataRow(MediaDownloadFailure.TryAgain, false, true, null)]
    [DataRow(MediaDownloadFailure.None, false, true, null)]
    public void TextKey_OneTextPerKindOfFailure(MediaDownloadFailure failure, bool isOwn, bool hasSenderName, string? expected)
    {
        Assert.AreEqual(expected, MediaDownloadStrings.TextKey(failure, isOwn, hasSenderName));
    }

    [TestMethod]
    [DataRow(MediaDownloadFailure.Unavailable, true)]
    [DataRow(MediaDownloadFailure.CopyCantBeOpened, true)]
    [DataRow(MediaDownloadFailure.PhoneDidNotAnswer, false)]
    [DataRow(MediaDownloadFailure.TryAgain, false)]
    [DataRow(MediaDownloadFailure.None, false)]
    public void OnlyFailuresAnotherTryWouldRepeat_AreRemembered(MediaDownloadFailure failure, bool remembered)
    {
        // The phone that didn't answer may answer later, so only "gone" and "can't be opened" stick.
        var memory = new KnownDownloadFailures();
        memory.Record("ABC123", MediaDownloadResult.Failed(failure));

        Assert.AreEqual(remembered, KnownDownloadFailures.IsLasting(failure));
        Assert.AreEqual(remembered ? failure : MediaDownloadFailure.None, memory.For("ABC123"));
    }

    [TestMethod]
    public void ARememberedFailure_IsForThatMessageOnly()
    {
        var memory = new KnownDownloadFailures();
        memory.Record("ABC123", MediaDownloadResult.Failed(MediaDownloadFailure.CopyCantBeOpened));

        Assert.AreEqual(MediaDownloadFailure.CopyCantBeOpened, memory.For("ABC123"));
        Assert.AreEqual(MediaDownloadFailure.None, memory.For("abc123"), "message IDs are compared exactly");
        Assert.AreEqual(MediaDownloadFailure.None, memory.For("XYZ789"));
        Assert.AreEqual(MediaDownloadFailure.None, memory.For(null));
        Assert.AreEqual(MediaDownloadFailure.None, memory.For(""));
    }

    [TestMethod]
    public void ALaterOutcome_ReplacesTheRememberedOne()
    {
        var memory = new KnownDownloadFailures();
        memory.Record("ABC123", MediaDownloadResult.Failed(MediaDownloadFailure.Unavailable));
        memory.Record("ABC123", MediaDownloadResult.Success(@"C:\media\a.jpg"));
        Assert.AreEqual(MediaDownloadFailure.None, memory.For("ABC123"));

        memory.Record("ABC123", MediaDownloadResult.Failed(MediaDownloadFailure.CopyCantBeOpened));
        Assert.AreEqual(MediaDownloadFailure.CopyCantBeOpened, memory.For("ABC123"));
    }

    [TestMethod]
    public void SignOut_ForgetsEveryMessage()
    {
        var memory = new KnownDownloadFailures();
        memory.Record("ABC123", MediaDownloadResult.Failed(MediaDownloadFailure.Unavailable));
        memory.Record("XYZ789", MediaDownloadResult.Failed(MediaDownloadFailure.CopyCantBeOpened));
        memory.Record(null, MediaDownloadResult.Failed(MediaDownloadFailure.Unavailable));

        memory.Clear();

        Assert.AreEqual(MediaDownloadFailure.None, memory.For("ABC123"));
        Assert.AreEqual(MediaDownloadFailure.None, memory.For("XYZ789"));
    }

    [TestMethod]
    [DataRow(MessageContentType.Image, "MediaKindPhoto")]
    [DataRow(MessageContentType.Video, "MediaKindVideo")]
    [DataRow(MessageContentType.Audio, "MediaKindAudio")]
    [DataRow(MessageContentType.Document, "MediaKindFile")]
    public void FlyoutText_NamesTheKindOfFile(MessageContentType type, string expectedKey)
    {
        Assert.AreEqual(expectedKey, MediaDownloadStrings.KindKey(type));
    }
}
