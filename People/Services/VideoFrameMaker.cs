using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using People.Core.Engine;
using People.Interop.Media;
using Windows.Graphics.Imaging;

namespace People.Services;

/// <summary>
/// Makes a video's first frame as a JPEG (plan-09 performance, 2026-12-23): for the bubble
/// (<see cref="EngineVideoFrames"/>), the send screen and the small picture sent with the message. Windows'
/// own decoders, in the app: no copy goes to Explorer's thumbnail cache, as <c>StorageFile.GetThumbnailAsync</c>
/// would leave outside the app's folder (SEC-DATA-08).
/// </summary>
/// <remarks>
/// Only Media Foundation's Source Reader (<see cref="VideoFirstFrame"/>), which turns a turned video
/// itself. <c>MediaComposition</c>, used before for those, filled part of an HEVC portrait video's frame
/// with green (d12); a video the Source Reader can't read keeps the message's small picture.
/// </remarks>
internal sealed class VideoFrameMaker : IVideoFrameMaker
{
    private const double Quality = 0.85;

    public async Task<VideoFrameMade> MakeAsync(string video, string jpeg, int maxWidth, CancellationToken ct = default)
    {
        try
        {
            if (await Task.Run(() => VideoFirstFrame.Read(video), ct).ConfigureAwait(false) is not { } frame) return new VideoFrameMade(VideoFrameWay.None, 0, 0);
            await WriteAsync(jpeg, frame.Pixels, frame.Width, frame.Height, maxWidth).ConfigureAwait(false);
            return new VideoFrameMade(VideoFrameWay.SourceReader, frame.Width, frame.Height);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException)
        {
            // A video Windows can't read keeps the message's small picture (SEC-FILE-08).
            return new VideoFrameMade(VideoFrameWay.None, 0, 0);
        }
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