using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;
using People.Core.Models;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>
/// One item of an open chat of the new core (plan-09 C2): a date, the unread line, a notice or a
/// bubble. It turns one <see cref="ConversationEntry"/> into words and shapes once, when the entry
/// changes, not on every bind (UX-CHAT-12), and is replaced in place when its row changes. Since C3a
/// it also follows its file: not here, downloading or here (UX-CHAT-40, UX-CHAT-34); plain values
/// only, the view decodes the picture (ARCH-LAYER-02).
/// </summary>
public sealed partial class MessageItemViewModel : ObservableObject
{
    private static readonly Func<string, string> Text = AppStrings.Get;

    /// <summary>A picture's box: its width, and the tallest and widest shapes it takes (UX-CHAT-38).</summary>
    private const double PictureWidth = 260;
    private const double TallestRatio = 4.0 / 3.0;
    private const double WidestRatio = 9.0 / 16.0;
    private const double StickerSize = 160;
    /// <summary>
    /// A bubble with a picture, a card or a link preview is as wide as the picture and its 4 epx inset
    /// (C3a test: their words made them wider than the picture, unlike the phone's); others up to 560.
    /// </summary>
    private const double CardBubbleWidth = PictureWidth + 8;
    private const double BubbleWidth = 560;
    /// <summary>A voice note's row as on the phone: photo 44, play 32, the waveform and its thumb 209, 6 between.</summary>
    private const double VoiceBubbleWidth = 316;
    /// <summary>A link's picture across the top: its shape within these, 136 epx high when unknown (C3a retest).</summary>
    private const double LinkPictureHeightDefault = 136;
    private const double LinkWidestRatio = 1.0 / 2.0;
    /// <summary>A portrait picture's card is at most as tall as a photo's (D2 test).</summary>
    private const double LinkTallestRatio = TallestRatio;
    /// <summary>The viewer decodes at most this many physical pixels on a picture's longer side (plan C3 budget: 3 pictures, about 25 MB).</summary>
    private const long ViewerSide = 1920;

    private readonly IMessageItemHost _host;
    private bool _pictureAsked;
    private bool _shown;
    private bool _autoAsked;
    private bool _touched;
    private bool _downloading;
    /// <summary>The user asked for the running download: by a click, or a click while it ran by itself.</summary>
    private bool _asked;
    private bool _near;
    private bool _previewAsked;
    /// <summary>The larger preview didn't come: the card goes on with the small picture or none.</summary>
    private bool _previewFailed;
    /// <summary>The file this item downloaded, until its row says it is here.</summary>
    private string? _downloadedPath;

    public MessageItemViewModel(ConversationEntry entry, ConversationContext context, IMessageItemHost host)
    {
        _host = host;
        Kind = entry.Kind;
        Key = entry.Key;
        IsMine = entry.Row?.IsMine == true;
        IsNotice = entry.Row is { } row && ConversationLayout.IsNotice(row);
        IsEncryptionNotice = IsNotice && NoticeTypes.IsEncryption(entry.Row!);
        IsTimerNotice = IsNotice && NoticeTypes.IsTimer(entry.Row!);
        Update(entry, context);
    }

    public EntryKind Kind { get; }

    public long Key { get; }

    public MessageRow? Row { get; private set; }

    public bool IsMine { get; }

    public bool IsNotice { get; }

    /// <summary>The notice that the chat is end-to-end encrypted (UX-CHAT-86).</summary>
    public bool IsEncryptionNotice { get; }

    /// <summary>A disappearing-messages timer notice: the timer icon before it, as on the phone (UX-CHAT-108).</summary>
    public bool IsTimerNotice { get; }

    /// <summary>The template: "Date", "Unread", "Encryption", "Timer", "Notice", "Mine" or "Theirs".</summary>
    public string Template => Kind switch
    {
        EntryKind.Date => "Date",
        EntryKind.Unread => "Unread",
        _ when IsEncryptionNotice => "Encryption",
        _ when IsTimerNotice => "Timer",
        _ when IsNotice => "Notice",
        _ => IsMine ? "Mine" : "Theirs",
    };

    /// <summary>A date's or the unread line's words, or a notice's.</summary>
    [ObservableProperty] public partial string Line { get; private set; } = string.Empty;

    [ObservableProperty] public partial string AccessibleName { get; private set; } = string.Empty;

    /// <summary>The gap above: larger where a run starts (UX-CHAT-15).</summary>
    [ObservableProperty] public partial double TopGap { get; private set; }

    /// <summary>The first bubble of a run (UX-CHAT-36).</summary>
    [ObservableProperty] public partial bool StartsRun { get; private set; }

