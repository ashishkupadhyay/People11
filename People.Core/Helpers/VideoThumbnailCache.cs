using System.Security.Cryptography;
using System.Text;

namespace People.Core.Helpers;

/// <summary>
/// Where the app keeps the still frames it makes for video bubbles: its own storage, never the
/// folder the video came from. They used to be written beside the video as
/// <c>&lt;video&gt;.thumb.jpg</c>, which left a stray file in the user's folder for every video sent
/// (Ashish, 2026-12-09; arch-03 data storage).
/// </summary>
public static class VideoThumbnailCache
{
    /// <summary>
    /// <c>%LOCALAPPDATA%\People\Thumbnails</c>, next to the downloaded media folder. In the packaged
    /// app Windows redirects this into the package's own <c>LocalCache\Local</c> folder.
    /// </summary>
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "People", "Thumbnails");

    /// <summary>
    /// The thumbnail path for <paramref name="videoPath"/>: a hash of the full path, so the
    /// name reveals nothing about the file and the same video always maps to the same file.
    /// </summary>
    public static string PathFor(string videoPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(videoPath);
        string normalized;
        try
        {
            normalized = Path.GetFullPath(videoPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            normalized = videoPath;
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized.ToUpperInvariant()));
        return Path.Combine(Root, Convert.ToHexString(hash, 0, 16) + ".jpg");
    }

    /// <summary>The existing thumbnail for <paramref name="videoPath"/>, or <see langword="null"/>.</summary>
    public static string? TryGetExisting(string videoPath)
    {
        var path = PathFor(videoPath);
        return File.Exists(path) ? path : null;
    }
}
