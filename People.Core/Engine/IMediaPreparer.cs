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
}

/// <summary>
/// A photo's or video's HD copy, with its sides as it shows: a photo's is a JPEG the app wrote of up to
/// <c>HdSide</c> pixels, without the file's EXIF (<paramref name="Temporary"/>: deleted once the core
/// encrypted it); a video's is the user's file itself, beside its 720p standard copy.
/// </summary>
public sealed record HdCopy(string Path, int Width, int Height, bool Temporary);

/// <summary>
/// A video's panel preview: its first frame (a JPEG beside the app's temporary files), its length, and
/// the size its message will have, standard and HD (d12): estimated from its length and the bits its
/// copy is made with, never more than the file, the file's own when it goes as it is. Nothing is encoded
/// for it.
/// </summary>
public sealed record VideoPreview(string Frame, long DurationMs, long StandardBytes, long HdBytes);

/// <summary>Makes what <see cref="PreparedMedia"/> holds. The app's is Windows'; the tests have their own.</summary>
public interface IMediaPreparer
{
    /// <summary>
    /// Reads <paramref name="file"/> off the UI thread: a photo becomes a JPEG of at most
    /// <c>StandardSide</c> pixels on its longer side (choice A), a video and audio keep their file.
    /// Null when Windows can't read it: a photo then goes as a document, as it is. <paramref name="hd"/>:
    /// a photo larger than its standard copy has an HD copy too, and a video over 720p goes as a 720p
    /// copy with the file itself as its HD copy (choice B). <paramref name="copied"/> hears how far a
    /// video's copies are, 0 to 100, both together (d15: the 50-minute video took 5 minutes).
    /// </summary>
    Task<PreparedMedia?> PrepareAsync(AttachedFile file, bool hd = false, CancellationToken ct = default, IProgress<int>? copied = null);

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
