using System;

namespace People.Core.Models;

/// <summary>
/// What the upload of one of the user's media messages is doing, for its bubble's ring
/// (plan-02 stage 2b, UX-CHAT-32).
/// </summary>
public enum MediaUploadState
{
    /// <summary>No ring: nothing is uploading (finished, never started here, or failed for good).</summary>
    None,

    /// <summary>Waiting for the large-upload slot, or encrypting: an indeterminate ring.</summary>
    Preparing,

    /// <summary>Sending bytes: a determinate ring and the size as text.</summary>
    Uploading,

    /// <summary>
    /// The last try stopped (no data for 30 s, or a lost connection) and the message goes again
    /// by itself (ADR-P11): an indeterminate ring, and Cancel still works.
    /// </summary>
    Waiting,

    /// <summary>
    /// No ring: the server has the file and the message is being written. Kept apart from
    /// <see cref="None"/> so the bubble can tell Narrator the upload finished.
    /// </summary>
    Uploaded,
}

/// <summary>One media message's upload, as its bubble shows it.</summary>
/// <param name="MessageId">The message's WhatsApp ID.</param>
/// <param name="State">What the upload is doing.</param>
/// <param name="SentBytes">Bytes the server has, counted from a resumed upload's offset.</param>
/// <param name="TotalBytes">Bytes to send.</param>
public readonly record struct MediaUploadProgress(string MessageId, MediaUploadState State, long SentBytes, long TotalBytes)
{
    /// <summary>
    /// The ring's value, 0 to 99: never 100 before the server has the file (UX-CHAT-32). 0 while
    /// the ring is indeterminate.
    /// </summary>
    public double Percent =>
        State == MediaUploadState.Uploading && TotalBytes > 0
            ? Math.Clamp(SentBytes * 100.0 / TotalBytes, 0.0, 99.0)
            : 0.0;

    /// <summary>True while the bubble shows the ring and its Cancel button.</summary>
    public bool IsActive => IsActiveState(State);

    /// <summary>True for the states that show the ring.</summary>
    public static bool IsActiveState(MediaUploadState state) =>
        state is MediaUploadState.Preparing or MediaUploadState.Uploading or MediaUploadState.Waiting;
}
