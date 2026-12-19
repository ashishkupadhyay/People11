using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>Which message a chat list row shows when the provider's chat list is read again.</summary>
public static class ChatPreviewRules
{
    /// <summary>
    /// True when the row should take the preview and time of <paramref name="incoming"/>, a newly
    /// read copy of <paramref name="shown"/> whose preview is another message (or none).
    /// </summary>
    public static bool ShouldReplace(Chat shown, Chat incoming, DeletedMessages? deleted)
    {
        // A list read just before the delete must not bring the message back (F-SYNC-07).
        if (incoming.LastMessage is { } next && deleted?.Contains(next.Id) == true) return false;
        if (shown.LastMessage is not { } current) return true;
        // Deleted for the user: back to the message before it, which is older, or to none.
        if (deleted?.Contains(current.Id) == true) return true;

        var shownSeconds = shown.LastMessageTime.ToUnixTimeSeconds();
        var incomingSeconds = incoming.LastMessageTime.ToUnixTimeSeconds();
        if (incomingSeconds != shownSeconds) return incomingSeconds > shownSeconds;
        // In the same second, the user's message still under its old "pending_" ID stays on top.
        return !current.Id.StartsWith("pending_", StringComparison.Ordinal) || incoming.LastMessage?.IsOutgoing == true;
    }
}
