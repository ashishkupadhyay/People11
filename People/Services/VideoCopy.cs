using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace People.Services;

/// <summary>
/// A video's standard copy for HD (plan-09 D4b, choice B, UX-CHAT-35): 720p H.264 in MP4, as the phone
/// sends a video's standard copy beside its HD one. Windows' own transcoder reads and writes the file in
/// pieces (Media Foundation), so a long video costs no more memory than a short one; it runs off the UI
/// thread, with the hardware encoder where there is one.
/// </summary>
internal static class VideoCopy
{
    /// <summary>The copy's shorter side: 720p.</summary>
    public const int ShortSide = 720;

    /// <summary>At most 30 frames a second, as <see cref="VideoEncodingQuality.HD720p"/> has.</summary>
    private const uint MostFrames = 30;

    /// <summary>
    /// At most 2.5 Mbit/s, about what a phone's standard copy has: Windows' 720p profile asks for
    /// several times that, which made the "smaller" copy half the size of a 1080p original.
    /// </summary>
    private const uint MostBits = 2_500_000;

    /// <summary>
    /// Media Foundation's <c>MF_MT_VIDEO_ROTATION</c>: a phone's portrait video is stored on its side with
    /// this turn, which the copy keeps, as Microsoft Learn's MediaCapture orientation sample sets it.
    /// </summary>
    private static readonly Guid VideoRotation = new("C380465D-2271-428C-9B83-ECEA3B4A85C1");

    /// <summary>
    /// Writes the copy of <paramref name="source"/> to <paramref name="destination"/> and returns its sides
    /// as it shows; null when the video is 720p or smaller, or Windows can't make a copy that shows as
    /// the video does (then it goes as it is, without HD). A cancelled copy throws.
    /// </summary>
    public static async Task<(int Width, int Height)?> MakeAsync(string source, string destination, VideoProperties properties, CancellationToken ct)
    {
        var (width, height) = ((int)properties.Width, (int)properties.Height);
        if (width <= 0 || height <= 0 || Math.Min(width, height) <= ShortSide) return null;
        var turn = Turn(properties.Orientation);
        var (copyWidth, copyHeight) = Fit(width, height);
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(ct).ConfigureAwait(false);
            var theirs = await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(ct).ConfigureAwait(false);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
            profile.Video.Width = (uint)copyWidth;
            profile.Video.Height = (uint)copyHeight;
            profile.Video.Bitrate = Math.Min(profile.Video.Bitrate, MostBits);
            if (theirs.Video is { Bitrate: > 0 } video) profile.Video.Bitrate = Math.Min(profile.Video.Bitrate, video.Bitrate);
            if (theirs.Video?.FrameRate is { Numerator: > 0, Denominator: > 0 } rate && rate.Numerator / rate.Denominator < MostFrames)
            {
                profile.Video.FrameRate.Numerator = rate.Numerator;
                profile.Video.FrameRate.Denominator = rate.Denominator;
            }
            if (turn != 0) profile.Video.Properties[VideoRotation] = (uint)turn;
            // A video without sound gets none: an audio stream the source lacks fails the copy.
            if (theirs.Audio is null) profile.Audio = null;
            await using (File.Create(destination)) { }
            var output = await StorageFile.GetFileFromPathAsync(destination).AsTask(ct).ConfigureAwait(false);
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await transcoder.PrepareFileTranscodeAsync(input, output, profile).AsTask(ct).ConfigureAwait(false);
            if (!prepared.CanTranscode) return null;
            await prepared.TranscodeAsync().AsTask(ct).ConfigureAwait(false);
            // The copy must show as the video does: a turn lost or made twice would put it on its side.
            var made = await output.Properties.GetVideoPropertiesAsync().AsTask(ct).ConfigureAwait(false);
            var shows = Shown((int)made.Width, (int)made.Height, made.Orientation);
            var wanted = Shown(width, height, properties.Orientation);
            return shows.Width > 0 && Math.Abs((double)shows.Width / shows.Height - (double)wanted.Width / wanted.Height) < 0.02 ? shows : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The sides a video shows at, its turn applied.</summary>
    public static (int Width, int Height) Shown(int width, int height, VideoOrientation orientation) =>
        orientation is VideoOrientation.Rotate90 or VideoOrientation.Rotate270 ? (height, width) : (width, height);

    private static int Turn(VideoOrientation orientation) => orientation switch
    {
        VideoOrientation.Rotate90 => 90,
        VideoOrientation.Rotate180 => 180,
        VideoOrientation.Rotate270 => 270,
        _ => 0,
    };

    /// <summary>The stored sides scaled to a shorter side of 720, even, as H.264 needs.</summary>
    private static (int Width, int Height) Fit(int width, int height)
    {
        var scale = (double)ShortSide / Math.Min(width, height);
        static int Even(double side) => Math.Max(2, (int)Math.Round(side / 2) * 2);
        return (Even(width * scale), Even(height * scale));
    }
}
