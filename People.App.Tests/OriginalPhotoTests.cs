using People.Core.Engine;
using People.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace People.AppTests;

/// <summary>
/// Original never converts (UX-CHAT-131; the tester, 31 Dec: "the whole point of having original as an option
/// was to prevent conversion"). A JPEG or PNG goes as a photo, as it is; another format gives nothing, and the
/// file goes as a document, as it is. Made-up pictures that Windows' own encoders write, in a folder of the test's.
/// </summary>
[TestClass]
public sealed class OriginalPhotoTests
{
    private string _folder = null!;
    private string _made = null!;

    [TestInitialize]
    public void Start()
    {
        _folder = Path.Combine(Path.GetTempPath(), "people-original-" + Guid.NewGuid().ToString("N"));
        _made = Path.Combine(_folder, "made");
        Directory.CreateDirectory(_made);
    }

    [TestCleanup]
    public void End() => Directory.Delete(_folder, recursive: true);

    private sealed class NoFrames : IVideoFrameMaker
    {
        public Task<VideoFrameMade> MakeAsync(string video, string jpeg, int maxWidth, CancellationToken ct = default) =>
            throw new AssertFailedException("a photo needs no frame");
    }

    /// <summary>A 2400 by 1800 picture, larger than a standard copy, in <paramref name="encoder"/>'s format; a JPEG at <paramref name="quality"/>.</summary>
    private async Task<AttachedFile> PictureAsync(Guid encoder, string name, float? quality = null)
    {
        var path = Path.Combine(_folder, name);
        const int Width = 2400, Height = 1800;
        var pixels = new byte[Width * Height * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(i / 4 % 251), 90, 160, 255);
        using (var stream = new InMemoryRandomAccessStream())
        {
            var writer = quality is { } q
                ? await BitmapEncoder.CreateAsync(encoder, stream, new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(q, Windows.Foundation.PropertyType.Single) })
                : await BitmapEncoder.CreateAsync(encoder, stream);
            writer.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, Width, Height, 96, 96, pixels);
            await writer.FlushAsync();
            stream.Seek(0);
            await using var file = File.Create(path);
            await stream.AsStreamForRead().CopyToAsync(file);
        }
        return new AttachedFile(new CandidateFile(path, name, new FileInfo(path).Length), OutgoingKind.Image);
    }

    [TestMethod]
    [DataRow("jpeg", DisplayName = "JPEG")]
    [DataRow("png", DisplayName = "PNG")]
    public async Task PrepareAsync_Original_AJpegOrPng_GoesAsItIs(string format)
    {
        var preparer = new MediaPreparer(_made, new NoFrames());
        var photo = await PictureAsync(format == "png" ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId, "made-up." + format);

        var read = await preparer.PhotoHdMattersAsync(photo);
        var prepared = await preparer.PrepareAsync(photo, SendQuality.Original);

        Assert.AreEqual((true, true), read, "the panel knows before Send: HD matters, and it goes as it is");
        Assert.IsNotNull(prepared);
        Assert.AreEqual(photo.Path, prepared.Path, "the file itself");
        Assert.IsFalse(prepared.Temporary);
        Assert.AreEqual((2400, 1800), (prepared.Width, prepared.Height));
        Assert.IsNotNull(prepared.Thumbnail, "with its small picture");
        Assert.IsNull(prepared.Hd);
        Assert.IsEmpty(Directory.GetFiles(_made), "nothing was converted");
    }

    [TestMethod]
    [DataRow("bmp", DisplayName = "BMP")]
    [DataRow("tiff", DisplayName = "TIFF")]
    [DataRow("gif", DisplayName = "GIF")]
    public async Task PrepareAsync_Original_AnotherFormat_GivesNothing_AndConvertsNothing(string format)
    {
        var preparer = new MediaPreparer(_made, new NoFrames());
        var encoder = format switch { "bmp" => BitmapEncoder.BmpEncoderId, "tiff" => BitmapEncoder.TiffEncoderId, _ => BitmapEncoder.GifEncoderId };
        var photo = await PictureAsync(encoder, "made-up." + format);

        var read = await preparer.PhotoHdMattersAsync(photo);
        var prepared = await preparer.PrepareAsync(photo, SendQuality.Original);
        var copy = await preparer.CopyAsync(photo, SendQuality.Original);

        Assert.AreEqual((true, false), read, "the panel says it goes as a document before Send");
        Assert.IsNull(prepared, "it goes as a document, as it is");
        Assert.IsNull(copy, "and no copy is made of it either");
        Assert.IsEmpty(Directory.GetFiles(_made), "nothing was converted");
    }

    /// <summary>
    /// d16: a 3840x2160 JPEG of 1.80 MB went as an HD copy of 1.94 MB. With HD a JPEG within 4096 pixels that is no larger
    /// than its HD copy goes itself as the HD copy (the core takes its place out); a larger one or a PNG gets its copy.
    /// </summary>
    [TestMethod]
    [DataRow("jpeg", 0.5f, true, DisplayName = "a light JPEG: itself")]
    [DataRow("jpeg", 1.0f, false, DisplayName = "a heavy JPEG: its copy")]
    [DataRow("png", null, false, DisplayName = "a PNG: its copy")]
    public async Task PrepareAsync_Hd_AJpegNoLargerThanItsHdCopy_GoesItselfAsTheHdCopy(string format, float? quality, bool itself)
    {
        var preparer = new MediaPreparer(_made, new NoFrames());
        var photo = await PictureAsync(format == "png" ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId, "made-up." + format, quality);

        var prepared = await preparer.PrepareAsync(photo, SendQuality.Hd);

        Assert.IsNotNull(prepared?.Hd);
        Assert.AreEqual(itself, prepared.Hd.Path == photo.Path, "the file itself as the HD copy");
        Assert.AreEqual(!itself, prepared.Hd.Temporary);
        Assert.AreEqual((2400, 1800), (prepared.Hd.Width, prepared.Hd.Height));
        Assert.HasCount(itself ? 1 : 2, Directory.GetFiles(_made), "the standard copy, and an HD copy only when it goes");
    }

    /// <summary>Standard still makes its copy of any format (choice A): only Original never converts.</summary>
    [TestMethod]
    public async Task PrepareAsync_Standard_ABmp_GoesAsItsStandardCopy()
    {
        var preparer = new MediaPreparer(_made, new NoFrames());
        var photo = await PictureAsync(BitmapEncoder.BmpEncoderId, "made-up.bmp");

        var prepared = await preparer.PrepareAsync(photo, SendQuality.Standard);

        Assert.IsNotNull(prepared);
        Assert.IsTrue(prepared.Temporary);
        Assert.AreEqual((1600, 1200), (prepared.Width, prepared.Height));
        File.Delete(prepared.Path);
    }
}
