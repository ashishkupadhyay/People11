namespace People.Core.Engine;

/// <summary>
/// The question before quitting while the user's messages or changes are still on their way (plan-09
/// D5b, UX-NOTIF-15). With the new core quitting loses nothing: the outbox stays on the disk and sends
/// at the next start, so the dialog says that, not that it won't be sent (Ashish's choice C, 2026-12-27).
/// </summary>
public static class QuitQuestion
{
    public const string Title = "QuitSendingTitle";
    public const string QuitButton = "QuitSendingQuit";
    public const string CancelButton = "QuitSendingCancel";

    /// <summary>What the dialog says, or null when nothing is sending: then People quits at once.</summary>
    public static string? Content(StillSending sending, Func<string, string> text)
    {
        if (!sending.Any) return null;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var (count, one, many) = sending.Messages > 0
            ? (sending.Messages, "QuitSendingMessage", "QuitSendingMessages")
            : (sending.Changes, "QuitSendingChange", "QuitSendingChanges");
        // Messages are named when there are any; changes waiting with them go at the same time.
        var first = count == 1 ? text(one) : string.Format(culture, text(many), count);
        return first + " " + text(count == 1 ? "QuitSendingLaterOne" : "QuitSendingLaterMany");
    }
}