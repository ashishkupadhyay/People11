using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace People.Core.Engine;

/// <summary>A file the user picked, pasted or dropped (UX-CHAT-21): only its path and size are read here.</summary>
/// <param name="Temporary">A picture the app wrote from the clipboard: deleted once sent or removed.</param>
public sealed record CandidateFile(string Path, string Name, long Size, bool Temporary = false);

/// <summary>One file in the preview (plan-09 D4b choice C): its kind, its own caption (choice F) and its picture.</summary>
public sealed partial class AttachedFile : ObservableObject
{
    public AttachedFile(CandidateFile file, OutgoingKind kind)
    {
        Path = file.Path;
        Name = file.Name;
        Size = file.Size;
        Temporary = file.Temporary;
        Kind = kind;
        PicturePath = kind == OutgoingKind.Image ? file.Path : null;
    }

    public string Path { get; }

    /// <summary>The name the user sees, and a document's name on the phone.</summary>
    public string Name { get; }

    public long Size { get; }

    public bool Temporary { get; }

    public OutgoingKind Kind { get; }

    public bool IsPicture => Kind == OutgoingKind.Image;

    public bool IsVideo => Kind == OutgoingKind.Video;

    /// <summary>A photo or video: two or more go as an album (choice D).</summary>
    public bool IsVisual => IsPicture || IsVideo;

    /// <summary>A document or an audio file: its glyph and name stand for it.</summary>
    public bool IsFile => !IsVisual;

    /// <summary>
    /// What the panel says of the size that goes (d12, 29 Dec retest: a video showed its own 4.6 MB, and
    /// 2.7 MB went): a document's and a sound's own; a video's at the chosen <see cref="Quality"/>
    /// (<see cref="SentBytes"/>), nothing until it is read; a photo's own with Original, which sends it as it
    /// is (d17 test: the line had no size), else nothing, as its copy is made only when it goes (UX-CHAT-127).
    /// "2.4 MB", as a bubble says it (<see cref="MessageText.Size"/>).
    /// </summary>
    public string SizeText => Kind switch
    {
        OutgoingKind.Image => Quality == SendQuality.Original ? MessageText.Size(Size) : string.Empty,
        OutgoingKind.Video => SentBytes is { } sent ? MessageText.Size(BytesAt(sent)) : string.Empty,
        _ => MessageText.Size(Size),
    };

    /// <summary>
    /// A video's message size at each quality, estimated by the preparer with its preview (<see cref="VideoPreview"/>):
    /// Original's is the file's own when it goes as it is.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    [NotifyPropertyChangedFor(nameof(GoesAsDocument))]
    public partial (long Standard, long Hd, long Original)? SentBytes { get; set; }

    private long BytesAt((long Standard, long Hd, long Original) sent) => Quality switch
    {
        SendQuality.Hd => sent.Hd,
        SendQuality.Original => sent.Original,
        _ => sent.Standard,
    };

    /// <summary>
    /// Whether HD makes a difference for it: true or false once it was read (<see cref="Attachments.Read"/>),
    /// null before. Sending follows the same rule.
    /// </summary>
    public bool? HdMatters { get; internal set; }

    /// <summary>
    /// Whether Original makes a difference for it (UX-CHAT-131): a photo's always does, as its standard copy is
    /// smaller; a video's doesn't when its standard copy is the file itself. Null until read.
    /// </summary>
    public bool? OriginalMatters { get; internal set; }

    /// <summary>
    /// Whether Original sends it as a photo or video, as it is (UX-CHAT-131): a JPEG or PNG photo, an H.264 or
    /// HEVC video in MP4 or QuickTime. Original never converts, so another one goes as a document, as it is.
    /// Null until read; sending checks again.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoesAsDocument))]
    public partial bool? AsItIs { get; internal set; }

    /// <summary>The panel's choice (<see cref="Attachments.Quality"/>), which the size follows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    [NotifyPropertyChangedFor(nameof(GoesAsDocument))]
    public partial SendQuality Quality { get; set; }

