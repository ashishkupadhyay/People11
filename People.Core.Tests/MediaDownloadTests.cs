using System.ComponentModel;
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
    [DataRow(BridgeStatus.Timeout)]
    [DataRow(BridgeStatus.Network)]
    [DataRow(BridgeStatus.Cancelled)]
    [DataRow(BridgeStatus.Remote)]
    [DataRow(BridgeStatus.Io)]
    public void OtherFailures_CanBeTriedAgain(BridgeStatus status)
    {
        Assert.AreEqual(MediaDownloadFailure.TryAgain, WhatsAppProvider.DownloadFailureFor(status));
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
    public void Caption_SaysSelectToTryAgainOnlyWhenARetryCanWork()
    {
        Assert.AreEqual("MediaDownloadFailedTryAgain", MediaDownloadStrings.CaptionKey(MediaDownloadFailure.TryAgain));
        Assert.AreEqual("MediaDownloadFailed", MediaDownloadStrings.CaptionKey(MediaDownloadFailure.Unavailable));
        Assert.IsNull(MediaDownloadStrings.CaptionKey(MediaDownloadFailure.None));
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

    [TestMethod]
    public void DownloadFailure_RaisesTheCaptionsChange()
    {
        var content = new MessageContent { Type = MessageContentType.Image };
        var changed = new List<string?>();
        ((INotifyPropertyChanged)content).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        content.DownloadFailure = MediaDownloadFailure.TryAgain;

        Assert.IsTrue(content.HasDownloadFailure);
        CollectionAssert.Contains(changed, nameof(MessageContent.DownloadFailure));
        CollectionAssert.Contains(changed, nameof(MessageContent.HasDownloadFailure));

        changed.Clear();
        content.DownloadFailure = MediaDownloadFailure.TryAgain;
        Assert.IsEmpty(changed, "the same value raises nothing");
    }
}
