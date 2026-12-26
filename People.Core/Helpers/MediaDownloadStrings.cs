using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// Which <c>.resw</c> strings a failed download shows (UX-CHAT-34). The app looks the keys up;
/// keeping the choice here lets it be tested without the WinUI resource loader.
/// </summary>
public static class MediaDownloadStrings
{
    /// <summary>
    /// The one place that picks the error bar's text for a failure (UX-CHAT-34, Ashish, 26 Dec); null when
    /// the bubble's button coming back says enough. Every text takes the kind as {0} ("photo", "video",
    /// "audio", "file") and the sender's name as {1}; those without them ignore them. No case for a chat,
    /// a number or a business.
    /// <list type="bullet">
    /// <item>The phone sent a copy this PC can't open: "This photo can't be downloaded on this PC. You can
    /// still open it on your phone."</item>
    /// <item>The sender's phone answered that it no longer has the file: "... If it won't open on your
    /// phone either, ask {1} to send it again." (or "the sender" with no name), or for the user's own
    /// message "... it can't be recovered." The answer isn't reliable for old media (a business's picture
    /// was still on the phone, C5 retest 3), so the text holds either way.</item>
    /// <item>The phone didn't answer: check it and try again.</item>
    /// </list>
    /// </summary>
    public static string? TextKey(MediaDownloadFailure failure, bool isOwn, bool hasSenderName) => failure switch
    {
        MediaDownloadFailure.CopyCantBeOpened => "MediaDownloadNotOnThisPc",
        MediaDownloadFailure.Unavailable when isOwn => "MediaDownloadGoneOwn",
        MediaDownloadFailure.Unavailable => hasSenderName ? "MediaDownloadGoneAskSender" : "MediaDownloadGoneAskTheSender",
        MediaDownloadFailure.PhoneDidNotAnswer => "MediaDownloadPhoneDidNotAnswer",
        _ => null,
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
