using People.Providers.WhatsApp;

namespace People.Core.Tests;

/// <summary>
/// When the WhatsApp outbox tries a waiting message again and when it gives up. A message that
/// can't go keeps the clock and goes when it can (Ashish's choice after the third plan-02 stage 2c
/// retest, 2026-12-11).
/// </summary>
[TestClass]
public sealed class OutboxRulesTests
{
    private static readonly DateTimeOffset s_sentAt = new(2026, 12, 11, 6, 25, 51, TimeSpan.Zero);

    [TestMethod]
    public void OutboxRetryDelay_StartsShortAndDoublesUpToAMinute()
    {
        int[] expectedSeconds = [2, 4, 8, 16, 32, 60, 60, 60];
        for (int attempt = 1; attempt <= expectedSeconds.Length; attempt++)
        {
            Assert.AreEqual(
                TimeSpan.FromSeconds(expectedSeconds[attempt - 1]),
                WhatsAppProvider.OutboxRetryDelay(attempt),
                $"after {attempt} failed attempts");
        }
        Assert.AreEqual(TimeSpan.FromSeconds(60), WhatsAppProvider.OutboxRetryDelay(int.MaxValue));
        Assert.AreEqual(TimeSpan.FromSeconds(2), WhatsAppProvider.OutboxRetryDelay(0));
    }

    [TestMethod]
    public void OutboxRetryDelay_GivesAboutTenMinutesOfTriesBeforeAStuckMessageShowsAsNotSent()
    {
        var waited = TimeSpan.Zero;
        for (int attempt = 1; attempt < WhatsAppProvider.OutboxMaxFailuresPerConnection; attempt++)
        {
            waited += WhatsAppProvider.OutboxRetryDelay(attempt);
        }
        Assert.IsTrue(waited >= TimeSpan.FromMinutes(9) && waited <= TimeSpan.FromMinutes(11), $"waited {waited}");
    }

    [TestMethod]
    [DataRow(People.Interop.BridgeStatus.NotConnected)]
    [DataRow(People.Interop.BridgeStatus.NoClient)]
    [DataRow(People.Interop.BridgeStatus.Busy)]
    [DataRow(People.Interop.BridgeStatus.Timeout)]
    [DataRow(People.Interop.BridgeStatus.Network)]
    [DataRow(People.Interop.BridgeStatus.Cancelled)]
    public void MayRetryMediaSend_KeepsTheClockWhenALaterTryCanSendIt(People.Interop.BridgeStatus status)
    {
        // ADR-P11: a stall, a lost connection, quit or no connection yet: it goes again by itself
        // (the user's own Cancel is tracked apart and always shows "Not sent").
        Assert.IsTrue(WhatsAppProvider.MayRetryMediaSend(status));
    }

    [TestMethod]
    [DataRow(People.Interop.BridgeStatus.Remote)]
    [DataRow(People.Interop.BridgeStatus.Io)]
    [DataRow(People.Interop.BridgeStatus.TooLarge)]
    [DataRow(People.Interop.BridgeStatus.InvalidArgument)]
    public void MayRetryMediaSend_ShowsNotSentWhenNoTryCanFixIt(People.Interop.BridgeStatus status)
    {
        Assert.IsFalse(WhatsAppProvider.MayRetryMediaSend(status));
    }

    [TestMethod]
    public void HasWaitedTooLong_KeepsAMessageForTwoHours()
    {
        Assert.IsFalse(WhatsAppProvider.HasWaitedTooLong(s_sentAt, null, s_sentAt.AddMinutes(5)));
        Assert.IsFalse(WhatsAppProvider.HasWaitedTooLong(s_sentAt, null, s_sentAt.AddHours(2)));
        Assert.IsTrue(WhatsAppProvider.HasWaitedTooLong(s_sentAt, null, s_sentAt.AddHours(2).AddSeconds(1)));
    }

    [TestMethod]
    public void HasWaitedTooLong_CountsFromTheUsersLastRetry()
    {
        var retriedAt = s_sentAt.AddHours(3);
        Assert.IsFalse(WhatsAppProvider.HasWaitedTooLong(s_sentAt, retriedAt, retriedAt.AddMinutes(30)));
        Assert.IsTrue(WhatsAppProvider.HasWaitedTooLong(s_sentAt, retriedAt, retriedAt.AddHours(2).AddSeconds(1)));
        // A Retry time before the send (a clock change) doesn't stretch the limit.
        Assert.IsTrue(WhatsAppProvider.HasWaitedTooLong(s_sentAt, s_sentAt.AddHours(-1), s_sentAt.AddHours(2).AddSeconds(1)));
    }
}