    /// <summary>WhatsApp's limit for a photo or video, as it was when the file was added (UX-CHAT-33); 0 for other kinds.</summary>
    public long Limit { get; internal set; }

    /// <summary>
    /// A photo or video that goes as a document (UX-CHAT-33, UX-CHAT-131): what goes at the chosen quality is
    /// over its limit, or Original can't send it as it is (<see cref="AsItIs"/>). A video's copy's estimated
    /// size for Standard and HD (31 Dec: the limit is the copy's, not the camera file's), the file's own before
    /// it is read; a photo's only with Original, as its copies are small. The panel says so before Send; the
    /// core takes its place out where it can.
    /// </summary>
    public bool GoesAsDocument => Limit > 0 && (Quality == SendQuality.Original && AsItIs == false || Kind switch
    {
        OutgoingKind.Video => (SentBytes is { } sent ? BytesAt(sent) : Size) > Limit,
        OutgoingKind.Image => Quality == SendQuality.Original && Size > Limit,
        _ => false,
    });

    /// <summary>
    /// Where a photo or video was taken, for the panel's line: one the user sends as a document, or one that may
    /// go as a document (Original); null until read, or for other files.
    /// </summary>
    public WhereTaken? Where { get; internal set; }

    /// <summary>
    /// The panel's line counts it as one that keeps its place (UX-CHAT-131): a document the user chose that says
    /// where it was taken, until Remove; a photo or video People sends as a document only when the core can't
    /// take its place out and Windows says it has one (a HEIC photo). The core takes out the rest's.
    /// </summary>
    internal bool Locates => Kind == OutgoingKind.Document
        ? Where is WhereTaken.Removable or WhereTaken.Kept && !Clean
        : GoesAsDocument && Where == WhereTaken.Kept;

    /// <summary>Its place comes out as it goes as a document: the user chose Remove (UX-CHAT-131).</summary>
    public bool Clean { get; internal set; }

    [ObservableProperty] public partial string Caption { get; set; } = string.Empty;

    /// <summary>What the preview shows: a photo itself, a video's first frame or a document's first page once made; none for a sound.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicture))]
    public partial string? PicturePath { get; set; }

    public bool HasPicture => PicturePath is not null;

    /// <summary>A video's length, once read: "0:42".</summary>
    [ObservableProperty] public partial string Length { get; set; } = string.Empty;

    /// <summary>A video's length in milliseconds, once read; its bubble shows it while its copies are made (d15).</summary>
    public long DurationMs { get; set; }
}

/// <summary>What adding files left out (UX-CHAT-33): one dialog names them all, never one per file.</summary>
/// <param name="TooLarge">Over WhatsApp's limit for documents too: not added.</param>
/// <param name="AsDocuments">Audio files over their limit: added as documents. A video's limit is its copy's (<see cref="AttachedFile.GoesAsDocument"/>).</param>
/// <param name="OverMost">More than <see cref="Attachments.Most"/> at once: the rest weren't added.</param>
public sealed record AttachResult(IReadOnlyList<string> TooLarge, IReadOnlyList<string> AsDocuments, int OverMost)
{
    public bool LeftSomethingOut => TooLarge.Count > 0 || AsDocuments.Count > 0 || OverMost > 0;

    /// <summary>The files <see cref="AsDocuments"/> names, in the panel: the user's Cancel takes them out (UX-CHAT-33).</summary>
    public IReadOnlyList<AttachedFile> Downgraded { get; init; } = [];

    /// <summary>The document limit the files were checked against, for the dialog's words.</summary>
    public long DocumentLimit { get; init; }
}

/// <summary>The quality photos and videos go at (UX-CHAT-35, UX-CHAT-131): the panel's menu.</summary>
public enum SendQuality
{
    /// <summary>The phone's standard copies: a photo of about 1600 pixels, an 850-pixel video, or the video itself when it fits.</summary>
    Standard,
    /// <summary>Standard copies, each followed by its HD copy where that makes a difference.</summary>
    Hd,
    /// <summary>Each as it is where phones show it so, else at its full size; without where it was taken.</summary>
    Original,
}

