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

    /// <summary>
    /// What the dialog says, or null when nothing is sending: then People quits at once. A photo or
    /// video whose copies are still being made is lost by a quit, and the dialog says so first (d15:
    /// the 50-minute video took 5 minutes to prepare; the dialog said it would be sent later). So is the
    /// HD copy of a video still being made after its standard copy: the dialog says only that one goes (d16).
    /// </summary>
    public static string? Content(StillSending sending, Func<string, string> text)
    {
        if (!sending.Any) return null;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var lost = sending.Preparing switch
        {
            0 => null,
            1 => text("QuitPreparingOne"),
            _ => string.Format(culture, text("QuitPreparingMany"), sending.Preparing),
        };
        // An HD copy still being made: only the standard copy goes (d16, coordinator's words).
        var hd = sending.HdPreparing switch
        {
            0 => null,
            1 => text("QuitHdPreparingOne"),
            _ => string.Format(culture, text("QuitHdPreparingMany"), sending.HdPreparing),
        };
        lost = lost is null ? hd : hd is null ? lost : lost + " " + hd;
        if (sending.Messages == 0 && sending.Changes == 0) return lost;
        var (count, one, many) = sending.Messages > 0
            ? (sending.Messages, "QuitSendingMessage", "QuitSendingMessages")
            : (sending.Changes, "QuitSendingChange", "QuitSendingChanges");
        // Messages are named when there are any; changes waiting with them go at the same time.
        var first = count == 1 ? text(one) : string.Format(culture, text(many), count);
        var later = first + " " + text(count == 1 ? "QuitSendingLaterOne" : "QuitSendingLaterMany");
        return lost is null ? later : lost + " " + later;
    }
}