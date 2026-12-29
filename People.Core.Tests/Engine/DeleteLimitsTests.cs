using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>"Delete for everyone" on the user's own message: offered for 60 hours, as on the phone (Ashish, 29 Dec).</summary>
[TestClass]
public sealed class DeleteLimitsTests
{
    private const long Sent = 1_800_000_000_000;
    private const long Minute = 60_000;

    [TestMethod]
    public void MayDeleteForEveryone_AMinuteInsideSixtyHours_IsOffered() =>
        Assert.IsTrue(DeleteLimits.MayDeleteForEveryone(MessageAck.Read, Sent, Sent + DeleteLimits.ForEveryoneMs - Minute));

    [TestMethod]
    public void MayDeleteForEveryone_AMinutePastSixtyHours_IsNotOffered() =>
        Assert.IsFalse(DeleteLimits.MayDeleteForEveryone(MessageAck.Delivered, Sent, Sent + DeleteLimits.ForEveryoneMs + Minute));

    [TestMethod]
    public void MayDeleteForEveryone_OneStillWaitingToGo_HasNoLimitYet() =>
        Assert.IsTrue(DeleteLimits.MayDeleteForEveryone(MessageAck.Pending, Sent, Sent + 3 * DeleteLimits.ForEveryoneMs));

    [TestMethod]
    [DataRow(59 * 60 + 41, true, DisplayName = "59 h 41 min: the phone still offered it")]
    [DataRow(60 * 60 + 45, false, DisplayName = "60 h 45 min: the phone no longer did")]
    public void MayDeleteForEveryone_AsThePhoneDid(int minutes, bool offered) =>
        Assert.AreEqual(offered, DeleteLimits.MayDeleteForEveryone(MessageAck.Read, Sent, Sent + minutes * Minute));
}
