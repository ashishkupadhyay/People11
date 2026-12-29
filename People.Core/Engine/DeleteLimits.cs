namespace People.Core.Engine;

/// <summary>
/// How long "Delete for everyone" is offered on the user's own message, as the phone offers it
/// (Ashish's phone check of 29 Dec: offered from 59 h 41 min old, gone at 60 h 45 min). People offered
/// it later, and the phone then showed such a message as deleted for everyone: People follows the phone
/// rather than claim a delete other people's phones may not take. The core checks the same limit
/// (<c>changes::DELETE_FOR_EVERYONE_MS</c>). A group admin's delete of others' messages wasn't tested
/// and keeps no limit of People's own.
/// </summary>
public static class DeleteLimits
{
    /// <summary>60 hours (2 days and 12 hours) after it was sent.</summary>
    public const long ForEveryoneMs = 60L * 60 * 60 * 1000;

    /// <summary>
    /// Whether the user's own message sent at <paramref name="sentMs"/> may still be deleted for everyone at
    /// <paramref name="nowMs"/>. One still waiting to go has no limit yet: its time is WhatsApp's once it went.
    /// </summary>
    public static bool MayDeleteForEveryone(MessageAck ack, long sentMs, long nowMs) =>
        ack == MessageAck.Pending || nowMs - sentMs < ForEveryoneMs;
}
