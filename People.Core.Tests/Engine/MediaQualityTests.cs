using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The HD badge's rule, from the phone's own videos of 29 Dec (numbers only).</summary>
[TestClass]
public sealed class MediaQualityTests
{
    [TestMethod]
    [DataRow(478, 850, false, false, DisplayName = "the phone's Standard video")]
    [DataRow(720, 1280, false, true, DisplayName = "the phone's HD video, by its sides")]
    [DataRow(1280, 720, false, true, DisplayName = "a 720p video sent either way")]
    [DataRow(478, 850, true, true, DisplayName = "an HD copy came")]
    public void ShowsHd_AVideo_AsThePhoneDoes(int width, int height, bool hdCopy, bool shows) =>
        Assert.AreEqual(shows, MediaQuality.ShowsHd(MessageKind.Video, hdCopy, width, height));

    /// <summary>
    /// One rule for photos sent and received (d16): an HD copy, or larger than a standard copy. The tester's
    /// 3840 by 2160 photo sent as Original showed HD on the phone and nothing in People.
    /// </summary>
    [TestMethod]
    [DataRow(1600, 1200, false, false, DisplayName = "a standard copy, sent or received")]
    [DataRow(1200, 1600, false, false, DisplayName = "a standard copy, upright")]
    [DataRow(1601, 900, false, true, DisplayName = "one pixel larger than a standard copy")]
    [DataRow(3840, 2160, false, true, DisplayName = "a 4K photo sent as Original")]
    [DataRow(2160, 3840, false, true, DisplayName = "the same, upright")]
    [DataRow(1600, 1200, true, true, DisplayName = "its HD copy came")]
    [DataRow(4096, 2304, true, true, DisplayName = "an HD copy received")]
    public void ShowsHd_APhoto_WithItsHdCopyOrLargerThanStandard(int width, int height, bool hdCopy, bool shows) =>
        Assert.AreEqual(shows, MediaQuality.ShowsHd(MessageKind.Image, hdCopy, width, height));

    [TestMethod]
    public void ShowsHd_SidesNotKnownOrAnotherKind_OnlyWithAnHdCopy()
    {
        Assert.IsFalse(MediaQuality.ShowsHd(MessageKind.Video, false, null, null), "sides not known");
        Assert.IsFalse(MediaQuality.ShowsHd(MessageKind.Image, false, 0, 0), "sides not known");
        Assert.IsFalse(MediaQuality.ShowsHd(MessageKind.Sticker, false, 4096, 4096), "a sticker");
        Assert.IsTrue(MediaQuality.ShowsHd(MessageKind.Image, true, null, null), "the HD copy says so");
    }
}