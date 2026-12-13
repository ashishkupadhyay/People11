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
    /// <summary>
    /// The server no longer has the file and the user's phone, asked to send it again, didn't
    /// answer in 35 s: it is most likely off or offline. Another try works once it is back
    /// (2d retest 3).
    /// </summary>
    PhoneDidNotAnswer,
}

/// <summary>The outcome of a media download: the file's path, or why there is none.</summary>
public readonly record struct MediaDownloadResult(string? Path, MediaDownloadFailure Failure)
{
    public bool IsSuccess => !string.IsNullOrEmpty(Path);

    public static MediaDownloadResult Success(string path) => new(path, MediaDownloadFailure.None);

    public static MediaDownloadResult Failed(MediaDownloadFailure failure) => new(null, failure);

    /// <summary>
    /// Whether the user is told why, in a flyout over the chat (UX-CHAT-34). Any other failure
    /// only brings the download button back.
    /// </summary>
    public bool NeedsTelling => Failure is MediaDownloadFailure.Unavailable or MediaDownloadFailure.PhoneDidNotAnswer;
}

/// <summary>A download of <paramref name="Message"/>'s file that failed in a way the user is told about.</summary>
public sealed record MediaDownloadFailedEventArgs(Message Message, MediaDownloadFailure Failure);
