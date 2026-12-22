using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>A JPEG's size from its header, on made-up bytes only (SEC-REL-03).</summary>
[TestClass]
public sealed class JpegSizeTests
{
    /// <summary>SOI, an APP0 segment, then a frame header of <paramref name="marker"/>.</summary>
    private static byte[] Jpeg(int width, int height, byte marker = 0xC0) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46,
        0xFF, 0xFF, // a fill byte before the next marker
        0xFF, marker, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00,
        0xFF, 0xD9,
    ];

    [TestMethod]
    public void Read_FindsTheFrameAfterOtherSegments()
    {
        Assert.AreEqual((320, 168), JpegSize.Read(Jpeg(320, 168)));
        Assert.AreEqual((96, 96), JpegSize.Read(Jpeg(96, 96, marker: 0xC2)), "progressive");
    }

    [TestMethod]
    public void Read_RefusesWhatIsNotAWholeJpeg()
    {
        Assert.IsNull(JpegSize.Read(null));
        Assert.IsNull(JpegSize.Read([0x89, 0x50, 0x4E, 0x47]), "a PNG");
        Assert.IsNull(JpegSize.Read(Jpeg(0, 10)), "no width");
        Assert.IsNull(JpegSize.Read(Jpeg(10, 10, marker: 0xC4)), "a table, not a frame");
        var cut = Jpeg(320, 168)[..14];
        Assert.IsNull(JpegSize.Read(cut), "a segment longer than the bytes");
        byte[] lying = [0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF];
        Assert.IsNull(JpegSize.Read(lying));
    }
}
