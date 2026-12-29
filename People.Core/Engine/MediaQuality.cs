namespace People.Core.Engine;

/// <summary>
/// When a photo or video shows "HD", as on the phone (d9 retest, Ashish's videos of 29 Dec, numbers from
/// the store): a photo when its HD copy came; a video also when it is 720p or more, which is what the
/// phone does. Its 12 s camera video sent as "Standard" came at 478 by 850 without the badge and as "HD"
/// at 720 by 1280 with it; a 50 minute 1280 by 720 video sent both ways came as the same file, and the
/// phone showed HD on both.
/// </summary>
public static class MediaQuality
{
    /// <summary>A video's shorter side from which it shows HD.</summary>
    public const int HdVideoShortSide = 720;

    public static bool ShowsHd(MessageKind kind, bool hdCopy, long? width, long? height) =>
        hdCopy || (kind == MessageKind.Video && width is > 0 and long w && height is > 0 and long h && Math.Min(w, h) >= HdVideoShortSide);
}