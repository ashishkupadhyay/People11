using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using People.Core.Engine;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace People.Services;

/// <summary>
/// Reads a file the user sends with Windows' own decoders (plan-09 D4b), off the UI thread, in pieces
/// where it can: a photo is decoded straight at its standard size, so a 48 MP photo costs about as much
/// memory as its copy of about 1600 pixels (choice A), never the whole picture. The copy carries no
/// EXIF, so no place or camera goes with it. A video's length and sides come from its properties, its
/// small picture from its first frame (<see cref="IVideoFrameMaker"/>); neither touches Explorer's
/// thumbnail cache (SEC-DATA-08). A picture Windows can't read, or larger than <see cref="MaxPixels"/>,
/// gives none (SEC-FILE-08): it goes as a document.
/// </summary>
internal sealed class MediaPreparer(string folder, IVideoFrameMaker frames) : IMediaPreparer
{
    /// <summary>The standard copy's longer side, as the phone sends a photo (choice A).</summary>
    public const int StandardSide = 1600;
    private const double StandardQuality = 0.82;
    /// <summary>An HD copy's longer side, as the phone sends one (UX-CHAT-35), and its quality.</summary>
    public const int HdSide = 4096;
    private const double HdQuality = 0.9;
    /// <summary>The small picture in the message: WhatsApp's is about 100 pixels, at most 16 KB (the core checks).</summary>
    private const int ThumbnailSide = 100;
    private const int MaxThumbnailBytes = 16 * 1024;
    private const int PreviewFrameWidth = 960;
    private const long MaxPixels = 200_000_000;
    /// <summary>
    /// Original's JPEG of a HEIC, TIFF or BMP photo: 16 megapixels at most, 64 MB of pixels while it is
    /// written (a 48-megapixel photo would need 192 MB, over the memory goal). A 12-megapixel phone photo
    /// keeps its full size.
    /// </summary>
    private const double MostOriginalPixels = 16_000_000;

    public Task<PreparedMedia?> PrepareAsync(AttachedFile file, SendQuality quality = SendQuality.Standard, CancellationToken ct = default, IProgress<int>? copied = null) =>
        file.Kind switch
        {
            OutgoingKind.Image when quality == SendQuality.Original => Task.Run(() => OriginalPhotoAsync(file.Path, copy: false, ct), ct),
            OutgoingKind.Image => Task.Run(() => PhotoAsync(file.Path, quality == SendQuality.Hd, ct), ct),
            OutgoingKind.Video => Task.Run(() => VideoAsync(file, quality, ct, copied), ct),
            OutgoingKind.Audio or OutgoingKind.Voice => Task.Run(() => SoundAsync(file.Path), ct),
            _ => Task.FromResult<PreparedMedia?>(new PreparedMedia(file.Path, 0, 0, 0, null, Temporary: false)),
        };

    /// <summary>
    /// A copy Windows makes of a photo or video that went as it is, whose place the core couldn't take out
    /// (UX-CHAT-131): a photo as a JPEG at its full size; a video at its quality's size. Only a file that
    /// goes as it is needs one, so no HD copy follows it (one that goes as it is has none).
    /// </summary>
    public Task<PreparedMedia?> CopyAsync(AttachedFile file, SendQuality quality, CancellationToken ct = default, IProgress<int>? copied = null) => file.Kind switch
    {
        OutgoingKind.Image => Task.Run(() => OriginalPhotoAsync(file.Path, copy: true, ct), ct),
        OutgoingKind.Video => Task.Run<PreparedMedia?>(async () =>
        {
            var properties = await VideoPropertiesAsync(file.Path).ConfigureAwait(false);
            var size = quality == SendQuality.Standard ? VideoCopy.Standard : VideoCopy.Hd;
            return properties is not null && await VideoCopyAsync(file.Path, properties, size, ct, Share(copied, 0, 1), always: true).ConfigureAwait(false) is { } made
                ? new PreparedMedia(made.Path, made.Width, made.Height, (long)properties.Duration.TotalMilliseconds, null, Temporary: true)
                : null;
        }, ct),
        _ => Task.FromResult<PreparedMedia?>(null),
    };

