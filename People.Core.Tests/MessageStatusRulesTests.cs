using People.Core.Helpers;
using People.Core.Models;

namespace People.Core.Tests;

[TestClass]
public sealed class MessageStatusRulesTests
{
    [TestMethod]
    [DataRow(MessageStatus.Sending, MessageStatus.Sent)]
    [DataRow(MessageStatus.Sending, MessageStatus.Failed)]
    [DataRow(MessageStatus.Sending, MessageStatus.Delivered)] // receipt arrived before the ack
    [DataRow(MessageStatus.Sending, MessageStatus.Read)]
    [DataRow(MessageStatus.Sent, MessageStatus.Delivered)]
    [DataRow(MessageStatus.Sent, MessageStatus.Read)]
    [DataRow(MessageStatus.Delivered, MessageStatus.Read)]
    [DataRow(MessageStatus.Failed, MessageStatus.Sent)] // a late ack
    [DataRow(MessageStatus.Failed, MessageStatus.Delivered)]
    [DataRow(MessageStatus.Failed, MessageStatus.Read)]
    public void CanTransition_AllowsForwardMoves(MessageStatus from, MessageStatus to)
    {
        Assert.IsTrue(MessageStatusRules.CanTransition(from, to), $"{from} -> {to}");
    }

    [TestMethod]
    [DataRow(MessageStatus.Read, MessageStatus.Failed)]
    [DataRow(MessageStatus.Delivered, MessageStatus.Failed)]
    [DataRow(MessageStatus.Sent, MessageStatus.Failed)]
    [DataRow(MessageStatus.Read, MessageStatus.Delivered)]
    [DataRow(MessageStatus.Read, MessageStatus.Sent)]
    [DataRow(MessageStatus.Delivered, MessageStatus.Sent)]
    [DataRow(MessageStatus.Sent, MessageStatus.Sending)]
    [DataRow(MessageStatus.Read, MessageStatus.Sending)]
    [DataRow(MessageStatus.Failed, MessageStatus.Sending)] // only the user's Retry sends it again
    [DataRow(MessageStatus.Read, MessageStatus.Read)]
    [DataRow(MessageStatus.Failed, MessageStatus.Failed)]
    public void CanTransition_RejectsBackwardMoves(MessageStatus from, MessageStatus to)
    {
        Assert.IsFalse(MessageStatusRules.CanTransition(from, to), $"{from} -> {to}");
    }

    [TestMethod]
    public void Merge_FailedMessageConfirmedLater_EndsSent()
    {
        // Regression for D7: Failed (4) sorts after Sent (1), so a plain ">" kept it Failed forever.
        var status = MessageStatus.Sending;
        status = MessageStatusRules.Merge(status, MessageStatus.Failed);
        status = MessageStatusRules.Merge(status, MessageStatus.Sent);

        Assert.AreEqual(MessageStatus.Sent, status);
    }

    [TestMethod]
    public void Merge_StaleSendingCopy_DoesNotUndoAFailure()
    {
        // Plan-02 stage 2c: the bridge's cache can still hold a failed message as Sending. Taking
        // that copy would put the message back in the outbox and send it without the user asking.
        var status = MessageStatusRules.Merge(MessageStatus.Failed, MessageStatus.Sending);

        Assert.AreEqual(MessageStatus.Failed, status);
    }

    [TestMethod]
    public void Merge_ReadMessage_NeverShowsFailed()
    {
        // Regression for D7: Failed (4) > Read (3) let a late failure overwrite Read.
        var status = MessageStatusRules.Merge(MessageStatus.Read, MessageStatus.Failed);

        Assert.AreEqual(MessageStatus.Read, status);
    }

    [TestMethod]
    [DataRow(MessageStatus.Failed, true)]
    [DataRow(MessageStatus.Sending, false)]
    [DataRow(MessageStatus.Sent, false)]
    [DataRow(MessageStatus.Delivered, false)]
    [DataRow(MessageStatus.Read, false)]
    public void CanRetry_OnlyAFailedMessage(MessageStatus status, bool expected)
    {
        Assert.AreEqual(expected, MessageStatusRules.CanRetry(status), status.ToString());
    }

    [TestMethod]
    [DataRow(MessageStatus.Sent, true)] // the server's ack carries WhatsApp's time
    [DataRow(MessageStatus.Delivered, true)]
    [DataRow(MessageStatus.Read, true)]
    [DataRow(MessageStatus.Sending, false)] // still the PC's time
    [DataRow(MessageStatus.Failed, false)]
    public void ShouldTakeTimestamp_SentMessage_OnlyFromAConfirmedCopy(MessageStatus incoming, bool expected)
    {
        Assert.AreEqual(expected, MessageStatusRules.ShouldTakeTimestamp(isOutgoing: true, incoming), incoming.ToString());
    }

    [TestMethod]
    public void ShouldTakeTimestamp_ReceivedMessage_AlwaysTakesTheNewTime()
    {
        Assert.IsTrue(MessageStatusRules.ShouldTakeTimestamp(isOutgoing: false, MessageStatus.Delivered));
        Assert.IsTrue(MessageStatusRules.ShouldTakeTimestamp(isOutgoing: false, MessageStatus.Read));
    }

    [TestMethod]
    [DataRow(-1, false)]
    [DataRow(0, true)]
    [DataRow(4, true)]
    [DataRow(5, false)]
    public void IsKnown_RejectsStatusValuesOutsideTheEnum(int value, bool expected)
    {
        Assert.AreEqual(expected, MessageStatusRules.IsKnown(value), value.ToString());
    }
}
