using System.Collections.ObjectModel;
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
    /// 2.7 MB went): a document's and a sound's own; a video's estimated copy (<see cref="SentBytes"/>),
    /// with <see cref="Hd"/> its HD copy's, nothing until it is read; nothing for a photo, whose copy is
    /// made only when it goes (UX-CHAT-127). "2.4 MB", as a bubble says it (<see cref="MessageText.Size"/>).
    /// </summary>
    public string SizeText => Kind switch
    {
        OutgoingKind.Image => string.Empty,
        OutgoingKind.Video => SentBytes is { } sent ? MessageText.Size(Hd ? sent.Hd : sent.Standard) : string.Empty,
        _ => MessageText.Size(Size),
    };

    /// <summary>A video's message size, standard and HD, estimated by the preparer with its preview (<see cref="VideoPreview"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial (long Standard, long Hd)? SentBytes { get; set; }

    /// <summary>The panel's HD button (<see cref="Attachments.Hd"/>), which the size follows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial bool Hd { get; set; }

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
/// <param name="AsDocuments">Over their kind's limit: added as documents.</param>
/// <param name="OverMost">More than <see cref="Attachments.Most"/> at once: the rest weren't added.</param>
public sealed record AttachResult(IReadOnlyList<string> TooLarge, IReadOnlyList<string> AsDocuments, int OverMost)
{
    public bool LeftSomethingOut => TooLarge.Count > 0 || AsDocuments.Count > 0 || OverMost > 0;

    /// <summary>The files <see cref="AsDocuments"/> names, in the panel: the user's Cancel takes them out (UX-CHAT-33).</summary>
    public IReadOnlyList<AttachedFile> Downgraded { get; init; } = [];

    /// <summary>The document limit the files were checked against, for the dialog's words.</summary>
    public long DocumentLimit { get; init; }

    /// <summary>Whether the one downgraded file, if one, is a video.</summary>
    public bool DowngradedVideo => Downgraded.Count == 1 && Attachments.KindOf(Downgraded[0].Path) == OutgoingKind.Video;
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
    /// HD (UX-CHAT-35): each photo larger than its standard copy goes with an HD copy too, and each video
    /// over 720p as a 720p copy with the file as its HD copy, as WhatsApp's HD button in its preview
    /// does for all of them at once. Off by default, as on the phone.
    /// </summary>
    [ObservableProperty] public partial bool Hd { get; set; }

    partial void OnHdChanged(bool value)
    {
        foreach (var file in Files) file.Hd = value;
    }

    /// <summary>The HD button shows while there is a photo or video.</summary>
    public bool HasVisual => Files.Any(file => file.IsVisual);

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
            if (kind is OutgoingKind.Video or OutgoingKind.Audio && file.Size > limits.For(kind))
            {
                asDocument.Add(file.Name);
                kind = OutgoingKind.Document;
            }
            var attached = new AttachedFile(file, kind) { Hd = Hd };
            Files.Add(attached);
            if (asDocument.Count > downgraded.Count) downgraded.Add(attached);
            first ??= attached;
        }
        if (first is not null) Selected = first;
        IsOpen = Files.Count > 0;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(HasVisual));
        return new AttachResult(tooLarge, asDocument, over) { Downgraded = downgraded, DocumentLimit = limits.Document };
    }

    /// <summary>Takes <paramref name="file"/> out; its neighbour shows. The last one closes the panel.</summary>
    public void Remove(AttachedFile file)
    {
        var index = Files.IndexOf(file);
        if (index < 0) return;
        Files.RemoveAt(index);
        Forget(file);
        if (ReferenceEquals(Selected, file)) Selected = Files.Count == 0 ? null : Files[Math.Min(index, Files.Count - 1)];
        IsOpen = Files.Count > 0;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(HasVisual));
    }

    /// <summary>The files to send, in their order; the panel closes. Their temporary files are the sender's now.</summary>
    public IReadOnlyList<AttachedFile> TakeAll()
    {
        var all = Files.ToList();
        Files.Clear();
        Selected = null;
        IsOpen = false;
        Hd = false;
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(HasVisual));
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
