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
    [DataRow(true, true, true, "MediaDownloadUnavailableOwn")]
    [DataRow(true, false, false, "MediaDownloadUnavailableOwn")]
    [DataRow(false, true, true, "MediaDownloadUnavailableGroupNamed")]
    [DataRow(false, true, false, "MediaDownloadUnavailableGroup")]
    [DataRow(false, false, true, "MediaDownloadUnavailableNamed")]
    [DataRow(false, false, false, "MediaDownloadUnavailable")]
    public void FlyoutText_FitsWhoSentItAndWhere(bool isOutgoing, bool isGroup, bool hasName, string expectedKey)
    {
        Assert.AreEqual(expectedKey, MediaDownloadStrings.UnavailableTextKey(isOutgoing, isGroup, hasName));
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
