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
    [DataRow(MessageStatus.Failed, MessageStatus.Sending)] // retry
    [DataRow(MessageStatus.Failed, MessageStatus.Sent)]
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
    [DataRow(MessageStatus.Read, MessageStatus.Read)]
    [DataRow(MessageStatus.Failed, MessageStatus.Failed)]
    public void CanTransition_RejectsBackwardMoves(MessageStatus from, MessageStatus to)
    {
        Assert.IsFalse(MessageStatusRules.CanTransition(from, to), $"{from} -> {to}");
    }

    [TestMethod]
    public void Merge_FailedMessageRetriedSuccessfully_EndsSent()
    {
        // Regression for D7: Failed (4) sorts after Sent (1), so a plain ">" kept it Failed forever.
        var status = MessageStatus.Sending;
        status = MessageStatusRules.Merge(status, MessageStatus.Failed);
        status = MessageStatusRules.Merge(status, MessageStatus.Sending);
        status = MessageStatusRules.Merge(status, MessageStatus.Sent);

        Assert.AreEqual(MessageStatus.Sent, status);
    }

    [TestMethod]
    public void Merge_ReadMessage_NeverShowsFailed()
    {
        // Regression for D7: Failed (4) > Read (3) let a late failure overwrite Read.
        var status = MessageStatusRules.Merge(MessageStatus.Read, MessageStatus.Failed);

        Assert.AreEqual(MessageStatus.Read, status);
    }
}
