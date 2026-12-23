using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using People.Core.Engine;
using People.Interop.Media;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace People.Services;

/// <summary>
/// Makes a downloaded video's first frame as a JPEG for <see cref="EngineVideoFrames"/> (plan-09
/// performance, 2026-12-23), with Windows' own decoders, in the app: no copy goes to Explorer's
/// thumbnail cache, as <c>StorageFile.GetThumbnailAsync</c> would leave outside the app's folder
/// (SEC-DATA-08).
/// </summary>
/// <remarks>
/// Media Foundation's Source Reader first (<see cref="VideoFirstFrame"/>): measured with made-up videos,
/// it takes about half the memory of <c>MediaComposition</c> while it runs and holds none afterwards.
/// <c>MediaComposition</c>, which the bubble used before, only for what the Source Reader can't do: a
/// video the phone marked as turned, a frame larger than <see cref="VideoFirstFrame.MaxSide"/>, or a
/// format with no software decoder.
/// </remarks>
internal sealed class VideoFrameMaker : IVideoFrameMaker
{
    private const double Quality = 0.85;

    public async Task<VideoFrameMade> MakeAsync(string video, string jpeg, int maxWidth, CancellationToken ct = default)
    {
        try
        {
            var frame = await Task.Run(() => VideoFirstFrame.Read(video), ct).ConfigureAwait(false);
            if (frame is { Rotation: 0 })
            {
                await WriteAsync(jpeg, frame.Pixels, frame.Width, frame.Height, maxWidth).ConfigureAwait(false);
                return new VideoFrameMade(VideoFrameWay.SourceReader, frame.Width, frame.Height);
            }
            return await ComposeAsync(video, jpeg, maxWidth).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException)
        {
            // A video Windows can't read keeps the message's small picture (SEC-FILE-08).
            return new VideoFrameMade(VideoFrameWay.None, 0, 0);
        }
    }

    /// <summary>The way the bubble made it before: <c>Windows.Media.Editing</c>, which turns the video as the phone marked it.</summary>
    private static async Task<VideoFrameMade> ComposeAsync(string video, string jpeg, int maxWidth)
    {
        var file = await StorageFile.GetFileFromPathAsync(video);
        var clip = await MediaClip.CreateFromFileAsync(file);
        var (width, height) = clip.GetVideoEncodingProperties() is { } properties ? ((int)properties.Width, (int)properties.Height) : (0, 0);
        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        var wanted = width > 0 ? Math.Min(width, maxWidth) : maxWidth;
        using var picture = await composition.GetThumbnailAsync(TimeSpan.Zero, wanted, 0, VideoFramePrecision.NearestKeyFrame);
        var decoder = await BitmapDecoder.CreateAsync(picture);
        using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        await using var output = new FileStream(jpeg, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output.AsRandomAccessStream(), Options());
        encoder.SetSoftwareBitmap(pixels);
        await encoder.FlushAsync();
        return new VideoFrameMade(VideoFrameWay.Composition, width, height);
    }

    /// <summary>Encodes top-down BGRX rows as a JPEG, scaled down to <paramref name="maxWidth"/> when wider.</summary>
    private static async Task WriteAsync(string jpeg, byte[] bgra, int width, int height, int maxWidth)
    {
        await using var output = new FileStream(jpeg, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output.AsRandomAccessStream(), Options());
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
        if (width > maxWidth)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)maxWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round((double)height * maxWidth / width));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
    }

    private static BitmapPropertySet Options() =>
        new() { ["ImageQuality"] = new BitmapTypedValue(Quality, Windows.Foundation.PropertyType.Single) };
}
