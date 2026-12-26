using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// Which <c>.resw</c> strings a failed download shows (UX-CHAT-34). The app looks the keys up;
/// keeping the choice here lets it be tested without the WinUI resource loader.
/// </summary>
public static class MediaDownloadStrings
{
    /// <summary>
    /// The flyout's text for a file the server and the sender's phone no longer have. Its one
    /// placeholder is the kind ("photo", "video", "file"):
    /// <list type="bullet">
    /// <item>the user's own message, sent from the phone, which said it no longer has the file:
    /// "Send it again if you still have it."</item>
    /// <item>someone else's: "This photo isn't available on this PC. Open the chat on your phone to see it."
    /// The user's phone may have kept its own copy: a business's picture was there in the C5 retest 2
    /// while the business answered that it no longer had it. Asking a business to send it again does nothing.</item>
    /// </list>
    /// </summary>
    public static string UnavailableTextKey(bool isOutgoing) => isOutgoing ? "MediaDownloadUnavailableOwn" : "MediaDownloadUnavailable";

    /// <summary>The kind word for the flyout text: "photo", "video", "audio" or "file".</summary>
    public static string KindKey(MessageContentType type) => type switch
    {
        MessageContentType.Image => "MediaKindPhoto",
        MessageContentType.Video => "MediaKindVideo",
        MessageContentType.Audio => "MediaKindAudio",
        _ => "MediaKindFile",
    };
}
