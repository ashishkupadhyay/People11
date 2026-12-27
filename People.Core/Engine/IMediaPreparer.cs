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

/// <summary>Makes what <see cref="PreparedMedia"/> holds. The app's is Windows'; the tests have their own.</summary>
public interface IMediaPreparer
{
    /// <summary>
    /// Reads <paramref name="file"/> off the UI thread: a photo becomes a JPEG of at most
    /// <c>StandardSide</c> pixels on its longer side (choice A), a video and audio keep their file.
    /// Null when Windows can't read it: a photo then goes as a document, as it is. <paramref name="hd"/>:
    /// a photo larger than its standard copy has an HD copy too, and a video over 720p goes as a 720p
    /// copy with the file itself as its HD copy (choice B).
    /// </summary>
    Task<PreparedMedia?> PrepareAsync(AttachedFile file, bool hd = false, CancellationToken ct = default);

    /// <summary>
    /// A video's first frame for the preview, as a JPEG beside the app's temporary files, and its
    /// length; null when Windows can't read it. Off the UI thread.
    /// </summary>
    Task<(string Frame, long DurationMs)?> PreviewAsync(AttachedFile video, CancellationToken ct = default);

    /// <summary>A new path in the app's own temporary folder for a file the app writes to send, such as a pasted picture.</summary>
    string NewPath(string extension);
}