/// <summary>
/// The files in the preview panel (plan-09 D4b, UX-CHAT-21): one list for the attach button, paste and
/// drop, each file checked against WhatsApp's limits as it comes (UX-CHAT-33), with the one shown
/// large. UI thread. Nothing of the files' names is logged (SEC-LOG-01).
/// </summary>
public sealed partial class Attachments : ObservableObject
{
    /// <summary>At most this many at once, as an album holds (the core's <c>MOST_IN_ALBUM</c>).</summary>
    public const int Most = 30;

    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".bmp", ".heic", ".heif", ".tif", ".tiff",
    };

    /// <summary>Videos phones play; others (.mkv, .avi, .webm) go as documents, as the phone sends them.</summary>
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".3gp" };

    private static readonly HashSet<string> Sounds = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".amr" };

    /// <summary>What the "Photos and videos" picker offers: the same extensions <see cref="KindOf"/> knows.</summary>
    public static IEnumerable<string> MediaExtensions => Pictures.Concat(Videos);

    public ObservableCollection<AttachedFile> Files { get; } = [];

    [ObservableProperty] public partial AttachedFile? Selected { get; set; }

    /// <summary>
    /// The quality its photos and videos go at, for all of them at once, as WhatsApp's preview has it
    /// (UX-CHAT-131): Standard, as the phone's; HD (UX-CHAT-35), each photo larger than its standard copy
    /// with an HD copy too, and each video HD makes a difference for with a 720p copy after its standard
    /// copy (UX-CHAT-130); Original, each as it is where phones show it so, else at its full size. Standard
    /// for every new set of files; nothing is remembered.
    /// </summary>
    [ObservableProperty] public partial SendQuality Quality { get; set; }

    partial void OnQualityChanged(SendQuality value)
    {
        foreach (var file in Files) file.Quality = value;
        // Original can make a photo or video a document, whose place the line counts.
        OnPropertyChanged(nameof(Located));
        OnPropertyChanged(nameof(LocationRemoved));
    }

    /// <summary>The quality menu shows while there is a photo or video.</summary>
    public bool HasVisual => Files.Any(file => file.IsVisual);

    /// <summary>
    /// The photos and videos here that go as documents (<see cref="AttachedFile.GoesAsDocument"/>): the panel's
    /// InfoBar says so above the caption (d17 test: the line alone was missed).
    /// </summary>
    public int AsDocuments => Files.Count(file => file.IsVisual && file.GoesAsDocument);

    private void FileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AttachedFile.GoesAsDocument)) OnPropertyChanged(nameof(AsDocuments));
    }

    /// <summary>
    /// HD can be chosen (31 Dec: the panel says when HD makes no difference): HD makes one for a photo
    /// or video here, or one isn't read yet.
    /// </summary>
    public bool CanHd => Files.Any(file => file.IsVisual && file.HdMatters != false);

    /// <summary>Original can be chosen (UX-CHAT-131): it makes a difference for a photo or video here, or one isn't read yet.</summary>
    public bool CanOriginal => Files.Any(file => file.IsVisual && file.OriginalMatters != false);

    /// <summary>What the photos and videos weigh as they are, for the menu's "Original (53 MB)": a video's estimate once read.</summary>
    public long OriginalBytes => Files.Where(file => file.IsVisual).Sum(file => file.SentBytes?.Original ?? file.Size);

    /// <summary>
    /// Why HD can't be chosen, as the key of its words: for one photo, one video, photos, videos or both;
    /// null while it can, or without photos and videos.
    /// </summary>
    public string? NoHdKey
    {
        get
        {
            if (CanHd) return null;
            var (photos, videos) = (Files.Count(file => file.IsPicture), Files.Count(file => file.IsVideo));
            return (photos, videos) switch
            {
                (0, 0) => null,
                (1, 0) => "EngineSendHdNoDifferencePhoto",
                (0, 1) => "EngineSendHdNoDifferenceVideo",
                (_, 0) => "EngineSendHdNoDifferencePhotos",
                (0, _) => "EngineSendHdNoDifferenceVideos",
                _ => "EngineSendHdNoDifferenceBoth",
            };
        }
    }

    /// <summary>What was read of <paramref name="file"/>: whether HD and Original make a difference for it, and whether Original sends it as it is.</summary>
    public void Read(AttachedFile file, bool hdMatters, bool? originalMatters = null, bool? asItIs = null)
    {
        if (!Files.Contains(file)) return;
        file.HdMatters = hdMatters;
        if (originalMatters is { } original) file.OriginalMatters = original;
        if (asItIs is { } same) file.AsItIs = same;
        QualityCanChange();
    }

    /// <summary>
    /// The menu follows the files: a choice that makes no difference any more falls back to Standard
    /// (UX-CHAT-131), and Original's size is counted again.
    /// </summary>
    private void QualityCanChange()
    {
        if ((Quality == SendQuality.Hd && !CanHd) || (Quality == SendQuality.Original && !CanOriginal)) Quality = SendQuality.Standard;
        OnPropertyChanged(nameof(CanHd));
        OnPropertyChanged(nameof(NoHdKey));
        OnPropertyChanged(nameof(CanOriginal));
        OnPropertyChanged(nameof(OriginalBytes));
        OnPropertyChanged(nameof(Located));
        OnPropertyChanged(nameof(CanRemoveLocation));
        OnPropertyChanged(nameof(LocationRemoved));
        OnPropertyChanged(nameof(AsDocuments));
    }

    /// <summary>
    /// The files that go saying where they were taken (UX-CHAT-131, <see cref="AttachedFile.Locates"/>): the
    /// panel's line says so. Ones People itself sends as documents lose it where the core can take it out.
    /// </summary>
    public int Located => Files.Count(file => file.Locates);

    /// <summary>A document the user chose can have its place taken out: the line's Remove.</summary>
    public bool CanRemoveLocation => Files.Any(file => file.Kind == OutgoingKind.Document && file.Where == WhereTaken.Removable && !file.Clean);

    /// <summary>The user chose Remove, and none keeps its place: the line says "Location removed".</summary>
    public bool LocationRemoved => Located == 0 && Files.Any(file => file.Clean);

    /// <summary>
    /// The key of the line's words about places (UX-CHAT-131), with <paramref name="selected"/> the file the
    /// panel shows: "Includes location" for it, "1 file includes location" for another one, "{0} files
    /// include location" for several (<see cref="Located"/>), "Location removed" after Remove; none else.
    /// </summary>
    public string? LocationKey(AttachedFile? selected) => Located switch
    {
        0 => LocationRemoved ? "EngineSendLocationRemoved" : null,
        1 => selected is { Locates: true } ? "EngineSendIncludesLocation" : "EngineSendFileIncludesLocation",
        _ => "EngineSendFilesIncludeLocation",
    };

    /// <summary>What was read of a file's place (<see cref="IEngineClient.WhereTakenAsync"/>): a document's, or a photo's or video's that Original may send as one.</summary>
    public void Read(AttachedFile file, WhereTaken where)
    {
        if (!Files.Contains(file)) return;
        file.Where = where;
        QualityCanChange();
    }

    /// <summary>The line's Remove: every document here whose place People can take out loses it as it goes.</summary>
    public void RemoveLocation()
    {
        foreach (var file in Files.Where(file => file.Kind == OutgoingKind.Document && file.Where == WhereTaken.Removable)) file.Clean = true;
        QualityCanChange();
    }

    /// <summary>The panel shows while it has files.</summary>
    [ObservableProperty] public partial bool IsOpen { get; private set; }

    /// <summary>Whether there is room for more.</summary>
    public bool CanAdd => Files.Count < Most;

    /// <summary>
    /// What <paramref name="path"/> goes as: a photo, a video, audio, else a document. <paramref name="asDocument"/>:
    /// the "Document" picker, which sends a photo as it is (UX-CHAT-30).
    /// </summary>
    public static OutgoingKind KindOf(string path, bool asDocument = false)
    {
        if (asDocument) return OutgoingKind.Document;
        var extension = System.IO.Path.GetExtension(path);
        return Pictures.Contains(extension) ? OutgoingKind.Image
            : Videos.Contains(extension) ? OutgoingKind.Video
            : Sounds.Contains(extension) ? OutgoingKind.Audio
            : OutgoingKind.Document;
    }

    /// <summary>
    /// Adds <paramref name="files"/>, checked against <paramref name="limits"/> before anything is read
    /// (UX-CHAT-33). A photo goes as a standard copy of about 1600 pixels (choice A), so only one over
    /// the document limit is left out. The first one added shows large.
    /// </summary>
    public AttachResult Add(IEnumerable<CandidateFile> files, MediaLimits limits, bool asDocuments = false)
    {
        var (tooLarge, asDocument, over) = (new List<string>(), new List<string>(), 0);
        var downgraded = new List<AttachedFile>();
        AttachedFile? first = null;
        foreach (var file in files)
        {
            if (file.Size <= 0 || string.IsNullOrEmpty(file.Path)) continue;
            if (!CanAdd)
            {
                over++;
                Drop(file);
                continue;
            }
            var kind = KindOf(file.Path, asDocuments);
            if (file.Size > limits.Document)
            {
                tooLarge.Add(file.Name);
                Drop(file);
                continue;
            }
            // A video's limit is its copy's, known only once it is read: it stays a video, and the panel says
            // when it goes as a document (GoesAsDocument; 31 Dec, a camera clip's copy is small).
            if (kind is OutgoingKind.Audio && file.Size > limits.For(kind))
            {
                asDocument.Add(file.Name);
                kind = OutgoingKind.Document;
            }
            var attached = new AttachedFile(file, kind)
            {
                Quality = Quality,
                Limit = kind is OutgoingKind.Video or OutgoingKind.Image ? limits.For(kind) : 0,
            };
            Files.Add(attached);
            attached.PropertyChanged += FileChanged;
            if (asDocument.Count > downgraded.Count) downgraded.Add(attached);
            first ??= attached;
        }
        if (first is not null) Selected = first;
        IsOpen = Files.Count > 0;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(HasVisual));
        QualityCanChange();
        return new AttachResult(tooLarge, asDocument, over) { Downgraded = downgraded, DocumentLimit = limits.Document };
    }

    /// <summary>Takes <paramref name="file"/> out; its neighbour shows. The last one closes the panel.</summary>
    public void Remove(AttachedFile file)
    {
        var index = Files.IndexOf(file);
        if (index < 0) return;
        Files.RemoveAt(index);
        file.PropertyChanged -= FileChanged;
        Forget(file);
        if (ReferenceEquals(Selected, file)) Selected = Files.Count == 0 ? null : Files[Math.Min(index, Files.Count - 1)];
        IsOpen = Files.Count > 0;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(HasVisual));
        QualityCanChange();
    }

    /// <summary>The files to send, in their order; the panel closes. Their temporary files are the sender's now.</summary>
    public IReadOnlyList<AttachedFile> TakeAll()
    {
        var all = Files.ToList();
        foreach (var file in all) file.PropertyChanged -= FileChanged;
        Files.Clear();
        Selected = null;
        IsOpen = false;
        Quality = SendQuality.Standard;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(HasVisual));
        QualityCanChange();
        return all;
    }

    /// <summary>Closes the panel without sending; pasted pictures are deleted.</summary>
    public void Clear()
    {
        foreach (var file in TakeAll()) Forget(file);
    }

    private static void Drop(CandidateFile file) => Drop(file.Path, file.Temporary);

    /// <summary>A file done with: a pasted picture, and a video's frame or a document's page, which the app made, are deleted.</summary>
    public static void Forget(AttachedFile file)
    {
        Drop(file.Path, file.Temporary);
        if (!file.IsPicture && file.PicturePath is { } frame && frame != file.Path) Drop(frame, temporary: true);
    }

    /// <summary>Only a file the app wrote is deleted; the user's own are never touched (SEC-IPC-08).</summary>
    public static void Drop(string path, bool temporary)
    {
        if (!temporary) return;
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The temporary folder is Windows' to clean.
        }
    }
}
