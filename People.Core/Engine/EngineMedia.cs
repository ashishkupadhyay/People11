using People.Core.Helpers;
using People.Core.Models;

namespace People.Core.Engine;

/// <summary>
/// The new core's received files (plan-09 C3a): the folder they are kept in, which kinds download by
/// themselves, and what a failed download tells the user. The core downloads into <see cref="Folder"/>
/// (<c>LocalCache\media</c>, ADR-P3), three at once, with Mark-of-the-Web (SEC-FILE-01), and keeps the
/// folder under 5 GB (plan C3 decision 6) by dropping the files viewed longest ago (ARCH-DATA-16).
/// </summary>
public sealed class EngineMedia(IEngineClient engine, string folder, string? avatars = null)
{
    /// <summary>
    /// Larger photos and stickers aren't decoded in the app (SEC-FILE-08): the bubble keeps its small
    /// picture, and the viewer offers "Save as". Their pixel sides come from the message.
    /// </summary>
    public const long MaxPictureBytes = 64L * 1024 * 1024;
    public const long MaxPictureSide = 16_384;

    public string Folder { get; } = folder;

    public IEngineClient Engine => engine;

    /// <summary>
    /// Kinds that download when they come into view in the open chat (plan C3 decision 1). Videos,
    /// audio and documents wait for a click. Voice notes come by themselves too since C3b, as on the phone.
    /// </summary>
    public static bool DownloadsBySelf(MessageKind kind) => kind is MessageKind.Image or MessageKind.Sticker or MessageKind.Voice;

    /// <summary>Voice notes and audio files play in the bubble (C3b, F-MED-03); voice notes have a waveform.</summary>
    public static bool PlaysInBubble(MessageKind kind) => kind is MessageKind.Voice or MessageKind.Audio;

    /// <summary>Photos and videos open in the viewer (UX-CHAT-26).</summary>
    public static bool OpensInViewer(MessageKind kind) => kind is MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.VideoNote;

    public static bool IsVideo(MessageKind kind) => kind is MessageKind.Video or MessageKind.Gif or MessageKind.VideoNote;

    /// <summary>The file's full path when the core has it; the core stores only its plain name (SEC-FILE-04).</summary>
    public string? PathOf(MediaRow? media) =>
        media is { State: MediaState.Here, LocalPath: { Length: > 0 } name } && Path.GetFileName(name) == name
            ? Path.Combine(Folder, name)
            : null;

    /// <summary>Whether a picture of <paramref name="media"/>'s size may be decoded (SEC-FILE-08).</summary>
    public static bool MayDecode(MediaRow? media) =>
        media is not null
        && (media.Size ?? 0) <= MaxPictureBytes
        && (media.Width ?? 0) <= MaxPictureSide
        && (media.Height ?? 0) <= MaxPictureSide;

    /// <summary><paramref name="again"/>: the user's "Try again" of a file that failed for good.</summary>
    public Task<string> DownloadAsync(long message, bool again = false) => engine.DownloadAsync(message, Folder, again);

    /// <summary>
    /// The core remembers that the phone no longer has the file, or that its copy can't be opened
    /// (C3b retest 3): it never downloads by itself, and a click says so at once.
    /// </summary>
    public static bool FailedForGood(MediaRow? media) => media?.State is MediaState.Expired or MediaState.Unreadable;

    /// <summary>
    /// The error bar offers "Try again" only when a new try can help: the phone didn't answer
    /// (UX-CHAT-34). "No longer available" and "can't be downloaded on this PC" are final answers;
    /// the core asks the phone again after 30 days for the second, on a click.
    /// </summary>
    public static bool MayTryAgain(EngineError error) => error is EngineError.NoAnswer;

    public bool Cancel(long message) => engine.CancelDownload(message);

    /// <summary>A link's or document's larger preview (C3a retest); fetched when the bubble shows.</summary>
    public Task<string> PreviewAsync(long message) => engine.PreviewAsync(message, Folder);

