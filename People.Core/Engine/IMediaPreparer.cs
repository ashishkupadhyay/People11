namespace People.Core.Engine;

/// <summary>
/// What the app read of a file to send, with Windows' decoders (plan-09 D4b): the copy that goes, its
/// sides and length, and the small picture in the message. The core never decodes (SEC-FILE-08).
/// </summary>
/// <param name="Path">The file that goes: a photo's standard copy, or the user's file itself.</param>
/// <param name="Temporary">The app made <paramref name="Path"/>: deleted once the core copied it.</param>
public sealed record PreparedMedia(string Path, int Width, int Height, long DurationMs, byte[]? Thumbnail, bool Temporary)
{
    /// <summary>The HD copy that goes after it (UX-CHAT-35); none without HD.</summary>
    public HdCopy? Hd { get; init; }

    /// <summary>
    /// A video sent in HD whose HD copy is made after its message goes (<see cref="IMediaPreparer.HdOfVideoAsync"/>;
    /// 31 Dec: the message waited for both copies, minutes for a long video).
    /// </summary>
    public bool HdFollows { get; init; }
}

/// <summary>
/// A photo's or video's HD copy, with its sides as it shows: a photo's is a JPEG the app wrote of up to
/// <c>HdSide</c> pixels, without the file's EXIF (<paramref name="Temporary"/>: deleted once the core
/// encrypted it); a video's is its 720p copy, or the user's file itself when that fits 720p.
/// </summary>
public sealed record HdCopy(string Path, int Width, int Height, bool Temporary);

/// <summary>
/// A video's panel preview: its first frame (a JPEG beside the app's temporary files), its length, and
/// the size its message will have, standard and HD (d12): estimated from its length and the bits its
/// copy is made with, never more than the file, the file's own when it goes as it is. Nothing is encoded
/// for it.
/// </summary>
public sealed record VideoPreview(string Frame, long DurationMs, long StandardBytes, long HdBytes)
{
    /// <summary>Whether HD makes a difference for it, by the rule sending follows (the panel's menu, 31 Dec).</summary>
    public bool HdMatters { get; init; } = true;

    /// <summary>Its size with Original (UX-CHAT-131): the file's own, as Original never converts.</summary>
    public long OriginalBytes { get; init; }

    /// <summary>Whether Original sends it as a video, as it is (UX-CHAT-131); else it goes as a document, as it is.</summary>
    public bool AsItIs { get; init; } = true;

    /// <summary>Whether Original makes a difference for it: false when its standard copy is the file itself.</summary>
    public bool OriginalMatters { get; init; } = true;
}

/// <summary>Makes what <see cref="PreparedMedia"/> holds. The app's is Windows'; the tests have their own.</summary>
public interface IMediaPreparer
{
    /// <summary>
    /// Reads <paramref name="file"/> off the UI thread: a photo becomes a JPEG of at most
    /// <c>StandardSide</c> pixels on its longer side (choice A), a video its standard copy, audio keeps its
    /// file. Null when Windows can't read it: a photo then goes as a document, as it is. A video phones play
    /// as it is, within the standard copy's bits and 720p, goes as it is. <paramref name="quality"/> HD: a
    /// photo larger than its standard copy has an HD copy too; a video gets <see cref="PreparedMedia.HdFollows"/>,
    /// as its HD copy is made after its message goes. Original (UX-CHAT-131) never converts: a JPEG or PNG
    /// photo, or an H.264 or HEVC video in MP4 or QuickTime, goes as it is; for another one it gives null, and
    /// the file goes as a document, as it is. <paramref name="copied"/> hears how far a video's copy is, 0 to
    /// 100 (d15: the 50-minute video took 5 minutes).
    /// </summary>
    Task<PreparedMedia?> PrepareAsync(AttachedFile file, SendQuality quality = SendQuality.Standard, CancellationToken ct = default, IProgress<int>? copied = null);

    /// <summary>
    /// A copy Windows makes of a video at Standard or HD, never the file itself: for one that went as it is
    /// and whose structure the core couldn't read, so its place couldn't come out (<see cref="EngineError.Unclean"/>).
    /// Null when Windows can't make one: it then goes as a document. Original never asks: it goes as a document.
    /// </summary>
    Task<PreparedMedia?> CopyAsync(AttachedFile file, SendQuality quality, CancellationToken ct = default, IProgress<int>? copied = null) =>
        Task.FromResult<PreparedMedia?>(null);

    /// <summary>
    /// Whether Windows reads where a HEIC or TIFF photo was taken (its System.GPS properties), for one the
    /// core can't read (<see cref="WhereTaken.Unknown"/>), such as a HEIC or WebP photo: it then keeps it
    /// (<see cref="WhereTaken.Kept"/>). Null when Windows can't tell. Off the UI thread.
    /// </summary>
    Task<bool?> SaysWhereAsync(AttachedFile file, CancellationToken ct = default) => Task.FromResult<bool?>(null);

    /// <summary>
    /// A video's HD copy, made after its message went on its way: its 720p copy, or the video itself when it
    /// fits 720p and phones play it; null when there is none to send. Off the UI thread. How far the copy
    /// is goes to <paramref name="made"/>, 0 to 100, for its bubble (d16).
    /// </summary>
    Task<HdCopy?> HdOfVideoAsync(AttachedFile video, CancellationToken ct = default, IProgress<int>? made = null) => Task.FromResult<HdCopy?>(null);

    /// <summary>
    /// Whether HD makes a difference for a photo (31 Dec: the panel says when it doesn't): larger
    /// than its standard copy, by the rule sending follows; and whether Original sends it as a photo, as it
    /// is (a JPEG or PNG), else as a document (UX-CHAT-131). From its header only, in a few milliseconds,
    /// off the UI thread; null when the app doesn't read it.
    /// </summary>
    Task<(bool HdMatters, bool AsItIs)?> PhotoHdMattersAsync(AttachedFile photo, CancellationToken ct = default) => Task.FromResult<(bool, bool)?>(null);

    /// <summary>A video's <see cref="VideoPreview"/>; null when Windows can't read it. Off the UI thread.</summary>
    Task<VideoPreview?> PreviewAsync(AttachedFile video, CancellationToken ct = default);

    /// <summary>
    /// The sides a photo's or video's bubble takes before its copies are made (d9 retest): a photo's
    /// standard copy's, read from the file's header only, a video's as it shows. Null when Windows can't
    /// tell; the bubble then takes its sides with the copy. Off the UI thread, in a few milliseconds.
    /// </summary>
    Task<(int Width, int Height)?> SidesAsync(AttachedFile file, CancellationToken ct = default) => Task.FromResult<(int, int)?>(null);

    /// <summary>
    /// A document's picture for the panel (d9 retest): a PDF's first page, else the picture Windows'
    /// shell has for the file (Word, PowerPoint and so on), as an image beside the app's temporary
    /// files; null when there is none but the file type's icon. Off the UI thread.
    /// </summary>
    Task<string?> DocumentPreviewAsync(AttachedFile document, CancellationToken ct = default) => Task.FromResult<string?>(null);

    /// <summary>A new path in the app's own temporary folder for a file the app writes to send, such as a pasted picture.</summary>
    string NewPath(string extension);
}
