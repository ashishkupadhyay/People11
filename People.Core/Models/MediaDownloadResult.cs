namespace People.Core.Models;

/// <summary>Why a received file couldn't be downloaded (UX-CHAT-34).</summary>
public enum MediaDownloadFailure
{
    /// <summary>No failure: downloaded, or not tried yet.</summary>
    None,
    /// <summary>It timed out, the network dropped or the app wasn't connected: selecting the bubble tries again.</summary>
    TryAgain,
    /// <summary>WhatsApp no longer has the file and the sender's phone couldn't provide it: only a new send helps.</summary>
    Unavailable,
}

/// <summary>The outcome of a media download: the file's path, or why there is none.</summary>
public readonly record struct MediaDownloadResult(string? Path, MediaDownloadFailure Failure)
{
    public bool IsSuccess => !string.IsNullOrEmpty(Path);

    public static MediaDownloadResult Success(string path) => new(path, MediaDownloadFailure.None);

    public static MediaDownloadResult Failed(MediaDownloadFailure failure) => new(null, failure);
}
