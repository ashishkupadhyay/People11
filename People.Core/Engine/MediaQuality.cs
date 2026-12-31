namespace People.Core.Engine;

/// <summary>
/// When a photo or video shows "HD", as on the phone (d9 retest, Ashish's videos of 29 Dec, numbers from
/// the store): a photo when its HD copy came; a video also when it is 720p or more, which is what the
/// phone does. Its 12 s camera video sent as "Standard" came at 478 by 850 without the badge and as "HD"
/// at 720 by 1280 with it; a 50 minute 1280 by 720 video sent both ways came as the same file, and the
/// phone showed HD on both.
/// A photo also when it is larger than a standard copy, sent or received alike (d16: the tester's 3840 by
/// 2160 photo sent as Original showed HD on the phone and nothing in People).
/// </summary>
public static class MediaQuality
{
    /// <summary>A video's shorter side from which it shows HD.</summary>
    public const int HdVideoShortSide = 720;

    /// <summary>A standard photo's longer side at most, the phone's and People's (MediaPreparer); a photo larger than it shows HD.</summary>
    public const int StandardPhotoSide = 1600;

    public static bool ShowsHd(MessageKind kind, bool hdCopy, long? width, long? height) =>
        hdCopy || (width is > 0 and long w && height is > 0 and long h && kind switch
        {
            MessageKind.Video => Math.Min(w, h) >= HdVideoShortSide,
            MessageKind.Image => Math.Max(w, h) > StandardPhotoSide,
            _ => false,
        });
}