    /// <summary>Chat <paramref name="chat"/>'s downloaded files (UX-CHAT-52).</summary>
    public Task<ChatMedia> ChatSizeAsync(long chat) => engine.ChatMediaAsync(chat);

    /// <summary>Free up space: chat <paramref name="chat"/>'s files leave this PC; its messages stay (UX-CHAT-52).</summary>
    public Task<ChatMedia> FreeChatAsync(long chat) => engine.FreeChatMediaAsync(chat, Folder);

    /// <summary>The larger preview's full path when the core has it.</summary>
    public string? PathOf(SharpPreviewRow? preview) =>
        preview is { State: MediaState.Here, LocalPath: { Length: > 0 } name } && Path.GetFileName(name) == name
            ? Path.Combine(Folder, name)
            : null;

    /// <summary>
    /// The link card's picture goes across the top, as on Android, when it is wide enough to fill the
    /// bubble: a larger preview, or a small one at least <see cref="WideCardMinWidth"/> wide and wider
    /// than tall. Otherwise the small square picture sits at the side (UX-CHAT-31).
    /// </summary>
    public const long WideCardMinWidth = 200;

    public static bool IsWideCard(SharpPreviewRow? preview, int thumbnailWidth, int thumbnailHeight)
    {
        if (preview is { State: not MediaState.Expired })
        {
            var (w, h) = (preview.Width ?? 0, preview.Height ?? 0);
            // Unknown sides: the larger preview is a page's picture, wide on nearly every site.
            return w == 0 || h == 0 || w >= h;
        }
        return thumbnailWidth >= WideCardMinWidth && thumbnailWidth >= thumbnailHeight;
    }

    /// <summary>How a failed download is told (UX-CHAT-34): these three, and no connection, get the error bar.</summary>
    public static MediaDownloadFailure FailureOf(EngineError error) => error switch
    {
        EngineError.Gone => MediaDownloadFailure.Unavailable,
        EngineError.NoAnswer => MediaDownloadFailure.PhoneDidNotAnswer,
        EngineError.Unreadable => MediaDownloadFailure.CopyCantBeOpened,
        _ => MediaDownloadFailure.TryAgain,
    };

    /// <summary>
    /// The error bar's words for a failed download, or <see langword="null"/> when the bubble's
    /// download button is enough (UX-CHAT-34). Strings come from <c>.resw</c> through <paramref name="text"/>.
    /// </summary>
    public static string? FailureText(MessageRow row, bool isGroup, EngineError error, Func<string, string> text)
    {
        var kind = text(MediaDownloadStrings.KindKey(row.Kind switch
        {
            MessageKind.Image or MessageKind.Sticker => MessageContentType.Image,
            MessageKind.Video or MessageKind.Gif or MessageKind.VideoNote => MessageContentType.Video,
            MessageKind.Audio or MessageKind.Voice => MessageContentType.Audio,
            _ => MessageContentType.Document,
        }));
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        // C3a test: offline, the ring flashed and the button came back with no word of why.
        if (error == EngineError.Network) return text("MediaDownloadNoConnection");
        switch (FailureOf(error))
        {
            case MediaDownloadFailure.Unavailable:
                var name = row.Sender.Name is { Length: > 0 } ? MessageText.SenderName(row.Sender, text) : null;
                var key = MediaDownloadStrings.UnavailableTextKey(row.IsMine, isGroup, name is not null);
                return string.Format(culture, text(key), kind, name);
            case MediaDownloadFailure.PhoneDidNotAnswer:
                return text("MediaDownloadPhoneDidNotAnswer");
            case MediaDownloadFailure.CopyCantBeOpened:
                return string.Format(culture, text("MediaDownloadCopyCantBeOpened"), kind);
            default:
                return null;
        }
    }

    /// <summary>
    /// Deletes the media folder and the profile photos (C3b): on linking again, with the account's
    /// other files (ARCH-DATA-18, SEC-DATA-14). Only once the core is shut down, so nothing is
    /// downloading into them.
    /// </summary>
    public void DeleteAll()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        if (avatars is not null && Directory.Exists(avatars)) Directory.Delete(avatars, recursive: true);
    }
}
