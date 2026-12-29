using People.Interop.Media;

namespace People.Core.Tests.Engine;

/// <summary>
/// A video's first frame as it shows (d12, the 29 Dec retest's green area). The videos are made up: a
/// still picture of 320 by 180 with four coloured quarters (top left red, top right blue, bottom left
/// white, bottom right black), half a second, stored with a turn mark by Windows' own transcoder, as a
/// phone stores a portrait video. Windows' <c>MediaComposition</c> left most of the HEVC one's frame
/// green; the Source Reader turns it right.
/// </summary>
[TestClass]
public sealed class VideoFirstFrameTests
{
    private static string Video(string name) => Path.Combine(AppContext.BaseDirectory, "Engine", "Videos", name);

    [TestMethod]
    [DataRow("turned-90-h264.mp4", "WRKB", DisplayName = "turned by 90: the bottom left comes to the top left")]
    [DataRow("turned-270-h264.mp4", "BKRW", DisplayName = "turned by 270: the top right comes to the top left")]
    public void Read_ATurnedVideo_ShowsUprightAndTall(string name, string quarters)
    {
        var frame = VideoFirstFrame.Read(Video(name));

        Assert.IsNotNull(frame);
        Assert.AreEqual(180, frame.Width);
        Assert.AreEqual(320, frame.Height);
        Assert.AreEqual(quarters, Quarters(frame));
    }

    [TestMethod]
    public void Read_ATurnedHevcVideo_HasNoUnfilledRows()
    {
        var frame = VideoFirstFrame.Read(Video("turned-90-hevc.mp4"));
        if (frame is null) Assert.Inconclusive("This PC has no HEVC decoder.");

        Assert.AreEqual(180, frame.Width);
        Assert.AreEqual(320, frame.Height);
        Assert.AreEqual("WRKB", Quarters(frame));
        Assert.AreEqual(0, GreenRows(frame));
    }

    /// <summary>Each quarter's colour at its middle: R, B, W, K, or G for green, ? for none of them.</summary>
    private static string Quarters(VideoFrame frame)
    {
        var (w, h) = (frame.Width, frame.Height);
        return $"{Colour(frame, w / 4, h / 4)}{Colour(frame, 3 * w / 4, h / 4)}{Colour(frame, w / 4, 3 * h / 4)}{Colour(frame, 3 * w / 4, 3 * h / 4)}";
    }

    private static char Colour(VideoFrame frame, int x, int y)
    {
        var i = (y * frame.Width + x) * 4;
        var (b, g, r) = (frame.Pixels[i], frame.Pixels[i + 1], frame.Pixels[i + 2]);
        if (r > 150 && g < 100 && b < 100) return 'R';
        if (b > 150 && r < 100 && g < 100) return 'B';
        if (r > 180 && g > 180 && b > 180) return 'W';
        if (r < 60 && g < 60 && b < 60) return 'K';
        return g > 100 && r < 60 && b < 60 ? 'G' : '?';
    }

    /// <summary>Rows whose every other pixel is green, as unfilled video rows show.</summary>
    private static int GreenRows(VideoFrame frame)
    {
        var rows = 0;
        for (var y = 0; y < frame.Height; y++)
        {
            var green = 0;
            for (var x = 0; x < frame.Width; x += 2) green += Colour(frame, x, y) == 'G' ? 1 : 0;
            if (green * 2 > frame.Width * 9 / 10) rows++;
        }
        return rows;
    }
}