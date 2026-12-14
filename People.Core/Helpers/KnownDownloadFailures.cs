using System.Collections.Concurrent;
using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// Download failures that another try in this session would only repeat, by message ID
/// (UX-CHAT-34): WhatsApp and the phone no longer have the file, or the copy the phone sent
/// again can't be opened. Selecting such a file again says so at once, without asking the phone
/// again or downloading its copy again. Kept in memory only, so after a restart the app asks
/// again and picks up a fix on WhatsApp's side (Ashish approved this with the InfoBar design,
/// 2026-12-14).
/// </summary>
public sealed class KnownDownloadFailures
{
    private readonly ConcurrentDictionary<string, MediaDownloadFailure> _byMessageId = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether another try this session can't end differently. A phone that didn't answer can
    /// answer later, and the other failures can pass, so only these two are remembered.
    /// </summary>
    public static bool IsLasting(MediaDownloadFailure failure) =>
        failure is MediaDownloadFailure.Unavailable or MediaDownloadFailure.CopyCantBeOpened;

    /// <summary>
    /// Takes the outcome of a download that ran: a lasting failure is remembered, and any other
    /// outcome forgets the message.
    /// </summary>
    public void Record(string? messageId, MediaDownloadResult result)
    {
        if (string.IsNullOrEmpty(messageId)) return;
        if (IsLasting(result.Failure))
        {
            _byMessageId[messageId] = result.Failure;
        }
        else
        {
            _byMessageId.TryRemove(messageId, out _);
        }
    }

    /// <summary>The lasting failure remembered for the message, or <see cref="MediaDownloadFailure.None"/>.</summary>
    public MediaDownloadFailure For(string? messageId) =>
        !string.IsNullOrEmpty(messageId) && _byMessageId.TryGetValue(messageId, out var failure)
            ? failure
            : MediaDownloadFailure.None;

    /// <summary>Forgets every message, for sign-out: the next account starts with none.</summary>
    public void Clear() => _byMessageId.Clear();
}