    /// <summary>
    /// Whether Windows reads where a photo or video the core can't read was taken (System.GPS.Latitude,
    /// Windows' property system), such as a HEIC or WebP photo (UX-CHAT-131). Null when it can't tell.
    /// </summary>
    public Task<bool?> SaysWhereAsync(AttachedFile file, CancellationToken ct = default) =>
        Task.Run<bool?>(async () =>
        {
            const string Latitude = "System.GPS.Latitude";
            try
            {
                var storage = await StorageFile.GetFileFromPathAsync(file.Path).AsTask(ct).ConfigureAwait(false);
                var read = await storage.Properties.RetrievePropertiesAsync(new[] { Latitude }).AsTask(ct).ConfigureAwait(false);
                return read.TryGetValue(Latitude, out var value) && value is not null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
            {
                return null;
            }
        }, ct);

    public Task<(int Width, int Height)?> SidesAsync(AttachedFile file, CancellationToken ct = default) => file.Kind switch
    {
        OutgoingKind.Image => Task.Run(async () =>
        {
            try
            {
                using var input = File.OpenRead(file.Path).AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct).ConfigureAwait(false);
                if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (long)decoder.PixelWidth * decoder.PixelHeight > MaxPixels) return null;
                var (width, height) = Fit(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, StandardSide);
                return ((int, int)?)((int)width, (int)height);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }, ct),
        OutgoingKind.Video => Task.Run(async () =>
        {
            var properties = await VideoPropertiesAsync(file.Path).ConfigureAwait(false);
            return properties is null || properties.Width == 0 || properties.Height == 0
                ? ((int, int)?)null
                : VideoCopy.Shown((int)properties.Width, (int)properties.Height, properties.Orientation);
        }, ct),
        _ => Task.FromResult<(int, int)?>(null),
    };

    /// <summary>
    /// Whether HD makes a difference for a photo: larger than its standard copy. The one rule for the
    /// panel's HD button (<see cref="PhotoHdMattersAsync"/>) and for sending (<see cref="PhotoAsync"/>).
    /// </summary>
    internal static bool HdMatters(uint width, uint height) => Math.Max(width, height) > StandardSide;

    public Task<bool?> PhotoHdMattersAsync(AttachedFile photo, CancellationToken ct = default) =>
        Task.Run<bool?>(async () =>
        {
            try
            {
                using var input = File.OpenRead(photo.Path).AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct).ConfigureAwait(false);
                if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (long)decoder.PixelWidth * decoder.PixelHeight > MaxPixels) return false;
                return HdMatters(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
            {
                // Windows can't read it: it goes as a document, as it is, without an HD copy.
                return false;
            }
        }, ct);

