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

    /// <summary>
    /// What the rules read of a video: its sides as stored, its bits a second (picture and sound; 0 when
    /// Windows doesn't say) and whether phones play it as it is (<c>Playable</c>). Numbers only, so
    /// that the tests check each rule with made-up ones (People.App.Tests, <c>VideoRulesTests</c>).
    /// </summary>
    public readonly record struct Facts(uint Width, uint Height, uint Bitrate, bool Playable)
    {
        public uint Longer => Math.Max(Width, Height);
        public uint Shorter => Math.Min(Width, Height);
    }

    public static Facts FactsOf(VideoProperties properties, MediaEncodingProfile? theirs, string source) =>
        new(properties.Width, properties.Height, properties.Bitrate, Playable(theirs, source));

    /// <summary>
    /// Whether a video goes as it is for <paramref name="size"/>: phones play it (<c>Playable</c>), its
    /// bits (picture and sound together) are no more than the copy's with some room, and it is no larger than
    /// the copy or within 720p. 31 Dec, the tester's 50-minute video: 1280 by 720 at 0.14 Mbit/s, H.264 without
    /// sound; the phone sent it as it is, and its 850-pixel copy took 5 minutes and came out larger.
    /// </summary>
    public static bool Fits(Facts video, Size size)
    {
        var sides = video.Longer <= size.LongSide || (video.Shorter <= ShortSide && video.Longer <= Hd.LongSide);
        return sides && (video.Bitrate == 0 || video.Bitrate <= size.MostBits * 5 / 4) && video.Playable;
    }

    public static bool Fits(VideoProperties properties, MediaEncodingProfile? theirs, string source, Size size) =>
        Fits(FactsOf(properties, theirs, source), size);

    /// <summary>
    /// Whether every phone plays the file as it is: H.264 video, AAC sound or none (<paramref name="audio"/>
    /// null), in an MP4 file, which the core names video/mp4 by its extension. HEVC (many phones' camera
    /// videos) and other kinds get a copy. The turn, the place of its index (moov) and a varying frame rate
    /// are left as they are: the phone sends its own camera videos with them, and played the 50-minute one,
    /// whose index is at its end.
    /// </summary>
    public static bool Playable(string? video, string? audio, string source) => AsItIs(video, audio, source, original: false);

    /// <summary>The same for the streams Windows read; a file it can't read isn't (null).</summary>
    public static bool Playable(MediaEncodingProfile? theirs, string source) => AsItIs(theirs, source, original: false);

    /// <summary>
    /// Whether Original sends the file as it is (UX-CHAT-131): H.264 or HEVC video, AAC sound or none, in an
    /// MP4 or QuickTime file, as phones send their own camera videos. Another one goes as its HD copy.
    /// </summary>
    public static bool OriginalAsItIs(string? video, string? audio, string source) => AsItIs(video, audio, source, original: true);

    public static bool OriginalAsItIs(MediaEncodingProfile? theirs, string source) => AsItIs(theirs, source, original: true);

    private static bool AsItIs(MediaEncodingProfile? theirs, string source, bool original) =>
        theirs is not null && AsItIs(theirs.Video?.Subtype, theirs.Audio is null ? null : theirs.Audio.Subtype ?? string.Empty, source, original);

    private static bool AsItIs(string? video, string? audio, string source, bool original)
    {
        static bool Is(string? subtype, string name) => string.Equals(subtype, name, StringComparison.OrdinalIgnoreCase);
        var extension = Path.GetExtension(source).ToLowerInvariant();
        return (Is(video, MediaEncodingSubtypes.H264) || (original && Is(video, MediaEncodingSubtypes.Hevc)))
            && (audio is null || Is(audio, MediaEncodingSubtypes.Aac))
            && (extension is ".mp4" or ".m4v" || (original && extension == ".mov"));
    }

    /// <summary>Whether Original makes a difference for a video: its standard copy isn't the file itself.</summary>
    public static bool OriginalMatters(Facts video) => !Fits(video, Standard);

    /// <summary>The file's streams as Windows reads them; null when it can't.</summary>
    public static async Task<MediaEncodingProfile?> ProfileAsync(string source, CancellationToken ct)
    {
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(ct).ConfigureAwait(false);
            return await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether HD makes a difference for a video (31 Dec: the panel says when it doesn't): it is
    /// larger than its standard copy and doesn't go as it is. The one rule for the panel's HD button
    /// (<see cref="EstimateAsync"/>) and for sending (<c>MediaPreparer</c>), so that they can't disagree.
    /// </summary>
    public static bool HdMatters(Facts video) => video.Longer > Standard.LongSide && !Fits(video, Standard);

    public static bool HdMatters(VideoProperties properties, MediaEncodingProfile? theirs, string source) => HdMatters(FactsOf(properties, theirs, source));

    /// <summary>
    /// What a video's HD copy is (<c>MediaPreparer.HdOfVideoAsync</c>): the file itself when phones play it and
    /// it fits 720p (<see cref="Fits(Facts, Size)"/> with <see cref="Hd"/>), else a 720p copy of it.
    /// </summary>
    public static bool HdIsTheFile(Facts video) => Fits(video, Hd);

    /// <summary>Within 720p: a playable file this small is never replaced by a larger copy of it.</summary>
    public static bool Within720p(Facts video) => video.Shorter <= ShortSide && video.Longer <= Hd.LongSide;

    public static bool Within720p(VideoProperties properties) => Within720p(new Facts(properties.Width, properties.Height, 0, false));

    /// <summary>
    /// The sound of a copy, in bits a second: at most 128 kbit/s and never more than the video's own. The
    /// profile's own is 192 kbit/s whatever the video has.
    /// </summary>
    private const uint MostSoundBits = 128_000;

    /// <summary>
    /// Media Foundation's <c>MF_MT_VIDEO_ROTATION</c>: a phone's portrait video is stored on its side with
    /// this turn, which the copy keeps, as Microsoft Learn's MediaCapture orientation sample sets it.
    /// </summary>
    private static readonly Guid VideoRotation = new("C380465D-2271-428C-9B83-ECEA3B4A85C1");

    /// <summary>
    /// Writes the copy of <paramref name="source"/> at <paramref name="size"/> to <paramref name="destination"/>
    /// and returns its sides as it shows; null when the video already fits, or Windows can't make a copy that
    /// shows as the video does (then it goes as it is). <paramref name="always"/>: a copy even then, for a file
    /// whose place the core couldn't take out (UX-CHAT-131). A cancelled copy throws.
    /// </summary>
    public static async Task<(int Width, int Height)?> MakeAsync(string source, string destination, VideoProperties properties, Size size, CancellationToken ct,
        IProgress<double>? progress = null, bool always = false)
    {
        var (width, height) = ((int)properties.Width, (int)properties.Height);
        if (width <= 0 || height <= 0) return null;
        var theirs = await ProfileAsync(source, ct).ConfigureAwait(false);
        if (!always && Fits(properties, theirs, source, size)) return null;
        var turn = Turn(properties.Orientation);
        var (copyWidth, copyHeight) = Fit(width, height, size.LongSide);
        // Windows frees the transcoder's memory itself 1 to 6 s after a copy, with no .NET collection and
        // nothing released by hand (VideoCopyMemoryTests, 97 s 1080p: 244 MB peak, back to 105 MB).
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(ct).ConfigureAwait(false);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
            profile.Video.Width = (uint)copyWidth;
            profile.Video.Height = (uint)copyHeight;
            var (videoBits, soundBits) = Bits(profile, theirs, size);
            profile.Video.Bitrate = videoBits;
            if (profile.Audio is not null && soundBits > 0) profile.Audio.Bitrate = soundBits;
            if (theirs?.Video?.FrameRate is { Numerator: > 0, Denominator: > 0 } rate && rate.Numerator / rate.Denominator < MostFrames)
            {
                profile.Video.FrameRate.Numerator = rate.Numerator;
                profile.Video.FrameRate.Denominator = rate.Denominator;
            }
            if (turn != 0) profile.Video.Properties[VideoRotation] = (uint)turn;
            // A video without sound gets none: an audio stream the source lacks fails the copy.
            if (theirs is { Audio: null }) profile.Audio = null;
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
            if (shows.Width <= 0 || Math.Abs((double)shows.Width / shows.Height - (double)wanted.Width / wanted.Height) >= 0.02) return null;
            // Windows' encoder doesn't keep very low rates: the 50-minute video's copy came out at 0.21 Mbit/s
            // for 0.14 asked, 79.6 MB for a 53 MB file. A playable file within 720p then goes as it is.
            if (!always && new FileInfo(destination).Length >= new FileInfo(source).Length && Playable(theirs, source) && Within720p(properties)) return null;
            return shows;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The bits a second the copy is made with: <paramref name="size"/>'s most, never more than the video's
    /// own; its sound at most <see cref="MostSoundBits"/> and never more than the video's own, none without.
    /// </summary>
    private static (uint Video, uint Sound) Bits(MediaEncodingProfile copy, MediaEncodingProfile? theirs, Size size)
    {
        var video = Math.Min(copy.Video.Bitrate, size.MostBits);
        if (theirs?.Video is { Bitrate: > 0 } own) video = Math.Min(video, own.Bitrate);
        if (theirs is { Audio: null }) return (video, 0);
        var sound = Math.Min(copy.Audio?.Bitrate ?? 0, MostSoundBits);
        if (theirs?.Audio is { Bitrate: > 0 } ownSound) sound = Math.Min(sound, ownSound.Bitrate);
        return (video, sound);
    }

    /// <summary>The container's share beside the streams: 2 % in the copies made on 29 Dec (2.70 and 3.84 MB, 11 s).</summary>
    private const double Container = 1.02;

    /// <summary>
    /// The bytes the message of <paramref name="source"/> will have (d12, UX-CHAT-127), standard and HD,
    /// without encoding: its length at the bits <see cref="MakeAsync"/> asks for, sound included, never more
    /// than the file; the file's own when it goes as it is. With HD a video that fits the standard copy goes
    /// alone, and one that fits the HD copy goes as it is. With Original the file goes as it is, as a video
    /// where phones send theirs so (<c>AsItIs</c>), else as a document. The encoder's real rate is a few per
    /// cent off.
    /// </summary>
    public static async Task<(long Standard, long Hd, bool HdMatters, bool OriginalMatters, bool AsItIs)> EstimateAsync(string source, VideoProperties properties,
        long fileBytes, CancellationToken ct)
    {
        // Windows can't tell its streams (null): the copy's own bits stand for them.
        var theirs = await ProfileAsync(source, ct).ConfigureAwait(false);
        var copy = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        long Estimate(Size size)
        {
            if (properties.Width == 0 || properties.Height == 0 || Fits(properties, theirs, source, size)) return fileBytes;
            var (video, sound) = Bits(copy, theirs, size);
            return Math.Min(fileBytes, (long)(properties.Duration.TotalSeconds * (video + sound) / 8 * Container));
        }
        var standard = Estimate(Standard);
        var facts = FactsOf(properties, theirs, source);
        var matters = HdMatters(facts);
        return (standard, matters ? Estimate(Hd) : standard, matters, OriginalMatters(facts), OriginalAsItIs(theirs, source));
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
