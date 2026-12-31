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
/// A video's copies (plan-09 D4b, UX-CHAT-35), H.264 in MP4, after what the phone sent of Ashish's 12 s
/// camera video on 29 Dec (14 MB, numbers from the store): "Standard" at 478 by 850 and 1.7 Mbit/s,
/// "HD" at 720 by 1280. Windows' own transcoder reads and writes the file in pieces (Media Foundation),
/// so a long video costs no more memory than a short one; it runs off the UI thread, with the hardware
/// encoder where there is one. How far a copy is goes to the bubble's ring (d15).
/// </summary>
internal static class VideoCopy
{
    /// <summary>What a copy may be: its longer side and its most bits a second.</summary>
    public readonly record struct Size(int LongSide, uint MostBits);

    /// <summary>The standard copy: the phone's was 478 by 850 at 1.69 Mbit/s for the picture.</summary>
    public static readonly Size Standard = new(850, 1_700_000);

    /// <summary>
    /// The HD copy: 720p, as the phone's. Its picture had 0.56 Mbit/s, less than its standard copy; Windows'
    /// encoder at that rate looks worse than the standard copy, so the HD copy keeps 2.5 Mbit/s at most, and
    /// never more than the video's own.
    /// </summary>
    public static readonly Size Hd = new(1280, 2_500_000);

    /// <summary>The 720p HD copy's shorter side.</summary>
    public const int ShortSide = 720;

    /// <summary>At most 30 frames a second, as <see cref="VideoEncodingQuality.HD720p"/> has.</summary>
    private const uint MostFrames = 30;

    /// <summary>Whether a video already fits <paramref name="size"/>, with some room in its bits: then it goes as it is.</summary>
    public static bool Fits(VideoProperties properties, Size size) =>
        Math.Max(properties.Width, properties.Height) <= size.LongSide && (properties.Bitrate == 0 || properties.Bitrate <= size.MostBits * 5 / 4);

    /// <summary>
    /// Media Foundation's <c>MF_MT_VIDEO_ROTATION</c>: a phone's portrait video is stored on its side with
    /// this turn, which the copy keeps, as Microsoft Learn's MediaCapture orientation sample sets it.
    /// </summary>
    private static readonly Guid VideoRotation = new("C380465D-2271-428C-9B83-ECEA3B4A85C1");

    /// <summary>
    /// Writes the copy of <paramref name="source"/> at <paramref name="size"/> to <paramref name="destination"/>
    /// and returns its sides as it shows; null when the video already fits, or Windows can't make a copy that
    /// shows as the video does (then it goes as it is). A cancelled copy throws.
    /// </summary>
    public static async Task<(int Width, int Height)?> MakeAsync(string source, string destination, VideoProperties properties, Size size, CancellationToken ct,
        IProgress<double>? progress = null)
    {
        var (width, height) = ((int)properties.Width, (int)properties.Height);
        if (width <= 0 || height <= 0 || Fits(properties, size)) return null;
        var turn = Turn(properties.Orientation);
        var (copyWidth, copyHeight) = Fit(width, height, size.LongSide);
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(ct).ConfigureAwait(false);
            var theirs = await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(ct).ConfigureAwait(false);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
            profile.Video.Width = (uint)copyWidth;
            profile.Video.Height = (uint)copyHeight;
            profile.Video.Bitrate = Bits(profile, theirs, size).Video;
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
            // Its progress is Windows' own, 0 to 100 (TranscodeAsync, IAsyncActionWithProgress<double>).
            await (progress is null ? prepared.TranscodeAsync().AsTask(ct) : prepared.TranscodeAsync().AsTask(ct, progress)).ConfigureAwait(false);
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

    /// <summary>The bits a second the copy is made with: <paramref name="size"/>'s most, never more than the video's own; its sound's, none without.</summary>
    private static (uint Video, uint Sound) Bits(MediaEncodingProfile copy, MediaEncodingProfile? theirs, Size size)
    {
        var video = Math.Min(copy.Video.Bitrate, size.MostBits);
        if (theirs?.Video is { Bitrate: > 0 } own) video = Math.Min(video, own.Bitrate);
        return (video, theirs is { Audio: null } ? 0 : copy.Audio?.Bitrate ?? 0);
    }

    /// <summary>The container's share beside the streams: 2 % in the copies made on 29 Dec (2.70 and 3.84 MB, 11 s).</summary>
    private const double Container = 1.02;

    /// <summary>
    /// The bytes the message of <paramref name="source"/> will have (d12, UX-CHAT-127), standard and HD,
    /// without encoding: its length at the bits <see cref="MakeAsync"/> asks for, sound included, never
    /// more than the file; the file's own when it goes as it is. With HD a video that fits the standard
    /// copy goes alone, and one that fits the HD copy goes as it is. The encoder's real rate is a
    /// few per cent off.
    /// </summary>
    public static async Task<(long Standard, long Hd)> EstimateAsync(string source, VideoProperties properties, long fileBytes, CancellationToken ct)
    {
        MediaEncodingProfile? theirs = null;
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(ct).ConfigureAwait(false);
            theirs = await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            // Windows can't tell its streams: the copy's own bits stand for them.
        }
        var copy = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        long Estimate(Size size)
        {
            if (properties.Width == 0 || properties.Height == 0 || Fits(properties, size)) return fileBytes;
            var (video, sound) = Bits(copy, theirs, size);
            return Math.Min(fileBytes, (long)(properties.Duration.TotalSeconds * (video + sound) / 8 * Container));
        }
        var standard = Estimate(Standard);
        return (standard, Fits(properties, Standard) ? standard : Estimate(Hd));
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

    /// <summary>The stored sides scaled to a longer side of at most <paramref name="longSide"/>, even, as H.264 needs.</summary>
    internal static (int Width, int Height) Fit(int width, int height, int longSide)
    {
        var scale = Math.Min(1, (double)longSide / Math.Max(width, height));
        static int Even(double side) => Math.Max(2, (int)Math.Round(side / 2) * 2);
        return (Even(width * scale), Even(height * scale));
    }
}
