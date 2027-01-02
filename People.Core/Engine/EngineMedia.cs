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

    /// <summary>Settings' "Auto-download media" switches (the keys the Settings page writes).</summary>
    public const string AutoPhotosSetting = "WhatsAppAutoDownloadPhotos";
    public const string AutoVideosSetting = "WhatsAppAutoDownloadVideos";
    public const string AutoDocumentsSetting = "WhatsAppAutoDownloadDocuments";

    /// <summary>
    /// A document larger than this waits for a click even with Documents ticked: 25 MB, our number
    /// (the phone publishes none). It holds most PDFs and Office files, and twenty of them are a
    /// hundredth of the 5 GB folder. A document whose size the message doesn't give waits too.
    /// </summary>
    public const long MaxAutoDocumentBytes = 25L * 1024 * 1024;

    /// <summary>
    /// <see cref="DownloadsBySelf(MessageKind)"/> as the user set it: photos while "Auto-download
    /// photos" is on (on by default), videos while "Auto-download videos" is (off by default, plan C3
    /// decision 1). Stickers and voice notes always come; by kind alone, documents and audio wait for a click (d8
    /// retest, Ashish: download "if auto download for photos is on in settings").
    /// </summary>
    public static bool DownloadsBySelf(MessageKind kind, Func<string, bool, bool> setting) => kind switch
    {
        MessageKind.Image => setting(AutoPhotosSetting, true),
        MessageKind.Video => setting(AutoVideosSetting, false),
        _ => DownloadsBySelf(kind),
    };

    /// <summary>
    /// <see cref="DownloadsBySelf(MessageKind, Func{string, bool, bool})"/> for one message: a document
    /// also comes by itself while Documents is ticked (on by default), when its size is known and at most
    /// <see cref="MaxAutoDocumentBytes"/> and it isn't a type People never opens (SEC-FILE-03). It is only
    /// downloaded: a document opens on the user's click alone. Audio files still wait (Settings has no
    /// switch for them).
    /// </summary>
    public static bool DownloadsBySelf(MessageRow row, Func<string, bool, bool> setting) => row.Kind == MessageKind.Document
        ? setting(AutoDocumentsSetting, true) && MayAutoDownloadDocument(row.Media)
        : DownloadsBySelf(row.Kind, setting);

    /// <summary>A document's size and type let it come by itself (see <see cref="DownloadsBySelf(MessageRow, Func{string, bool, bool})"/>).</summary>
    public static bool MayAutoDownloadDocument(MediaRow? media) =>
        media is { Size: > 0 and <= MaxAutoDocumentBytes } && !ReceivedFilePolicy.IsDangerous(media.FileName);

    /// <summary>Voice notes and audio files play in the bubble (C3b, F-MED-03); voice notes have a waveform.</summary>
    public static bool PlaysInBubble(MessageKind kind) => kind is MessageKind.Voice or MessageKind.Audio;

    /// <summary>Photos and videos open in the viewer (UX-CHAT-26).</summary>
    public static bool OpensInViewer(MessageKind kind) => kind is MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.VideoNote;

    public static bool IsVideo(MessageKind kind) => kind is MessageKind.Video or MessageKind.Gif or MessageKind.VideoNote;

    /// <summary>
    /// The user's own files of photos and videos whose copies are being made (d9 retest: the bubble took
    /// about 3 s): the bubble shows them meanwhile, in their place with the ring, as the send panel did.
    /// The bubble drops one once the core has its copy. Only paths the user picked, pasted or dropped. A
    /// video shows the first frame the send panel made, in the app's own temporary folder: no frame is
    /// ever written beside the user's file (d10 send test: one was, as "&lt;video&gt;.frame.jpg").
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, (string Path, string? Frame)> _preparing = new();

    /// <summary>
    /// Message <paramref name="message"/> shows <paramref name="path"/> until its copy is here; a video
    /// shows <paramref name="frame"/>, the panel's frame of it, when there is one.
    /// </summary>
    public void Preparing(long message, string path, string? frame = null) => _preparing[message] = (path, frame);

    /// <summary>The file the bubble shows while message <paramref name="message"/>'s copy is made, and a video's frame of it; null when none.</summary>
    public (string Path, string? Frame)? PreparingFile(long message) => _preparing.TryGetValue(message, out var file) ? file : null;

    /// <summary>The copy of message <paramref name="message"/> is here, or it went: its own file shows.</summary>
    public void Prepared(long message) => _preparing.TryRemove(message, out _);

    /// <summary>How far the app's copies of a video are (d15): <see cref="UploadPhase.Copying"/>, 0 to 100.</summary>
    public event EventHandler<UploadProgress>? Copied;

    /// <summary>Message <paramref name="message"/>'s video copies are <paramref name="percent"/> % made.</summary>
    public void Copying(long message, int percent) => Copied?.Invoke(this, new UploadProgress(message, UploadPhase.Copying, Math.Clamp(percent, 0, 100), 100));

    /// <summary>
    /// The HD copies of videos the app is making after their standard copy went (d16: nothing said one
    /// was coming, and a quit lost it unsaid): message, percent. Only in memory; the quit question counts them.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> _hdMaking = new();

    /// <summary>
    /// An HD copy being made changed: its percent, or null when it ended, with <c>Stored</c> when the core
    /// has it to upload (its badge then waits for the upload) and not when none goes (no badge).
    /// </summary>
    public event EventHandler<(long Message, int? Percent, bool Stored)>? HdCopyChanged;

    /// <summary>What stops each HD copy being made: its ring's cancel (e4), which stops only the HD version.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, CancellationTokenSource> _hdStops = new();

    /// <summary>Message <paramref name="message"/>'s HD copy is being made, from 0 %: what stops it.</summary>
    public CancellationToken HdCopyStarted(long message)
    {
        var stop = new CancellationTokenSource();
        if (_hdStops.TryRemove(message, out var old)) old.Dispose();
        _hdStops[message] = stop;
        _hdMaking[message] = 0;
        HdCopyChanged?.Invoke(this, (message, 0, false));
        return stop.Token;
    }

    /// <summary>The ring's cancel while message <paramref name="message"/>'s HD copy is made: false when none is.</summary>
    public bool StopHdCopy(long message)
    {
        if (!_hdStops.TryGetValue(message, out var stop)) return false;
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended meanwhile.
        }
        return true;
    }

    /// <summary>
    /// Message <paramref name="message"/>'s HD copy is <paramref name="percent"/> % made. Only while it is
    /// being made: a report posted before it ended, and run after, changes nothing.
    /// </summary>
    public void HdCopying(long message, int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        if (!_hdMaking.TryGetValue(message, out var was) || was == clamped || !_hdMaking.TryUpdate(message, clamped, was)) return;
        HdCopyChanged?.Invoke(this, (message, clamped, false));
    }

    /// <summary>Message <paramref name="message"/>'s HD copy is made and <paramref name="stored"/>, or none goes.</summary>
    public void HdCopyEnded(long message, bool stored)
    {
        if (_hdStops.TryRemove(message, out var stop)) stop.Dispose();
        if (_hdMaking.TryRemove(message, out _)) HdCopyChanged?.Invoke(this, (message, null, stored));
    }

    /// <summary>How far message <paramref name="message"/>'s HD copy is made; null when none is being made.</summary>
    public int? HdCopyPercent(long message) => _hdMaking.TryGetValue(message, out var percent) ? percent : null;

    /// <summary>The HD copies being made, which a quit loses.</summary>
    public int HdCopiesMaking => _hdMaking.Count;

    /// <summary>Whether <paramref name="path"/> is in the media folder: only files there get a kept frame beside them.</summary>
    public bool Holds(string path)
    {
        try
        {
            var folder = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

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
