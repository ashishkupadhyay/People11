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

    /// <summary>Settings' "Auto-download media" switches for photos and videos (the keys the Settings page writes).</summary>
    public const string AutoPhotosSetting = "WhatsAppAutoDownloadPhotos";
    public const string AutoVideosSetting = "WhatsAppAutoDownloadVideos";

    /// <summary>
    /// <see cref="DownloadsBySelf(MessageKind)"/> as the user set it: photos while "Auto-download
    /// photos" is on (on by default), videos while "Auto-download videos" is (off by default, plan C3
    /// decision 1). Stickers and voice notes always come; documents and audio wait for a click (d8
    /// retest, Ashish: download "if auto download for photos is on in settings").
    /// </summary>
    public static bool DownloadsBySelf(MessageKind kind, Func<string, bool, bool> setting) => kind switch
    {
        MessageKind.Image => setting(AutoPhotosSetting, true),
        MessageKind.Video => setting(AutoVideosSetting, false),
        _ => DownloadsBySelf(kind),
    };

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
    /// One rule for every link, as on Android (D2 test: a portrait reel's card was small): its picture
    /// goes across the top whenever there is one big enough to fill the bubble, a larger preview of any
    /// shape, or a small one at least <see cref="WideCardMinWidth"/> wide, portrait or not; the card's
    /// height is capped (<c>MessageItemViewModel</c>). Only a smaller picture sits at the side
    /// (UX-CHAT-31), where it isn't blown up. No site has a rule of its own.
    /// </summary>
    public const long WideCardMinWidth = 200;

    public static bool IsWideCard(SharpPreviewRow? preview, int thumbnailWidth, int thumbnailHeight) =>
        preview is { State: not MediaState.Expired } || thumbnailWidth >= WideCardMinWidth && thumbnailHeight > 0;

    /// <summary>A site as the card names it, without "www.", as the phone has it; the tooltip keeps the whole host (SEC-FILE-05).</summary>
    public static string Site(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4 ? host[4..] : host;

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
    public static string? FailureText(MessageRow row, EngineError error, Func<string, string> text)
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
        var name = row.IsMine ? null : ChatRowText.PersonName(row.Sender);
        return MediaDownloadStrings.TextKey(FailureOf(error), row.IsMine, !string.IsNullOrWhiteSpace(name)) is { } key
            ? string.Format(culture, text(key), kind, name)
            : null;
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
