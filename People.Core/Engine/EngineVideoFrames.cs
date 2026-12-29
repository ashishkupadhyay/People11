using System.Diagnostics;
using People.Core.Diagnostics;

namespace People.Core.Engine;

/// <summary>
/// A downloaded video's first frame, made once and kept as a small JPEG beside the video in the media
/// folder (plan-09 performance, 2026-12-23): later the bubble decodes it like a photo, instead of
/// decoding the video each time it is shown. Before, each frame took 221 to 956 ms and raised memory by
/// 44 to 111 MB, held until .NET next collected (C3b retest 3).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>It is called <c>"&lt;video file&gt;.frame.jpg"</c>, the core's <c>files::frame_name</c>. The core
/// counts its size towards the folder's 5 GB limit and deletes it with its video (the limit, Free up
/// space). Linking the account again deletes the whole folder (<see cref="EngineMedia.DeleteAll"/>).</item>
/// <item>One frame is made at a time: each takes Windows' video decoder for a moment.</item>
/// <item>It is written as <c>".part"</c> and gets its name only when whole, so a frame with its name is
/// always whole (<c>ARCH-DATA-17</c>). One that is missing, or no longer whole (it doesn't start and
/// end as a JPEG does), is made again.</item>
/// <item>The frame is the app's own picture of a received file, in the app's own folder; it never goes
/// to Explorer's thumbnail cache (<c>SEC-DATA-08</c>).</item>
/// </list>
/// </remarks>
public sealed class EngineVideoFrames(EngineMedia media, IVideoFrameMaker maker)
{
    /// <summary>
    /// The frame's width in pixels at most: the bubble's 260 epx at 200 % scale. A narrower video keeps
    /// its own width.
    /// </summary>
    public const int Width = 520;

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Where <paramref name="video"/>'s frame is kept.</summary>
    public static string PathFor(string video) => video + ".frame.jpg";

    /// <summary>
    /// Message <paramref name="message"/>'s frame of <paramref name="video"/>: kept from before, or made
    /// now. <c>Made</c> when it is new, so a bubble showing an older one decodes it again. Null when
    /// Windows can't read the video, or the video went meanwhile.
    /// </summary>
    public async Task<(string? Path, bool Made)> GetAsync(long message, string video, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(video);
        // Never beside a file of the user's own, such as a video being sent: only in the media folder.
        if (!media.Holds(video)) return (null, false);
        var frame = PathFor(video);
        var asked = Stopwatch.GetTimestamp();
        if (await Task.Run(() => IsWhole(frame), ct).ConfigureAwait(false))
        {
            PerfProbe.FrameEnded(VideoFrameWay.Kept, Ms(asked), 0, 0, 0, Bytes(frame), default, default);
            return (frame, false);
        }

        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Made while this one waited.
            if (IsWhole(frame)) return (frame, true);
            if (!File.Exists(video)) return (null, false);
            var before = PerfProbe.Reading.Now();
            var started = Stopwatch.GetTimestamp();
            var part = frame + ".part";
            Delete(frame);
            var made = await maker.MakeAsync(video, part, Width, ct).ConfigureAwait(false);
            var kept = made.Way != VideoFrameWay.None && IsWhole(part) && await KeepAsync(message, part, frame).ConfigureAwait(false);
            PerfProbe.FrameEnded(kept ? made.Way : VideoFrameWay.None, Ms(asked), Ms(started), made.VideoWidth, made.VideoHeight,
                kept ? Bytes(frame) : 0, before, PerfProbe.Reading.Now());
            if (!kept)
            {
                Delete(part);
                return (null, false);
            }
            return (frame, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder can't be written now (full disk, the file open elsewhere): the small picture stays.
            return (null, false);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Names the whole frame and tells the core its size; false, and nothing left, when the video went meanwhile.</summary>
    private async Task<bool> KeepAsync(long message, string part, string frame)
    {
        File.Move(part, frame, overwrite: true);
        bool here;
        try
        {
            here = await media.Engine.FrameKeptAsync(message, new FileInfo(frame).Length, media.Folder).ConfigureAwait(false);
        }
        catch (EngineException)
        {
            // Not counted, so not kept: the folder's limit must see every byte in it.
            here = false;
        }
        if (!here) Delete(frame);
        return here;
    }

    /// <summary>A JPEG starts with FF D8 and ends with FF D9: one cut short by a crash doesn't.</summary>
    public static bool IsWhole(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.None);
            if (file.Length < 4) return false;
            Span<byte> start = stackalloc byte[2], end = stackalloc byte[2];
            file.ReadExactly(start);
            file.Seek(-2, SeekOrigin.End);
            file.ReadExactly(end);
            return start[0] == 0xFF && start[1] == 0xD8 && end[0] == 0xFF && end[1] == 0xD9;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Open in another app: it is made again, or deleted with its video, later.
        }
    }

    private static long Bytes(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long Ms(long from) => (long)Stopwatch.GetElapsedTime(from).TotalMilliseconds;
}