    /// <summary>The last bubble of a run.</summary>
    [ObservableProperty] public partial bool EndsRun { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTail))]
    public partial bool HasTail { get; private set; }


    [ObservableProperty] public partial bool ShowSender { get; private set; }

    [ObservableProperty] public partial string SenderName { get; private set; } = string.Empty;

    /// <summary>The colour seed of the sender's name: their ID, which doesn't change with the name.</summary>
    [ObservableProperty] public partial string SenderSeed { get; private set; } = string.Empty;

    [ObservableProperty] public partial string Forwarded { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasQuote { get; private set; }

    private MessageRow? CopiedRow => Album is { } album
        ? ConversationAlbums.CaptionOf(album.Items.Select(tile => tile.Row).OfType<MessageRow>().ToList())
        : Row;

    /// <summary>
    /// What the menu's Copy copies (UX-CHAT-18, D2 test): the words or caption, mentions as names as the
    /// bubble shows them; null when the message has none. A grid: the album's caption, whichever item has it.
    /// </summary>
    public string? CopyText => !IsNotice && CopiedRow is { Revoked: false } row && (row.Text ?? row.Caption) is { Length: > 0 } words
        ? MessageWords.Named(row, words, Text)
        : null;

    /// <summary>The message this one answers, as the reply bar shows one too (UX-CHAT-98); made only for a reply.</summary>
    [ObservableProperty] public partial QuoteViewModel? Quote { get; private set; }

    [ObservableProperty] public partial bool HasPicture { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotSticker), nameof(ShowStickerPlaceholder), nameof(ShowSmallPicture), nameof(ShowPicturePlaceholder))]
    public partial bool IsSticker { get; private set; }

    /// <summary>
    /// A photo or video with no small picture and no file yet (an old message): a quiet photo or video
    /// glyph above the pill, so the box doesn't read as a hole (C3b retest). Hidden while the ring
    /// shows: it sat over the cancel button (C3b retest 3).
    /// </summary>
    public bool ShowPicturePlaceholder => !IsSticker && Picture is null && SharpPath is null && VideoFramePath is null && !IsDownloading;

    public string PicturePlaceholderGlyph => IsVideo ? "\uE714" : "\uE91B";

    /// <summary>The small picture under the sharp one; a sticker's would show through its clear parts.</summary>
    public bool ShowSmallPicture => !IsSticker || SharpPath is null;

    /// <summary>Photos and videos have a placeholder and a shade; a sticker sits on the chat's background.</summary>
    public bool IsNotSticker => !IsSticker;

    /// <summary>A sticker without its small picture: a quiet glyph (C2 test: they showed as empty boxes).</summary>
    public bool ShowStickerPlaceholder => IsSticker && Picture is null;

    [ObservableProperty] public partial double PictureBoxWidth { get; private set; }

    [ObservableProperty] public partial double PictureBoxHeight { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStickerPlaceholder), nameof(ShowPicturePlaceholder))]
    public partial byte[]? Picture { get; private set; }

    partial void OnPictureChanged(byte[]? value) => PlaceLinkPicture();

    /// <summary>The widest a bubble grows (UX-CHAT-31, UX-CHAT-38).</summary>
    [ObservableProperty] public partial double BubbleMaxWidth { get; private set; } = BubbleWidth;

    /// <summary>A video's glyph and length on the picture (UX-CHAT-35).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoLength))]
    public partial string VideoLength { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasCard { get; private set; }

    [ObservableProperty] public partial string CardGlyph { get; private set; } = string.Empty;

    [ObservableProperty] public partial string CardTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailLine))]
    public partial string CardDetail { get; private set; } = string.Empty;

    /// <summary>A People Icons glyph in place of the Segoe one (<see cref="PeopleIcons"/>), or empty (UX-CHAT-70).</summary>
    [ObservableProperty] public partial string CardIcon { get; private set; } = string.Empty;

    /// <summary>
    /// Which of a card's icons shows (UX-CHAT-70): its Segoe glyph, or a call's People Icons one, plain or,
    /// for a missed call, in the critical colour as the phone's is red (a missed call always has its own icon).
    /// Properties, not an x:Bind function of several values: the XAML compiler wrote code for that which
    /// doesn't build (CS0103).
    /// </summary>
    [ObservableProperty] public partial bool ShowPlainGlyph { get; private set; }

    [ObservableProperty] public partial bool ShowPlainCallIcon { get; private set; }

    [ObservableProperty] public partial bool ShowMissedCallIcon { get; private set; }

    /// <summary>A call: its own card inside the bubble, the icon in a circle (UX-CHAT-70, C5 retest 2).</summary>
    [ObservableProperty] public partial bool IsCallCard { get; private set; }

    /// <summary>A card's glyph and words; a document and a call have cards of their own.</summary>
    [ObservableProperty] public partial bool ShowCardText { get; private set; }


    [ObservableProperty] public partial string Body { get; private set; } = string.Empty;

    /// <summary>Words that say what happened rather than what was written: deleted, waiting, can't show.</summary>
    [ObservableProperty] public partial bool IsBodyNote { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTicks))]
    public partial bool IsRevoked { get; private set; }

    /// <summary>
    /// The ticks by the time: none on "You deleted this message", as on the phone (d9 retest); the chat
    /// list keeps its own (UX-CHAT-16).
    /// </summary>
    public bool ShowsTicks => !IsRevoked;

    [ObservableProperty] public partial double BodySize { get; private set; } = 14;

    [ObservableProperty] public partial string Time { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool IsEdited { get; private set; }

    [ObservableProperty] public partial bool IsStarred { get; private set; }

    /// <summary>Kept in the chat ("Keep in chat"): a disappearing message that stays (UX-CHAT-101).</summary>
    [ObservableProperty] public partial bool IsKept { get; private set; }

    [ObservableProperty] public partial MessageStatus Status { get; private set; }

    [ObservableProperty] public partial string Reactions { get; private set; } = string.Empty;

    public bool HasBody => Body.Length > 0;

    /// <summary>A picture with nothing else to show is its own bubble, without a frame (UX-CHAT-37).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFramed), nameof(ShowTail))]
    public partial bool IsFrameless { get; private set; }

    public bool IsFramed => !IsFrameless;

    public bool ShowTail => HasTail && !IsFrameless;


    /// <summary>The shade along a picture's bottom, for the words on it (UX-CHAT-35, UX-CHAT-39).</summary>
    [ObservableProperty] public partial bool ShowShade { get; private set; }

    [ObservableProperty] public partial bool IsHd { get; private set; }

    private bool ShowsShade() => HasPicture && (IsFrameless || HasVideoLength || ShowsHdBadge);

    public bool HasVideoLength => VideoLength.Length > 0;

    /// <summary>Plain words: a <c>TextBlock</c>, lighter than a <c>RichTextBlock</c> (PERF-LIST-04).</summary>
    public bool ShowPlainBody => HasBody && !IsBodyNote && MessageSpans.IsPlain(BodySpans);

    /// <summary>
    /// Words with WhatsApp's formatting or web links (UX-CHAT-67), which open only through the
    /// allowlist of SEC-FILE-05.
    /// </summary>
    public bool ShowRichBody => HasBody && !IsBodyNote && !MessageSpans.IsPlain(BodySpans);

    /// <summary>The words in pieces, for <see cref="ShowRichBody"/>.</summary>
    public IReadOnlyList<MessageSpan> BodySpans { get; private set; } = Array.Empty<MessageSpan>();

    [ObservableProperty] public partial string EditedLabel { get; private set; } = string.Empty;

    public bool HasForwarded => Forwarded.Length > 0;

    public bool HasReactions => Reactions.Length > 0;

    /// <summary>Where the message's photo, video, sticker or document is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPill), nameof(IsDownloading), nameof(ShowPlay), nameof(IsHere), nameof(ShowPicturePlaceholder),
        nameof(IsUploading), nameof(ShowsRing), nameof(ShowsRetry), nameof(RingCancelName), nameof(DetailLine), nameof(ViewerShowsSmall))]
    public partial FileShow File { get; private set; }

    /// <summary>
    /// The viewer shows the small picture: a video's, under its play button, and a photo's or video's
    /// that isn't here yet, under its download button or ring (an album's fifth and later, d8 retest).
    /// </summary>
    public bool ViewerShowsSmall => IsVideo || !IsHere;

    /// <summary>Not here: the pill with the download glyph and the size (UX-CHAT-40).</summary>
    public bool ShowPill => File == FileShow.Pill;

    public bool IsDownloading => File == FileShow.Downloading;

    /// <summary>The file is in the folder: also the user's own while it uploads, so it opens in the viewer meanwhile (D4b).</summary>
    public bool IsHere => File is FileShow.Here or FileShow.Uploading;

    /// <summary>A video that is here: the play glyph on its picture.</summary>
    public bool ShowPlay => File == FileShow.Here && IsVideo;

    public bool IsVideo { get; private set; }

    /// <summary>The file, when it is here.</summary>
    [ObservableProperty] public partial string? FilePath { get; private set; }

    /// <summary>The sharp picture over the small one: a photo or sticker that is here and may be decoded (SEC-FILE-08).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSmallPicture), nameof(ShowPicturePlaceholder))]
    public partial string? SharpPath { get; private set; }

    /// <summary>
    /// A video that is here: its first frame, kept as a JPEG beside it, replaces the message's small
    /// picture (C3a test; made once since plan-09 performance, see <see cref="ShowFrame"/>).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPicturePlaceholder))]
    public partial string? VideoFramePath { get; private set; }

    /// <summary>A photo that is here but too large to decode in the app: the viewer offers "Save as" (SEC-FILE-08).</summary>
    [ObservableProperty] public partial bool IsTooLarge { get; private set; }

    /// <summary>The bubble decodes its picture at this width, in effective pixels, enough to fill its box (UX-CHAT-25).</summary>
    [ObservableProperty] public partial int SharpDecodeWidth { get; private set; }

    /// <summary>The picture in the viewer, only while it is shown or next to the one shown.</summary>
    [ObservableProperty] public partial string? ViewerPath { get; private set; }

    /// <summary>The viewer's decode width, in physical pixels (negative for <c>EnginePicture</c>).</summary>
    public int ViewerDecodeWidth { get; private set; } = -(int)ViewerSide;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressUnknown))]
    public partial bool IsProgressKnown { get; private set; }

    /// <summary>Before any bytes came, the ring turns without a value (UX-CHAT-34).</summary>
    public bool IsProgressUnknown => !IsProgressKnown;

    [ObservableProperty] public partial double DownloadPercent { get; private set; }

    [ObservableProperty] public partial string FileSize { get; private set; } = string.Empty;

    /// <summary>The picture's button: "Download photo, 116 KB", "Open photo" or "Play video".</summary>
    [ObservableProperty] public partial string PictureAction { get; private set; } = string.Empty;

    /// <summary>
    /// The larger preview, a link's picture or a document's first page, once it is here: it covers the
    /// small one, which shows until then (C3a retest). Fetched when the bubble first shows.
    /// </summary>
    [ObservableProperty] public partial string? PreviewPath { get; private set; }

    /// <summary>The width the larger preview is decoded at: the card's, in effective pixels.</summary>
    public int PreviewDecodeWidth => (int)PictureWidth;

    /// <summary>A document's first page or a place's map: the small picture the sender attached.</summary>
    [ObservableProperty] public partial bool HasCardPicture { get; private set; }

    /// <summary>A place's map, across the top of its bubble.</summary>
    [ObservableProperty] public partial bool HasPlacePicture { get; private set; }

    /// <summary>A document's first page, across the top of its card.</summary>
    [ObservableProperty] public partial bool HasDocumentPicture { get; private set; }

    /// <summary>A document: its card downloads it, then opens it (C3a test: nothing happened).</summary>
    [ObservableProperty] public partial bool IsDocument { get; private set; }

    /// <summary>A place opens on the map chosen in Settings (plan C3 decision 5).</summary>
    [ObservableProperty] public partial bool IsPlace { get; private set; }

    public (double Latitude, double Longitude)? Place { get; private set; }

    [ObservableProperty] public partial string CardAction { get; private set; } = string.Empty;

    /// <summary>A click on the picture: true when it opens in the viewer; otherwise it downloads, if it can.</summary>
    public bool Activate()
    {
        Recheck();
        if (IsHere) return Row is { } row && EngineMedia.OpensInViewer(row.Kind);
        Download();
        return false;
    }

    /// <summary>A document that is here, to open: its path and the name to open it under.</summary>
    public (string Path, string? Name)? DocumentToOpen =>
        IsDocument && IsHere && FilePath is { } path ? (path, Row?.Media?.FileName) : null;

    /// <summary>The document was opened: it counts as shown (plan C3 decision 6).</summary>
    public void Opened() => Touch();

    /// <summary>The user asked for the file: the pill, the document's card, or the viewer showing a photo.</summary>
    public void Download()
    {
        Recheck();
        if (ShowPill) _ = DownloadAsync(asked: true);
        // C3b retest: a click on a photo that was downloading by itself did nothing, and when it then
        // failed nothing said why. The click makes it asked for: a failure shows the error bar.
        else if (IsDownloading) _asked = true;
    }

    /// <summary>
    /// The error bar's "Try again" (UX-CHAT-34): asks the phone once more even for a file it said it
    /// no longer has or whose copy couldn't be opened. The core sends it no sooner than 30 s after the
    /// phone's last answer (C3b retest 3); the ring turns meanwhile and can be cancelled.
    /// </summary>
    public void TryAgain()
    {
        Recheck();
        if (ShowPill) _ = DownloadAsync(asked: true, again: true);
    }

    /// <summary>
    /// A file shown as here that has gone from the folder (Free up space, the folder limit, or
    /// deleted outside the app) shows its pill again before the click is acted on (C3b retest:
    /// a download right after Free up space did nothing until the chat was opened again).
    /// </summary>
    private void Recheck()
    {
        if (IsHere && FilePath is { } path && !System.IO.File.Exists(path) && Row is { } row)
        {
            _downloadedPath = null;
            _touched = false;
            _frameOf = null;
            ShowFile(row);
        }
    }

    /// <summary>
    /// The bubble came to rest in view, or the viewer shows it: photos and stickers download by
    /// themselves (plan C3 decision 1), and a file that is here counts as shown, so the folder
    /// limit drops the files shown longest ago first (plan C3 decision 6).
    /// </summary>
    public void CameIntoView()
    {
        if (Album is { } album)
        {
            // The grid's tiles are in view; those behind "+N" download too, undecoded (ConversationAlbums.SeenTiles).
            var (shown, behind) = ConversationAlbums.SeenTiles(album.Items);
            foreach (var tile in shown) tile.CameIntoView();
            foreach (var tile in behind) tile.AutoDownload();
            return;
        }
        _inView = true;
        ShowPeople();
        if (IsHere)
        {
            Touch();
            ShowFrame();
            return;
        }
        AutoDownload();
    }

    /// <summary>
    /// Downloads it by itself if its kind does, as Settings has it (photos on, videos off by default,
    /// documents of up to 25 MB on; stickers and voice notes always), once. A document is never opened
    /// by it. An album asks it of the items behind its "+N" as the grid comes into view.
    /// </summary>
    public void AutoDownload()
    {
        if (_autoAsked || !ShowPill || Row is not { } row || !_host.DownloadsBySelf(row) || EngineMedia.FailedForGood(row.Media)) return;
        _autoAsked = true;
        _ = DownloadAsync(asked: false);
    }

    /// <summary>Asking for a file that is here only marks it shown; the core writes that at most now and then.</summary>
    private async void Touch()
    {
        if (_touched || Row is not { } row) return;
        _touched = true;
        try
        {
            await _host.Media.DownloadAsync(row.Id);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            // Nothing to show for it: the file stays as it is.
        }
    }

    /// <summary>The ring's cross: it stops the download, or the user's own file's upload (UX-CHAT-32).</summary>
    public void CancelDownload()
    {
        if (IsUploading)
        {
            _host.CancelUpload(this);
            return;
        }
        if (IsDownloading && Row is { } row) _host.Media.Cancel(row.Id);
    }

    /// <summary>
    /// How far its download got; the ring fills once and doesn't start again (UX-CHAT-34). No bytes
    /// yet, or none again while the phone is asked to upload the file again (the core sends 0 then),
    /// turns the ring without a value: C3b retest 3 found it empty and still for 35 s.
    /// </summary>
    public void SetProgress(long written, long total)
    {
        if (!IsDownloading || total <= 0) return;
        if (written <= 0)
        {
            IsProgressKnown = false;
            return;
        }
        DownloadPercent = Math.Max(DownloadPercent, Math.Clamp(100.0 * written / total, 0, 100));
        IsProgressKnown = true;
        SetTransferText(written, total);
    }

    /// <summary>The viewer shows this item or one next to it: only then is its full picture decoded.</summary>
    public void SetNear(bool near)
    {
        _near = near;
        ViewerPath = near ? SharpPath : null;
    }

    private async Task DownloadAsync(bool asked, bool again = false)
    {
        if (_downloading || Row is not { } row) return;
        _downloading = true;
        _asked = asked;
        DownloadPercent = 0;
        IsProgressKnown = false;
        TransferText = string.Empty;
        ShowFile(row);
        _host.DownloadStarted(this, asked);
        try
        {
            _downloadedPath = await _host.Media.DownloadAsync(row.Id, again);
        }
        catch (EngineException ex)
        {
            if (ex.Error != EngineError.Cancelled) _host.DownloadFailed(this, ex.Error, _asked);
        }
        finally
        {
            _downloading = false;
            if (Row is { } now) ShowFile(now);
        }
    }

    private void ShowFile(MessageRow row)
    {
        var media = row.Media;
        if (!(HasPicture || IsDocument || IsVoice) || media is null)
        {
            File = FileShow.None;
            FilePath = SharpPath = ViewerPath = VideoFramePath = null;
            IsTooLarge = false;
            return;
        }
        var path = _host.Media.PathOf(media) ?? (media.State == MediaState.Here ? null : _downloadedPath);
        if (path is not null && !System.IO.File.Exists(path)) path = null;
        // The user's own photo or video while its copy is made (d9 retest): their file shows, with the ring;
        // a video shows the panel's frame of it, never one made beside their file. Cancelled meanwhile it
        // still shows, with "Send again" (d15: the bubble fell to Download, which can't work for a file
        // never on WhatsApp's server).
        (string Path, string? Frame)? preparing = null;
        if (IsMine && path is null && _host.Media.PreparingFile(row.Id) is { } own && System.IO.File.Exists(own.Path))
        {
            path = own.Path;
            preparing = own;
        }
        else if (IsMine && path is not null) _host.Media.Prepared(row.Id);
        FilePath = path;
        File = _downloading ? FileShow.Downloading
            : path is not null && IsMine && media.Uploading ? FileShow.Uploading
            : path is not null ? FileShow.Here
            // The user's own file that never reached WhatsApp's server can't be downloaded (d15): no pill.
            : IsMine && row.Ack == MessageAck.Pending ? FileShow.Missing
            : FileShow.Pill;
        if (File != FileShow.Uploading) _uploadPhase = null;
        SharpPath = path is not null && HasPicture && !IsVideo && EngineMedia.MayDecode(media) ? path : null;
        IsTooLarge = path is not null && HasPicture && !IsVideo && SharpPath is null;
        if (preparing is { } file)
        {
            VideoFramePath = IsVideo && file.Frame is { } frame && System.IO.File.Exists(frame) ? frame : null;
            // Under the ring from the start, until the copy tells how far it is (UX-CHAT-32).
            if (File == FileShow.Uploading && _uploadPhase is null) TransferText = AppStrings.Get("MediaPreparing");
        }
        else
        {
            VideoFramePath = KeptFrame(path);
            if (path is not null && IsVideo && _inView) ShowFrame();
        }
        ViewerPath = _near ? SharpPath : null;
        if (media is { Width: > 0, Height: > 0 })
        {
            // The longer side at most ViewerSide physical pixels.
            var longer = Math.Max(media.Width.Value, media.Height.Value);
            ViewerDecodeWidth = -(int)Math.Max(1, Math.Min(media.Width.Value, media.Width.Value * ViewerSide / longer));
        }

        FileSize = media.Size is > 0 and var size ? MessageText.Size(size) : string.Empty;
        // "Download photo, 116 KB" (UX-CHAT-40): the kind in lower case, as the download strings have it.
        var kind = Text(row.Kind == MessageKind.Sticker ? "EngineKindSticker" : IsVideo ? "MediaKindVideo" : IsVoice ? "MediaKindAudio" : IsDocument ? "MediaKindFile" : "MediaKindPhoto");
        PictureAction = File switch
        {
            FileShow.Here when IsDocument => string.Format(CultureInfo.CurrentCulture, Text("EngineOpenFile"), CardTitle),
            FileShow.Here when IsVideo => Text("EnginePlayVideo"),
            FileShow.Here when row.Kind == MessageKind.Sticker => MessageText.KindWord(row.Kind, Text),
            FileShow.Here => Text("EngineOpenPhoto"),
            FileShow.Downloading => string.Format(CultureInfo.CurrentCulture, Text("EngineDownloading"), kind),
            FileShow.Uploading => string.Format(CultureInfo.CurrentCulture, Text("EngineUploading"), kind),
            FileShow.Missing => MessageText.KindWord(row.Kind, Text),
            _ => FileSize.Length > 0 ? string.Format(CultureInfo.CurrentCulture, Text("EngineDownloadSized"), kind, FileSize) : string.Format(CultureInfo.CurrentCulture, Text("EngineDownload"), kind),
        };
        if (IsVoice)
        {
            ShowVoicePerson(row);
            ShowVoice(_host.Voice);
            PlayIfAsked();
        }
    }

    /// <summary>
    /// The bubble's height waits on its small picture: a link card's picture goes across the top or
    /// beside the words by the picture's own sides (UX-CHAT-31), so it is read before the bubble is made.
    /// </summary>
    public bool LayoutNeedsPicture => HasLinkPicture && Picture is null && Row is { HasThumbnail: true };

    /// <summary>Reads the small picture now, before the bubble is made, when its height waits on it.</summary>
    public async Task PreloadPictureAsync()
    {
        if (_pictureAsked || !LayoutNeedsPicture || Row is not { } row) return;
        _pictureAsked = true;
        try
        {
            Picture = await _host.ReadPictureAsync(row.Id);
        }
        catch (EngineException)
        {
            _pictureAsked = false; // asked again when the bubble shows
        }
    }

    /// <summary>Reads the stored small picture the first time the item shows (plan C2 decision 3).</summary>
    public async void ShowPicture()
    {
        if (Album is { } album)
        {
            foreach (var tile in ConversationAlbums.SeenTiles(album.Items).Shown) tile.ShowPicture();
            return;
        }
        _shown = true;
        ShowPreview();
        if (_pictureAsked || Picture is not null || !(HasPicture || HasCardPicture || HasLinkPicture) || Row is not { HasThumbnail: true } row) return;
        _pictureAsked = true;
        try
        {
            Picture = await _host.ReadPictureAsync(row.Id);
        }
        catch (EngineException)
        {
            _pictureAsked = false; // asked again when it shows again
        }
    }

    /// <summary>The larger preview: from the folder when it is here, else asked for once (C3a retest).</summary>
    private async void ShowPreview()
    {
        if (_previewAsked || PreviewPath is not null || !(HasLinkPicture || HasDocumentPicture)
            || Row is not { Preview: { State: not MediaState.Expired } preview } row) return;
        _previewAsked = true;
        if (_host.Media.PathOf(preview) is { } here && System.IO.File.Exists(here))
        {
            PreviewPath = here;
            return;
        }
        try
        {
            PreviewPath = await _host.Media.PreviewAsync(row.Id);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            // Silent: the small picture stays, and without one the card has words only (UX-CHAT-31).
            _previewFailed = true;
            if (!row.HasThumbnail)
            {
                HasLinkPicture = false;
                HasDocumentPicture = false;
            }
            // C3b retest: a card kept the place across the top meant for the larger preview; the small
            // picture goes beside the words now unless it is wide enough itself.
            PlaceLinkPicture();
        }
    }

    public void Update(ConversationEntry entry, ConversationContext context)
    {
        var row = entry.Row;
        // The file left this PC (Free up space, the folder limit): the path a download gave this item
        // is no longer the file, and a later download is noted as shown again.
        if (Row?.Media is { State: MediaState.Here } && row?.Media is { State: not MediaState.Here })
        {
            _downloadedPath = null;
            _touched = false;
            _frameOf = null;
        }
        Row = row;
        switch (Kind)
        {
            case EntryKind.Date:
                Line = MessageText.Day(entry.Day, context.Today, Text);
                AccessibleName = Line;
                return;
            case EntryKind.Unread:
                Line = MessageText.UnreadLine(entry.Unread, Text);
                AccessibleName = Line;
                return;
        }
        if (row is null) return;

        // Deleted for everyone and WhatsApp hasn't said yes yet: it shows deleted, with "Deleting…" and the clock (D2b).
        var deleting = row.IsDeleting;
        if (deleting) row = row with { Revoked = true, Reactions = [] };
        ShowChanges(row, deleting);
        AccessibleName = deleting
            ? string.Join(", ", Text("EngineDeleting"), MessageText.Time(row.ShownTsMs, context.Zone))
            : MessageText.AccessibleName(row, context.Zone, Text);
        if (IsNotice)
        {
            Line = MessageText.Notice(row, Text);
            TopGap = 8;
            return;
        }

        // UX-CHAT-15, UX-CHAT-36: a run's first bubble has the tail on its sender's top corner;
        // the joined sides are tighter (the shapes are in EngineBubbleShape).
        HasTail = entry.StartsRun;
        StartsRun = entry.StartsRun;
        EndsRun = entry.EndsRun;
        TopGap = entry.StartsRun ? 8 : 2;

        ShowSender = context.IsGroup && !IsMine && entry.StartsRun;
        SenderName = MessageText.SenderName(row.Sender, Text);
        SenderSeed = Seed(row.Sender);
        ShowSenderPerson(row, entry.StartsRun, context.IsGroup);
        Forwarded = MessageText.ForwardedLabel(row, Text);
        OnPropertyChanged(nameof(HasForwarded));

        HasQuote = row.Quote is not null;
        if (row.Quote is { } quote)
        {
            Quote ??= new QuoteViewModel(_host.ReadPictureAsync);
            Quote.Show(Quotes.Of(quote, MessageWords.Names(row, Text), context.IsGroup, IsMine, Text));
        }

        ShowMedia(row);
        ShowFile(row);
        ShowLink(row);
        ShowTemplate(row);
        IsRevoked = row.Revoked;
        IsBodyNote = row.Revoked || row.Kind is MessageKind.Undecryptable or MessageKind.Unsupported or MessageKind.Missing;
        // A card already says a poll's question, an event's name and an invite's words; a caption shows below the rest.
        Body = deleting ? Text("EngineDeleting")
            : HasCard && row.Kind is MessageKind.Poll or MessageKind.Event or MessageKind.GroupInvite || MessageText.IsOnlyLink(row)
            ? string.Empty
            : MessageText.Body(row, Text);
        BodySize = row.Kind == MessageKind.Text && MessageText.EmojiCount(row.Text) > 0 ? 32 : 14;
        BodySpans = IsBodyNote || BodySize > 14 ? (MessageSpan[])[new MessageSpan(Body)] : MessageSpans.Of(Body, MessageWords.Of(row, Text));
        OnPropertyChanged(nameof(BodySpans));
        OnPropertyChanged(nameof(HasBody));
        OnPropertyChanged(nameof(ShowPlainBody));
        OnPropertyChanged(nameof(ShowRichBody));

        // UX-CHAT-37: a picture alone is its own bubble; with words, a name, a quote or "Forwarded" it has a frame.
        IsFrameless = HasPicture && Body.Length == 0 && !HasQuote && !HasForwarded && !ShowSender;
        IsHd = HasPicture && row.Media is { } hdMedia && MediaQuality.ShowsHd(row.Kind, hdMedia.Hd, hdMedia.Width, hdMedia.Height);
        // An HD copy on its way ends as the HD badge; one the app is making shows from the bubble's start (d16).
        if (IsHd) SetHdStep(HdCopyStep.None, 0);
        else if (_hdStep == HdCopyStep.None && IsMine && _host.Media.HdCopyPercent(row.Id) is { } making) SetHdStep(HdCopyStep.Making, making / 2);
        OnPropertyChanged(nameof(ShowsHdBadge));
        ShowShade = ShowsShade();

        Time = MessageText.Time(row.ShownTsMs, context.Zone);
        IsEdited = row.IsEdited && !row.Revoked;
        EditedLabel = IsEdited ? Text(MessageText.Edited) : string.Empty;
        IsStarred = row.Starred;
        IsKept = row.Kept;
        Status = row switch
        {
            { SendError: not null } => MessageStatus.Failed,
            { Ack: MessageAck.Pending } => MessageStatus.Sending,
            { Ack: MessageAck.Server } => MessageStatus.Sent,
            { Ack: MessageAck.Delivered } => MessageStatus.Delivered,
            _ => MessageStatus.Read,
        };
        Reactions = MessageText.ReactionSummary(row.Reactions);
        OnPropertyChanged(nameof(HasReactions));
        ShowAlbum(entry, context);

        // A small picture that came after the bubble showed.
        if (_shown && Picture is null)
        {
            _pictureAsked = false;
            ShowPicture();
        }
    }

    private void ShowMedia(MessageRow row)
    {
        var picture = !row.Revoked && row.Kind is MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.Sticker or MessageKind.VideoNote;
        HasPicture = picture;
        IsSticker = picture && row.Kind == MessageKind.Sticker;
        IsVideo = picture && EngineMedia.IsVideo(row.Kind);
        OnPropertyChanged(nameof(PicturePlaceholderGlyph));
        OnPropertyChanged(nameof(ShowPicturePlaceholder));
        var media = row.Media;
        HasCard = !picture && !row.Revoked && row.Kind is not (MessageKind.Text or MessageKind.Undecryptable or MessageKind.Unsupported or MessageKind.Missing);
        if (picture)
        {
            if (IsSticker)
            {
                PictureBoxWidth = PictureBoxHeight = StickerSize;
            }
            else
            {
                // UX-CHAT-38: the media's shape within limits; square when the message has none.
                var ratio = media is { Width: > 0, Height: > 0 } ? (double)media.Height!.Value / media.Width!.Value : 1;
                PictureBoxWidth = PictureWidth;
                PictureBoxHeight = PictureWidth * Math.Clamp(ratio, WidestRatio, TallestRatio);
            }
            // A tile of an album: the grid's box, whatever the picture's shape (UX-CHAT-44).
            if (_tile is { } tile)
            {
                PictureBoxWidth = tile.Width;
                PictureBoxHeight = tile.Height;
            }
            // Filling the box crops the longer way: a wide picture needs more width than the box's.
            var fill = media is { Width: > 0, Height: > 0 } ? Math.Max(PictureBoxWidth, PictureBoxHeight * media.Width!.Value / media.Height!.Value) : PictureBoxWidth;
            SharpDecodeWidth = (int)Math.Ceiling(media is { Width: > 0 } ? Math.Min(fill, media.Width!.Value) : fill);
            VideoLength = row.Kind is MessageKind.Video or MessageKind.VideoNote ? MessageText.Duration(row.Media?.DurationMs) : string.Empty;
        }
        var card = HasCard ? MessageText.Card(row, Text) : null;
        if (card is not null)
        {
            CardGlyph = card.Glyph;
            CardTitle = card.Title;
            CardDetail = card.Detail;
            CardIcon = card.Icon;
        }
        var missed = card?.Missed == true;
        IsCallCard = card?.Call == true;
        IsDocument = HasCard && row.Kind == MessageKind.Document;
        Place = HasCard ? MessageText.Place(row) : null;
        IsPlace = Place is not null;
        CardAction = IsPlace ? string.Format(CultureInfo.CurrentCulture, Text("EngineOpenPlace"), CardTitle) : string.Empty;
        HasCardPicture = HasCard && row.HasThumbnail && row.Kind is MessageKind.Document or MessageKind.Location or MessageKind.LiveLocation;
        HasPlacePicture = HasCardPicture && IsPlace;
        HasDocumentPicture = HasCard && IsDocument && (row.HasThumbnail || HasUsablePreview(row));
        IsVoice = HasCard && media is not null && EngineMedia.PlaysInBubble(row.Kind);
        if (IsVoice && VoiceBars.Length == 0) VoiceBars = VoiceWave.Heights(row.Kind == MessageKind.Voice ? media!.Waveform : null);
        ShowCardText = HasCard && !IsDocument && !IsVoice && !IsCallCard;
        ShowContactPerson(row);
        var glyph = (ShowCardText && !HasPlacePicture && !IsSingleContact) || IsCallCard;
        var drawn = CardIcon.Length > 0;
        ShowPlainGlyph = glyph && !drawn;
        ShowPlainCallIcon = glyph && drawn && !missed;
        ShowMissedCallIcon = glyph && drawn && missed;
    }

    private bool HasUsablePreview(MessageRow row) => !_previewFailed && row.Preview is { State: not MediaState.Expired };

    private static string Seed(PersonRow person) =>
        person.Jid ?? person.Id.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Where a message's photo, video or sticker is, for the bubble.</summary>
public enum FileShow
{
    /// <summary>The message has none.</summary>
    None,
    /// <summary>Not here: the pill (UX-CHAT-40), also after a failure or a cancel (UX-CHAT-34).</summary>
    Pill,
    Downloading,
    Here,
    /// <summary>The user's own file, here, on its way to WhatsApp's server (D4b): the ring with Cancel (UX-CHAT-32).</summary>
    Uploading,
    /// <summary>
    /// The user's own file that never reached WhatsApp's server and isn't on this PC any more: its small
    /// picture only, never the pill, since there is nothing to download (d15). Delete stays.
    /// </summary>
    Missing,
}

/// <summary>What every item of one open chat needs to know.</summary>
public sealed record ConversationContext(bool IsGroup, TimeZoneInfo Zone, DateOnly Today);