    public Task<VideoPreview?> PreviewAsync(AttachedFile video, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            var frame = NewPath(".jpg");
            var made = await frames.MakeAsync(video.Path, frame, PreviewFrameWidth, ct).ConfigureAwait(false);
            if (made.Way == VideoFrameWay.None) return null;
            var properties = await VideoPropertiesAsync(video.Path).ConfigureAwait(false);
            var (standard, hd, original, matters, originalMatters) = properties is null
                ? (video.Size, video.Size, video.Size, true, true)
                : await VideoCopy.EstimateAsync(video.Path, properties, video.Size, ct).ConfigureAwait(false);
            return new VideoPreview(frame, (long)(properties?.Duration.TotalMilliseconds ?? 0), standard, hd)
            {
                HdMatters = matters,
                OriginalBytes = original,
                OriginalMatters = originalMatters,
            };
        }, ct);

    /// <summary>
    /// A document's picture for the panel (d9 retest): a PDF's first page, drawn by Windows.Data.Pdf at
    /// the panel's size; else what the shell shows for the file (an Office file's first page and the
    /// like), but not a mere icon. The user's own file, read only; the picture is a temporary file the
    /// panel deletes once the file is sent or removed.
    /// </summary>
    public Task<string?> DocumentPreviewAsync(AttachedFile document, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            var page = NewPath(".png");
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(document.Path).AsTask(ct).ConfigureAwait(false);
                if (string.Equals(Path.GetExtension(document.Path), ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
                    if (pdf.PageCount > 0 && !pdf.IsPasswordProtected)
                    {
                        using var first = pdf.GetPage(0);
                        using var output = File.Create(page).AsRandomAccessStream();
                        await first.RenderToStreamAsync(output, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = PreviewFrameWidth })
                            .AsTask(ct).ConfigureAwait(false);
                        return page;
                    }
                }
                using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, PreviewFrameWidth, ThumbnailOptions.ResizeThumbnail)
                    .AsTask(ct).ConfigureAwait(false);
                if (thumbnail is null || thumbnail.Type != ThumbnailType.Image || thumbnail.Size == 0) return null;
                using (var output = File.Create(page))
                {
                    await thumbnail.AsStreamForRead().CopyToAsync(output, ct).ConfigureAwait(false);
                }
                return page;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
            {
                Attachments.Drop(page, temporary: true);
                return null;
            }
            finally
            {
                if (ct.IsCancellationRequested) Attachments.Drop(page, temporary: true);
            }
        }, ct);

    private async Task<PreparedMedia?> PhotoAsync(string path, bool hd, CancellationToken ct)
    {
        var copy = NewPath(".jpg");
        HdCopy? hdCopy = null;
        try
        {
            using var input = File.OpenRead(path).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct).ConfigureAwait(false);
            var (width, height) = (decoder.PixelWidth, decoder.PixelHeight);
            if (width == 0 || height == 0 || (long)width * height > MaxPixels) return null;
            var (pixels, outWidth, outHeight) = await PixelsAsync(decoder, StandardSide, ct).ConfigureAwait(false);
            await using (var output = File.Create(copy))
            {
                await EncodeAsync(output.AsRandomAccessStream(), pixels, outWidth, outHeight, StandardQuality, ct).ConfigureAwait(false);
            }
            var thumbnail = await SmallJpegAsync(pixels, outWidth, outHeight, ct).ConfigureAwait(false);
            if (hd && HdMatters(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight)) hdCopy = await HdAsync(decoder, ct).ConfigureAwait(false);
            return new PreparedMedia(copy, (int)outWidth, (int)outHeight, 0, thumbnail, Temporary: true) { Hd = hdCopy };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            Attachments.Drop(copy, temporary: true);
            if (hdCopy is not null) Attachments.Drop(hdCopy.Path, temporary: true);
            return null;
        }
    }

    /// <summary>
    /// A photo with Original (UX-CHAT-131): a JPEG or PNG as it is (the core takes its place out as it
    /// copies it), with its small picture; another one, or with <paramref name="copy"/> any (one whose
    /// place the core couldn't take out), as a JPEG at its full size up to <see cref="MostOriginalPixels"/>,
    /// written new. Null when Windows can't read it: it goes as a document.
    /// </summary>
    private async Task<PreparedMedia?> OriginalPhotoAsync(string path, bool copy, CancellationToken ct)
    {
        HdCopy? full = null;
        try
        {
            using var input = File.OpenRead(path).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct).ConfigureAwait(false);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (long)decoder.PixelWidth * decoder.PixelHeight > MaxPixels) return null;
            var (pixels, width, height) = await PixelsAsync(decoder, ThumbnailSide, ct).ConfigureAwait(false);
            var thumbnail = await SmallJpegAsync(pixels, width, height, ct).ConfigureAwait(false);
            var codec = decoder.DecoderInformation.CodecId;
            if (!copy && (codec == BitmapDecoder.JpegDecoderId || codec == BitmapDecoder.PngDecoderId))
                return new PreparedMedia(path, (int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight, 0, thumbnail, Temporary: false);
            // Windows' encoder takes the whole picture at once (WinRT has no strips): at most MostOriginalPixels.
            var scale = Math.Min(1, Math.Sqrt(MostOriginalPixels / ((double)decoder.PixelWidth * decoder.PixelHeight)));
            full = await HdAsync(decoder, ct, (int)(Math.Max(decoder.PixelWidth, decoder.PixelHeight) * scale)).ConfigureAwait(false);
            return new PreparedMedia(full.Path, full.Width, full.Height, 0, thumbnail, Temporary: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            if (full is not null) Attachments.Drop(full.Path, temporary: true);
            return null;
        }
    }

    /// <summary>
    /// The HD copy: a JPEG of up to <see cref="HdSide"/> pixels (<paramref name="side"/>), written new, so
    /// that none of the file's EXIF (its place, its camera) goes with it. Its pixels are Windows' own buffer,
    /// freed at once, never the managed heap's.
    /// </summary>
    private async Task<HdCopy> HdAsync(BitmapDecoder decoder, CancellationToken ct, int side = HdSide)
    {
        var (width, height) = Fit(decoder.PixelWidth, decoder.PixelHeight, side);
        var turned = decoder.OrientedPixelWidth != decoder.PixelWidth;
        var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(ct).ConfigureAwait(false);
        var path = NewPath(".jpg");
        try
        {
            await using var output = File.Create(path);
            var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(HdQuality, Windows.Foundation.PropertyType.Single) };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output.AsRandomAccessStream(), options).AsTask(ct).ConfigureAwait(false);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch
        {
            Attachments.Drop(path, temporary: true);
            throw;
        }
        return turned ? new HdCopy(path, (int)height, (int)width, Temporary: true) : new HdCopy(path, (int)width, (int)height, Temporary: true);
    }

    /// <summary>
    /// A video's standard copy, or the video itself when it goes as it is (<c>VideoCopy.Fits</c>).
    /// With HD its HD copy follows (<see cref="HdOfVideoAsync"/>), made while the standard copy uploads
    /// (31 Dec: the message waited for both copies, minutes for a long video). A video that goes as
    /// it is needs none. With Original (UX-CHAT-131) the video itself where phones send theirs so
    /// (<c>VideoCopy.OriginalAsItIs</c>), else its HD copy alone.
    /// </summary>
    private async Task<PreparedMedia?> VideoAsync(AttachedFile video, SendQuality quality, CancellationToken ct, IProgress<int>? copied)
    {
        var properties = await VideoPropertiesAsync(video.Path).ConfigureAwait(false);
        var (width, height) = properties is null ? (0, 0) : VideoCopy.Shown((int)properties.Width, (int)properties.Height, properties.Orientation);
        byte[]? thumbnail = null;
        // The preview's frame when it made one; else one now, deleted after.
        var frame = video.PicturePath is { } shown && File.Exists(shown) ? shown : null;
        var made = frame is null ? NewPath(".jpg") : null;
        try
        {
            if (made is not null && (await frames.MakeAsync(video.Path, made, ThumbnailSide * 4, ct).ConfigureAwait(false)).Way != VideoFrameWay.None) frame = made;
            if (frame is not null) thumbnail = await ThumbnailOfFileAsync(frame, ct).ConfigureAwait(false);
        }
        finally
        {
            if (made is not null) Attachments.Drop(made, temporary: true);
        }
        var length = (long)(properties?.Duration.TotalMilliseconds ?? 0);
        if (properties is null) return new PreparedMedia(video.Path, width, height, length, thumbnail, Temporary: false);
        if (quality == SendQuality.Original)
        {
            if (VideoCopy.OriginalAsItIs(await VideoCopy.ProfileAsync(video.Path, ct).ConfigureAwait(false), video.Path))
                return new PreparedMedia(video.Path, width, height, length, thumbnail, Temporary: false);
            var full = await VideoCopyAsync(video.Path, properties, VideoCopy.Hd, ct, Share(copied, 0, 1)).ConfigureAwait(false);
            return full is { } copy
                ? new PreparedMedia(copy.Path, copy.Width, copy.Height, length, thumbnail, Temporary: true)
                : new PreparedMedia(video.Path, width, height, length, thumbnail, Temporary: false);
        }
        // The standard copy, as the phone's (VideoCopy.Standard), with the bubble's ring to itself; a video
        // that goes as it is takes no time.
        var standard = await VideoCopyAsync(video.Path, properties, VideoCopy.Standard, ct, Share(copied, 0, 1)).ConfigureAwait(false);
        if (standard is null) return new PreparedMedia(video.Path, width, height, length, thumbnail, Temporary: false);
        // The panel's rule (VideoCopy.HdMatters): one of 850 pixels or less would only be the same size again.
        var follows = quality == SendQuality.Hd && VideoCopy.HdMatters(properties, await VideoCopy.ProfileAsync(video.Path, ct).ConfigureAwait(false), video.Path);
        return new PreparedMedia(standard.Value.Path, standard.Value.Width, standard.Value.Height, length, thumbnail, Temporary: true) { HdFollows = follows };
    }

    /// <summary>
    /// A video's HD copy, made after its standard copy went (<see cref="PreparedMedia.HdFollows"/>): its
    /// 720p copy, or the video itself when it fits 720p and phones play it. None when Windows can't make one
    /// and the video isn't such a file: the standard copy went, and that is enough. Off the UI thread.
    /// </summary>
    public Task<HdCopy?> HdOfVideoAsync(AttachedFile video, CancellationToken ct = default) =>
        Task.Run<HdCopy?>(async () =>
        {
            var properties = await VideoPropertiesAsync(video.Path).ConfigureAwait(false);
            if (properties is null || properties.Width == 0 || properties.Height == 0) return null;
            var (width, height) = VideoCopy.Shown((int)properties.Width, (int)properties.Height, properties.Orientation);
            if (await VideoCopyAsync(video.Path, properties, VideoCopy.Hd, ct, null).ConfigureAwait(false) is { } made)
                return new HdCopy(made.Path, made.Width, made.Height, Temporary: true);
            var theirs = await VideoCopy.ProfileAsync(video.Path, ct).ConfigureAwait(false);
            return VideoCopy.Playable(theirs, video.Path) && VideoCopy.Within720p(properties) ? new HdCopy(video.Path, width, height, Temporary: false) : null;
        }, ct);

    /// <summary>
    /// The part <paramref name="index"/> of <paramref name="count"/> of <paramref name="copied"/>: the
    /// transcoder's 0 to 100 of one copy, told only when the whole number changes.
    /// </summary>
    private static IProgress<double>? Share(IProgress<int>? copied, int index, int count)
    {
        if (copied is null) return null;
        var told = -1;
        return new Progress(percent =>
        {
            var whole = (int)Math.Clamp((index * 100 + Math.Clamp(percent, 0, 100)) / count, 0, 100);
            if (Interlocked.Exchange(ref told, whole) != whole) copied.Report(whole);
        });
    }

    /// <summary>Called on the transcoder's own thread, as it reports: none is posted anywhere.</summary>
    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>A copy of the video at <paramref name="size"/>, or null when it fits already (unless <paramref name="always"/>) or Windows couldn't make one.</summary>
    private async Task<(string Path, int Width, int Height)?> VideoCopyAsync(string source, VideoProperties properties, VideoCopy.Size size, CancellationToken ct,
        IProgress<double>? progress, bool always = false)
    {
        var copy = NewPath(".mp4");
        (int Width, int Height)? sides = null;
        try
        {
            sides = await VideoCopy.MakeAsync(source, copy, properties, size, ct, progress, always).ConfigureAwait(false);
        }
        finally
        {
            if (sides is null) Attachments.Drop(copy, temporary: true);
        }
        return sides is { } made ? (copy, made.Width, made.Height) : null;
    }

    private static async Task<PreparedMedia?> SoundAsync(string path)
    {
        long length = 0;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            length = (long)(await file.Properties.GetMusicPropertiesAsync()).Duration.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            // It goes without its length; the phone reads it from the file.
        }
        return new PreparedMedia(path, 0, 0, length, null, Temporary: false);
    }

    private static async Task<VideoProperties?> VideoPropertiesAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            return await file.Properties.GetVideoPropertiesAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ThumbnailOfFileAsync(string jpeg, CancellationToken ct)
    {
        try
        {
            using var input = File.OpenRead(jpeg).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct).ConfigureAwait(false);
            var (pixels, width, height) = await PixelsAsync(decoder, ThumbnailSide, ct).ConfigureAwait(false);
            return await SmallJpegAsync(pixels, width, height, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The small picture, about 100 pixels, from pixels already decoded (the standard copy's): the
    /// encoder scales them, so the file isn't decoded again. Under 16 KB, lowering the quality until
    /// it fits; none when it doesn't.
    /// </summary>
    private static async Task<byte[]?> SmallJpegAsync(byte[] pixels, uint width, uint height, CancellationToken ct)
    {
        var (outWidth, outHeight) = Fit(width, height, ThumbnailSide);
        foreach (var quality in new[] { 0.7, 0.5, 0.3 })
        {
            using var output = new InMemoryRandomAccessStream();
            await EncodeAsync(output, pixels, width, height, quality, ct, outWidth, outHeight).ConfigureAwait(false);
            if (output.Size > MaxThumbnailBytes) continue;
            var bytes = new byte[output.Size];
            output.Seek(0);
            await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None).AsTask(ct).ConfigureAwait(false);
            return bytes;
        }
        return null;
    }

    /// <summary>
    /// The picture decoded straight at <paramref name="side"/> pixels on its longer side, turned as its EXIF
    /// says. Windows scales before it turns, so the scale is in the file's own sides (BitmapTransform,
    /// Microsoft Learn); the sides returned are the turned ones.
    /// </summary>
    private static async Task<(byte[] Pixels, uint Width, uint Height)> PixelsAsync(BitmapDecoder decoder, int side, CancellationToken ct)
    {
        var (width, height) = Fit(decoder.PixelWidth, decoder.PixelHeight, side);
        var turned = decoder.OrientedPixelWidth != decoder.PixelWidth;
        var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(ct).ConfigureAwait(false);
        var pixels = data.DetachPixelData();
        // A transparent picture goes on white, as the phone shows it.
        ThumbnailMaker.OnWhite(pixels);
        return turned ? (pixels, height, width) : (pixels, width, height);
    }

    /// <summary>A JPEG of <paramref name="pixels"/>, scaled to <paramref name="toWidth"/> by <paramref name="toHeight"/> when given.</summary>
    private static async Task EncodeAsync(IRandomAccessStream output, byte[] pixels, uint width, uint height, double quality, CancellationToken ct,
        uint toWidth = 0, uint toHeight = 0)
    {
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options).AsTask(ct).ConfigureAwait(false);
        if (toWidth > 0 && toHeight > 0 && (toWidth, toHeight) != (width, height))
        {
            encoder.BitmapTransform.ScaledWidth = toWidth;
            encoder.BitmapTransform.ScaledHeight = toHeight;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
        await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
    }

    /// <summary>The sides within <paramref name="side"/> on the longer one, never larger than they are.</summary>
    private static (uint Width, uint Height) Fit(uint width, uint height, int side)
    {
        var scale = Math.Min(1.0, (double)side / Math.Max(width, height));
        return ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
    }

    /// <summary>A new file in the app's temporary folder, which Windows cleans too.</summary>
    public string NewPath(string extension)
    {
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Guid.NewGuid().ToString("N") + extension);
    }
}
