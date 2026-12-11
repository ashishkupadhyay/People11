using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// The one place that decides whether a message status may change (plan-01 §6, review item D7).
/// Status only moves forward: Sending → Sent → Delivered → Read. Failed is reachable only from
/// Sending, and a Failed message is confirmed by a later ack or receipt, or sent again by the
/// user's Retry (<see cref="CanRetry"/>).
/// </summary>
/// <remarks>
/// Forward jumps (for example Sending → Read) are allowed because receipts can arrive before the
/// server ack (see pitfalls-and-invariants, "Receipts can arrive before their message").
/// The enum order can't be compared directly: <see cref="MessageStatus.Failed"/> sorts after
/// <see cref="MessageStatus.Read"/>, which is how a read message used to turn into Failed.
/// Failed → Sending is not a transition any copy of a message may cause: an older copy (the
/// bridge's cache, a list loaded before the failure) still says Sending, and taking it would
/// queue a message the user saw fail to be sent on its own (plan-02 stage 2c). Only Retry, an
/// action of the user's, sets Sending again.
/// </remarks>
public static class MessageStatusRules
{
    /// <summary>Returns true when a message in <paramref name="from"/> may move to <paramref name="to"/>.</summary>
    public static bool CanTransition(MessageStatus from, MessageStatus to)
    {
        if (from == to) return false;

        return (from, to) switch
        {
            // Failed only comes from an attempt that hasn't been acknowledged yet.
            (_, MessageStatus.Failed) => from == MessageStatus.Sending,
            // Nothing goes back to Sending; a retry sets it explicitly (CanRetry).
            (_, MessageStatus.Sending) => false,
            // A failed message that later gets an ack or a receipt was sent after all.
            (MessageStatus.Failed, _) => true,
            _ => Rank(to) > Rank(from),
        };
    }

    /// <summary>Returns the status to keep when <paramref name="incoming"/> arrives for a message in <paramref name="current"/>.</summary>
    public static MessageStatus Merge(MessageStatus current, MessageStatus incoming) =>
        CanTransition(current, incoming) ? incoming : current;

    /// <summary>True when the user may send a message in <paramref name="status"/> again (UX-CHAT-29).</summary>
    public static bool CanRetry(MessageStatus status) => status == MessageStatus.Failed;

    /// <summary>
    /// True when a copy of a message whose status is <paramref name="incomingStatus"/> carries the
    /// time to keep (REL-TIME-01). A message the user sent shows the PC's time only while it is
    /// being sent; a copy WhatsApp has confirmed (Sent, Delivered or Read) carries WhatsApp's time
    /// from the server's ack, and a Sending or Failed copy only the PC's. A received message takes
    /// the time of each copy, as before.
    /// </summary>
    public static bool ShouldTakeTimestamp(bool isOutgoing, MessageStatus incomingStatus) =>
        !isOutgoing || incomingStatus is MessageStatus.Sent or MessageStatus.Delivered or MessageStatus.Read;

    /// <summary>True for a status value a message may have; anything else from the bridge is ignored (SEC-FFI-02).</summary>
    public static bool IsKnown(int status) =>
        status is >= (int)MessageStatus.Sending and <= (int)MessageStatus.Failed;

    private static int Rank(MessageStatus status) => status switch
    {
        MessageStatus.Sending => 0,
        MessageStatus.Sent => 1,
        MessageStatus.Delivered => 2,
        MessageStatus.Read => 3,
        _ => -1,
    };
}
