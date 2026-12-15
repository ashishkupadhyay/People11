using People.Core.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace People.Helpers;

/// <summary>
/// Reads what a photo or video the user sends carries besides the file (plan-02 part 2e,
/// UX-CHAT-35, F-MED-13): a 72 px JPEG preview, the width and height the picture is shown at
/// (EXIF orientation and video rotation applied), and a video's length.
/// </summary>
/// <remarks>
/// Runs off the UI thread. Every step can fail on its own (an unknown codec, a file Windows can't
/// read the properties of) and only leaves that value unknown: a failed read never stops the
/// send. Nothing here is logged beyond the failure's type (SEC-LOG-01).
/// </remarks>
internal static class MediaSendDetailsReader
{
    private const double JpegQuality = 0.6;

    /// <summary>The longest the send waits for the details before it goes without them.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Fills <paramref name="content"/>'s preview, size and length from its file. Gives up after
    /// <see cref="Deadline"/> (a file on a slow network drive, a codec that hangs) and leaves the
    /// values unknown; it never throws.
    /// </summary>
    public static async Task ReadIntoAsync(MessageContent content)
    {
        var path = content.LocalFilePath;
        if (string.IsNullOrEmpty(path)) return;
        bool isVideo = content.Type == MessageContentType.Video;
        if (!isVideo && content.Type != MessageContentType.Image) return;

        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        // The reading runs on the thread pool; the values are set back on the caller's thread (the
        // UI thread), because DurationSeconds is bound to the bubble's length badge.
        var work = Task.Run(() => isVideo ? ReadVideoAsync(path, ct) : ReadPhotoAsync(path, ct), ct);
        var finished = await Task.WhenAny(work, Task.Delay(Deadline, ct));
        if (finished != work)
        {
            cts.Cancel();
            _ = work.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            System.Diagnostics.Debug.WriteLine("Media send details: too slow, sending without them");
            return;
        }
        cts.Cancel(); // stops the delay
        (byte[]? thumbnail, int width, int height, int seconds) result;
        try
        {
            result = await work;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Media send details failed: {ex.GetType().Name}");
            return;
        }
        var (thumbnail, width, height, seconds) = result;

        content.ThumbnailData = thumbnail;
        if (width > 0 && height > 0)
        {
            content.MediaWidth = width;
            content.MediaHeight = height;
        }
        if (isVideo && seconds > 0) content.DurationSeconds = seconds;
    }

