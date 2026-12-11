using People.Core.Models;

namespace People.Core.Tests;

/// <summary>
/// The upload ring of a media message the user sends (plan-02 stage 2b, UX-CHAT-32): what it
/// shows in each state, and that it never reads 100 % before the server has the file.
/// </summary>
[TestClass]
public sealed class MediaUploadTests
{
    [TestMethod]
    public void Percent_IsTheShareSentAndStopsAt99()
    {
        Assert.AreEqual(42.0, new MediaUploadProgress("M", MediaUploadState.Uploading, 42, 100).Percent, 1e-9);
        Assert.AreEqual(99.0, new MediaUploadProgress("M", MediaUploadState.Uploading, 100, 100).Percent, 1e-9);
        Assert.AreEqual(99.0, new MediaUploadProgress("M", MediaUploadState.Uploading, 150, 100).Percent, 1e-9);
        Assert.AreEqual(0.0, new MediaUploadProgress("M", MediaUploadState.Uploading, 10, 0).Percent, 1e-9);
    }

    [TestMethod]
    [DataRow(MediaUploadState.None)]
    [DataRow(MediaUploadState.Preparing)]
    [DataRow(MediaUploadState.Waiting)]
    [DataRow(MediaUploadState.Uploaded)]
    public void Percent_IsZeroOutsideUploading(MediaUploadState state)
    {
        Assert.AreEqual(0.0, new MediaUploadProgress("M", state, 50, 100).Percent, 1e-9);
    }

    [TestMethod]
    public void OnlyWaitingPreparingAndUploadingShowTheRing()
    {
        Assert.IsTrue(MediaUploadProgress.IsActiveState(MediaUploadState.Waiting));
        Assert.IsTrue(MediaUploadProgress.IsActiveState(MediaUploadState.Preparing));
        Assert.IsTrue(MediaUploadProgress.IsActiveState(MediaUploadState.Uploading));
        Assert.IsFalse(MediaUploadProgress.IsActiveState(MediaUploadState.None));
        Assert.IsFalse(MediaUploadProgress.IsActiveState(MediaUploadState.Uploaded));
    }

    [TestMethod]
    public void TheBubbleIsIndeterminateUntilBytesAreCounted()
    {
        var content = new MessageContent { Type = MessageContentType.Video };

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Preparing, 0, 0));
        Assert.IsTrue(content.IsUploading);
        Assert.IsTrue(content.IsUploadIndeterminate);

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Uploading, 0, 300));
        Assert.IsTrue(content.IsUploadIndeterminate, "no bytes yet");

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Uploading, 126, 300));
        Assert.IsFalse(content.IsUploadIndeterminate);
        Assert.AreEqual(42.0, content.UploadProgress, 1e-9);
        Assert.AreEqual((126L, 300L), (content.UploadSentBytes, content.UploadTotalBytes));

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Waiting, 0, 0));
        Assert.IsTrue(content.IsUploading, "a stopped try waits for the next with Cancel still there");
        Assert.IsTrue(content.IsUploadIndeterminate);
        Assert.AreEqual(0L, content.UploadTotalBytes, "no size text while waiting");

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Uploaded, 0, 0));
        Assert.IsFalse(content.IsUploading);
    }

    [TestMethod]
    public void ApplyUpload_RaisesOnlyWhatChanged()
    {
        var content = new MessageContent { Type = MessageContentType.Image };
        var changed = new List<string?>();
        content.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Uploading, 10, 100));
        CollectionAssert.IsSubsetOf(
            new[] { nameof(MessageContent.UploadState), nameof(MessageContent.IsUploading), nameof(MessageContent.UploadProgress), nameof(MessageContent.IsUploadIndeterminate) },
            changed);

        changed.Clear();
        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Uploading, 10, 100));
        Assert.IsEmpty(changed, "the same report again changes nothing");

        content.ApplyUpload(new MediaUploadProgress("M", MediaUploadState.Uploading, 20, 100));
        Assert.DoesNotContain(nameof(MessageContent.IsUploading), changed);
        Assert.Contains(nameof(MessageContent.UploadProgress), changed);
    }

    [TestMethod]
    public void FormatSize_MatchesTheBubblesSizes()
    {
        Assert.AreEqual("12.4 MB", MessageContent.FormatSize((long)(12.4 * 1024 * 1024)));
        Assert.AreEqual("300.0 MB", MessageContent.FormatSize(300L * 1024 * 1024));
        Assert.AreEqual("2 KB", MessageContent.FormatSize(2048));
        Assert.AreEqual("0 B", MessageContent.FormatSize(-5));
    }
}
