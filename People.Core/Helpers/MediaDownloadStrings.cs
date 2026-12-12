using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// Which <c>.resw</c> strings a failed download shows (UX-CHAT-34). The app looks the keys up;
/// keeping the choice here lets it be tested without the WinUI resource loader.
/// </summary>
public static class MediaDownloadStrings
{
    /// <summary>The bubble's caption, or <see langword="null"/> when nothing failed.</summary>
    public static string? CaptionKey(MediaDownloadFailure failure) => failure switch
    {
        MediaDownloadFailure.TryAgain => "MediaDownloadFailedTryAgain",
        MediaDownloadFailure.Unavailable => "MediaDownloadFailed",
        _ => null,
    };

    /// <summary>
    /// The flyout's text for a file that is gone. Each key's string has one placeholder, the kind
    /// ("photo", "video", "file"), and the "Named" ones a second, the sender's name:
    /// <list type="bullet">
    /// <item>the user's own message (sent from the phone): "Send it again if you still have it."</item>
    /// <item>a group message: "Ask {sender} to send it to the group again."</item>
    /// <item>a direct chat: "Ask {sender} to send it again."</item>
    /// <item>no name known: "the sender" instead of a name.</item>
    /// </list>
    /// </summary>
    public static string UnavailableTextKey(bool isOutgoing, bool isGroup, bool hasSenderName) =>
        isOutgoing ? "MediaDownloadUnavailableOwn"
        : (isGroup, hasSenderName) switch
        {
            (true, true) => "MediaDownloadUnavailableGroupNamed",
            (true, false) => "MediaDownloadUnavailableGroup",
            (false, true) => "MediaDownloadUnavailableNamed",
            _ => "MediaDownloadUnavailable",
        };

    /// <summary>The kind word for the flyout text: "photo", "video", "audio" or "file".</summary>
    public static string KindKey(MessageContentType type) => type switch
    {
        MessageContentType.Image => "MediaKindPhoto",
        MessageContentType.Video => "MediaKindVideo",
        MessageContentType.Audio => "MediaKindAudio",
        _ => "MediaKindFile",
    };
}
