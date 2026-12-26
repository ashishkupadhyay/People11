using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Voice notes in the bubble (plan-09 C3b), with made-up values (SEC-REL-03).</summary>
[TestClass]
public sealed class VoiceWaveTests
{
    private static MessageRow Voice(long id, long sender) => FakeEngine.Msg(id, id * 1000, sender, kind: MessageKind.Voice);

    [TestMethod]
    public void Next_TheVeryNextNoteOfTheSameSenderPastDayLines()
    {
        MessageRow?[] rows = [Voice(1, 7), null, Voice(2, 7), Voice(3, 7)];
        Assert.AreEqual(2, VoiceQueue.Next(rows, 0), "a day line between them doesn't end the run");
        Assert.AreEqual(3, VoiceQueue.Next(rows, 2));
        Assert.AreEqual(-1, VoiceQueue.Next(rows, 3), "the last one");
    }

    [TestMethod]
    public void Next_AnotherSenderATextOrADeletedNoteEndsTheRun()
    {
        MessageRow?[] rows = [Voice(1, 7), Voice(2, 8), Voice(3, 8), FakeEngine.Msg(4, 4000, 8), Voice(5, 8), Voice(6, 0), Voice(7, 0) with { Revoked = true }];
        Assert.AreEqual(-1, VoiceQueue.Next(rows, 0), "another sender");
        Assert.AreEqual(2, VoiceQueue.Next(rows, 1));
        Assert.AreEqual(-1, VoiceQueue.Next(rows, 2), "a text between");
        Assert.AreEqual(-1, VoiceQueue.Next(rows, 5), "deleted");
        Assert.AreEqual(-1, VoiceQueue.Next(rows, -1), "not in the list");
    }

    [TestMethod]
    public void Heights_SpreadsTheValuesOverSixtyFourBarsWithTheLoudestAtTheTop()
    {
        var values = Enumerable.Range(0, 64).Select(i => (byte)(i % 2 == 0 ? 0 : 50)).ToArray();

        var heights = VoiceWave.Heights(values);

        Assert.HasCount(VoiceWave.Bars, heights);
        Assert.AreEqual(VoiceWave.LowestBar, heights[0]);
        Assert.AreEqual(VoiceWave.HighestBar, heights[1], "the note's loudest reaches the top");
    }

    [TestMethod]
    public void Heights_StretchesFewValuesAndIsFlatWithoutAny()
    {
        var stretched = VoiceWave.Heights([0, 100]);
        Assert.AreEqual(VoiceWave.LowestBar, stretched[31]);
        Assert.AreEqual(VoiceWave.HighestBar, stretched[32]);

        CollectionAssert.AreEqual(Enumerable.Repeat(VoiceWave.LowestBar, VoiceWave.Bars).ToArray(), VoiceWave.Heights(null), "an audio file");
        CollectionAssert.AreEqual(Enumerable.Repeat(VoiceWave.LowestBar, VoiceWave.Bars).ToArray(), VoiceWave.Heights([0, 0, 0]), "silence");
    }

    [TestMethod]
    [DataRow(1.0, 1.5)]
    [DataRow(1.5, 2.0)]
    [DataRow(2.0, 1.0)]
    public void NextSpeed_GoesRoundAsOnThePhone(double speed, double next)
    {
        Assert.AreEqual(next, VoiceWave.NextSpeed(speed));
    }

    [TestMethod]
    public void SpeedLabel_UsesTheStringsFormat()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.AreEqual("1.5×", VoiceWave.SpeedLabel(1.5, "{0}×"));
            Assert.AreEqual("2×", VoiceWave.SpeedLabel(2, "{0}×"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [TestMethod]
    public void VoiceNotesComeBySelfAndPlayInTheBubble()
    {
        Assert.IsTrue(EngineMedia.DownloadsBySelf(MessageKind.Voice), "plan C3 decision 1");
        Assert.IsFalse(EngineMedia.DownloadsBySelf(MessageKind.Audio), "audio files wait for a click");
        Assert.IsTrue(EngineMedia.PlaysInBubble(MessageKind.Voice));
        Assert.IsTrue(EngineMedia.PlaysInBubble(MessageKind.Audio));
        Assert.IsFalse(EngineMedia.PlaysInBubble(MessageKind.Video));
    }
}
