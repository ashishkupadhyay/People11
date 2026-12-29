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

    [TestMethod]
    public void ShowsHd_APhoto_OnlyWithItsHdCopy()
    {
        Assert.IsFalse(MediaQuality.ShowsHd(MessageKind.Image, false, 1600, 1200));
        Assert.IsTrue(MediaQuality.ShowsHd(MessageKind.Image, true, 1600, 1200));
        Assert.IsFalse(MediaQuality.ShowsHd(MessageKind.Video, false, null, null), "sides not known");
    }
}