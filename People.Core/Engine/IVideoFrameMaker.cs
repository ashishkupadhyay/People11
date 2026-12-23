namespace People.Core.Engine;

/// <summary>How a video's frame came: for the measurements only (<see cref="Diagnostics.PerfProbe"/>).</summary>
public enum VideoFrameWay
{
    /// <summary>Windows couldn't read the video: the message's small picture stays.</summary>
    None,
    /// <summary>The frame kept from before.</summary>
    Kept,
    /// <summary>Media Foundation's Source Reader, in software.</summary>
    SourceReader,
    /// <summary><c>Windows.Media.Editing</c>, for what the Source Reader can't do (a turned video).</summary>
    Composition,
}

/// <summary>What making a frame gave: how, and the video's size in pixels (0 when unknown).</summary>
public readonly record struct VideoFrameMade(VideoFrameWay Way, int VideoWidth, int VideoHeight);

/// <summary>Makes a video's first frame as a JPEG. The app's is Windows'; the tests have their own.</summary>
public interface IVideoFrameMaker
{
    /// <summary>
    /// Writes <paramref name="video"/>'s first frame to <paramref name="jpeg"/>, at most
    /// <paramref name="maxWidth"/> pixels wide. <see cref="VideoFrameWay.None"/> when Windows can't
    /// read the video; nothing is left then.
    /// </summary>
    Task<VideoFrameMade> MakeAsync(string video, string jpeg, int maxWidth, CancellationToken ct = default);
}
