using System;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// A downloaded video's first frame in its bubble (plan-09 performance, 2026-12-23): made once by
/// <see cref="EngineVideoFrames"/> the first time the bubble is in view, then kept as a JPEG beside the
/// video and decoded like a photo. A frame kept from before shows at once; it is checked once the
/// bubble is in view, and made again if it is missing or cut short.
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>The video whose frame this item has asked for: once per file.</summary>
    private string? _frameOf;

    /// <summary>The bubble was in view: a video that comes now gets its frame.</summary>
    private bool _inView;

    /// <summary>Video <paramref name="path"/>'s kept frame when there is one; the check that it is whole comes later.</summary>
    private string? KeptFrame(string? path)
    {
        if (path is null || !IsVideo) return null;
        var frame = EngineVideoFrames.PathFor(path);
        return System.IO.File.Exists(frame) ? frame : null;
    }

    /// <summary>Asks for the video's frame, kept or made now; one that is new is decoded again.</summary>
    private async void ShowFrame()
    {
        if (!IsVideo || FilePath is not { } video || _frameOf == video || _host.Frames is not { } frames || Row is not { } row) return;
        // The user's own video while its copy is made: the panel's frame shows (EngineMedia.PreparingFrame).
        if (!_host.Media.Holds(video)) return;
        _frameOf = video;
        try
        {
            var (frame, made) = await frames.GetAsync(row.Id, video);
            // A recycled bubble, or a file freed meanwhile.
            if (!string.Equals(FilePath, video, StringComparison.Ordinal)) return;
            if (made || frame is null) VideoFramePath = null;
            VideoFramePath = frame;
        }
        catch (OperationCanceledException)
        {
            // Nothing to show: the message's small picture stays.
        }
    }
}