    private static async Task<(byte[]? Thumbnail, int Width, int Height, int Seconds)> ReadPhotoAsync(
        string path, CancellationToken ct)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            ct.ThrowIfCancellationRequested();
            using IRandomAccessStream stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            int width = (int)decoder.OrientedPixelWidth;
            int height = (int)decoder.OrientedPixelHeight;
            byte[]? thumbnail = null;
            try
            {
                thumbnail = await EncodePreviewAsync(decoder, BitmapRotation.None, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"Photo preview failed: {ex.GetType().Name}");
            }
            return (thumbnail, width, height, 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Photo details failed: {ex.GetType().Name}");
            return (null, 0, 0, 0);
        }
    }

    private static async Task<(byte[]? Thumbnail, int Width, int Height, int Seconds)> ReadVideoAsync(
        string path, CancellationToken ct)
    {
        StorageFile file;
        try
        {
            file = await StorageFile.GetFileFromPathAsync(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Video details failed: {ex.GetType().Name}");
            return (null, 0, 0, 0);
        }

        int width = 0, height = 0, seconds = 0;
        var rotation = BitmapRotation.None;
        try
        {
            var props = await file.Properties.GetVideoPropertiesAsync();
            width = (int)props.Width;
            height = (int)props.Height;
            // A phone video is stored landscape with a rotation flag; the phone shows it turned.
            if (props.Orientation is VideoOrientation.Rotate90 or VideoOrientation.Rotate270)
            {
                (width, height) = (height, width);
                rotation = props.Orientation == VideoOrientation.Rotate90
                    ? BitmapRotation.Clockwise90Degrees
                    : BitmapRotation.Clockwise270Degrees;
            }
            else if (props.Orientation == VideoOrientation.Rotate180)
            {
                rotation = BitmapRotation.Clockwise180Degrees;
            }
            var length = props.Duration.TotalSeconds;
            // Rounded up, as the phone does: a 0.4 s clip shows 0:01, not 0:00.
            seconds = length > 0 ? (int)Math.Min(int.MaxValue, Math.Ceiling(length)) : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Video properties failed: {ex.GetType().Name}");
        }

        ct.ThrowIfCancellationRequested();
        byte[]? thumbnail = null;
        try
        {
            thumbnail = await VideoFramePreviewAsync(file, width, height, rotation, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Video preview failed: {ex.GetType().Name}");
        }
        return (thumbnail, width, height, seconds);
    }

    /// <summary>
    /// A frame 200 ms in (as the bubble's own thumbnail, <c>EnsureVideoThumbnailAsync</c>), else
    /// the shell's thumbnail, turned to match the size the video is shown at.
    /// </summary>
    private static async Task<byte[]?> VideoFramePreviewAsync(
        StorageFile file, int shownWidth, int shownHeight, BitmapRotation rotation, CancellationToken ct)
    {
        IRandomAccessStream? frame = null;
        try
        {
            try
            {
                var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
                var composition = new Windows.Media.Editing.MediaComposition();
                composition.Clips.Add(clip);
                frame = await composition.GetThumbnailAsync(
                    TimeSpan.FromMilliseconds(200), 256, 0, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"Video frame failed: {ex.GetType().Name}");
            }

            if (frame is null || frame.Size == 0)
            {
                frame?.Dispose();
                frame = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 256, ThumbnailOptions.ResizeThumbnail);
                // The shell's thumbnail is already turned.
                rotation = BitmapRotation.None;
            }
            if (frame is null || frame.Size == 0) return null;

            ct.ThrowIfCancellationRequested();
            var decoder = await BitmapDecoder.CreateAsync(frame);
            // Turn the frame only if it isn't already the shape the video is shown at.
            if (rotation is BitmapRotation.Clockwise90Degrees or BitmapRotation.Clockwise270Degrees
                && shownWidth > 0 && shownHeight > 0
                && (decoder.OrientedPixelWidth > decoder.OrientedPixelHeight) == (shownWidth > shownHeight))
            {
                rotation = BitmapRotation.None;
            }
            return await EncodePreviewAsync(decoder, rotation, ct);
        }
        finally
        {
            frame?.Dispose();
        }
    }

    /// <summary>
    /// Scales the decoded picture to <see cref="MediaSendDetails.PreviewLongestSide"/> and encodes
    /// it as JPEG. Scaling happens in the source's own coordinates, before EXIF orientation and
    /// <paramref name="rotation"/> (BitmapTransform remarks, Microsoft Learn).
    /// </summary>
    private static async Task<byte[]?> EncodePreviewAsync(BitmapDecoder decoder, BitmapRotation rotation, CancellationToken ct)
    {
        var (scaledWidth, scaledHeight) = MediaSendDetails.PreviewSize((int)decoder.PixelWidth, (int)decoder.PixelHeight);
        if (scaledWidth <= 0 || scaledHeight <= 0) return null;

        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)scaledWidth,
            ScaledHeight = (uint)scaledHeight,
            InterpolationMode = BitmapInterpolationMode.Fant,
            Rotation = rotation,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        ct.ThrowIfCancellationRequested();

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(JpegQuality, Windows.Foundation.PropertyType.Single) },
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();

        if (output.Size is 0 or > MediaSendDetails.MaxThumbnailBytes) return null;
        var bytes = new byte[(int)output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)bytes.Length);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
