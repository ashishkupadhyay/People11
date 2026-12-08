using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// The one place that decides whether a message status may change (plan-01 §6, review item D7).
/// Status only moves forward: Sending → Sent → Delivered → Read. Failed is reachable only from
/// Sending, and a Failed message can be retried (Sending) or confirmed by a later ack or receipt.
/// </summary>
/// <remarks>
/// Forward jumps (for example Sending → Read) are allowed because receipts can arrive before the
/// server ack (see pitfalls-and-invariants, "Receipts can arrive before their message").
/// The enum order can't be compared directly: <see cref="MessageStatus.Failed"/> sorts after
/// <see cref="MessageStatus.Read"/>, which is how a read message used to turn into Failed.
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
            // Sending again is only a retry of a failed message.
            (_, MessageStatus.Sending) => from == MessageStatus.Failed,
            // A failed message that later gets an ack or a receipt was sent after all.
            (MessageStatus.Failed, _) => true,
            _ => Rank(to) > Rank(from),
        };
    }

    /// <summary>Returns the status to keep when <paramref name="incoming"/> arrives for a message in <paramref name="current"/>.</summary>
    public static MessageStatus Merge(MessageStatus current, MessageStatus incoming) =>
        CanTransition(current, incoming) ? incoming : current;

    private static int Rank(MessageStatus status) => status switch
    {
        MessageStatus.Sending => 0,
        MessageStatus.Sent => 1,
        MessageStatus.Delivered => 2,
        MessageStatus.Read => 3,
        _ => -1,
    };
}
