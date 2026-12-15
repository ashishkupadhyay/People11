namespace People.Core.Models;

/// <summary>
/// What a photo or video the app sends carries besides the file (plan-02 part 2e, UX-CHAT-35,
/// F-MED-13): a small JPEG preview, the width and height, and a video's length. The phone shows
/// them before it downloads the file. 0 or <see langword="null"/> means "not known"; the bridge
/// checks each value again and sends without any that fail.
/// </summary>
public sealed record MediaSendDetails(byte[]? Thumbnail, int Width, int Height, int Seconds)
{
    /// <summary>Longest side of the preview, in pixels: what phones send (measured 2026-12-15).</summary>
    public const int PreviewLongestSide = 72;

    /// <summary>Largest preview the bridge accepts (its <c>MAX_THUMBNAIL_BYTES</c>).</summary>
    public const int MaxThumbnailBytes = 16 * 1024;

    /// <summary>
    /// The details stored on a message, or <see langword="null"/> for anything but a photo or
    /// video, or when none were read.
    /// </summary>
    public static MediaSendDetails? From(MessageContent? content)
    {
        if (content is null || content.Type is not (MessageContentType.Image or MessageContentType.Video))
            return null;
        var seconds = content.Type == MessageContentType.Video ? content.DurationSeconds ?? 0 : 0;
        var width = content.MediaWidth ?? 0;
        var height = content.MediaHeight ?? 0;
        var thumbnail = content.ThumbnailData is { Length: > 0 and <= MaxThumbnailBytes } t ? t : null;
        if (thumbnail is null && width <= 0 && height <= 0 && seconds <= 0)
            return null;
        return new MediaSendDetails(thumbnail, Math.Max(0, width), Math.Max(0, height), Math.Max(0, seconds));
    }

    /// <summary>
    /// The size of a preview that keeps the picture's shape with its longest side at most
    /// <see cref="PreviewLongestSide"/> pixels. A picture smaller than that keeps its size.
    /// </summary>
    public static (int Width, int Height) PreviewSize(int width, int height)
    {
        if (width <= 0 || height <= 0) return (0, 0);
        var longest = Math.Max(width, height);
        if (longest <= PreviewLongestSide) return (width, height);
        var scale = (double)PreviewLongestSide / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}
