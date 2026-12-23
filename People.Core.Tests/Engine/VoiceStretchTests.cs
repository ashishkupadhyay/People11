using People.Core.Engine;

namespace People.Core.Tests.Engine;

[TestClass]
public sealed class VoiceStretchTests
{
    private const int Rate = 16000;

    private static float[] Tone(double hz, double seconds)
    {
        var samples = new float[(int)(Rate * seconds)];
        for (var i = 0; i < samples.Length; i++) samples[i] = (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / Rate));
        return samples;
    }

    /// <summary>Zero crossings upwards per second, past the first and last frame.</summary>
    private static double Frequency(float[] samples)
    {
        var (from, to) = (Rate / 10, samples.Length - Rate / 10);
        var crossings = 0;
        for (var i = from + 1; i < to; i++) if (samples[i - 1] < 0 && samples[i] >= 0) crossings++;
        return crossings / ((double)(to - from) / Rate);
    }

    [TestMethod]
    [DataRow(1.5)]
    [DataRow(2.0)]
    public void Stretch_IsShorterByTheSpeed_AndKeepsThePitch(double speed)
    {
        var tone = Tone(220, 3);

        var faster = VoiceStretch.Stretch(tone, Rate, speed);

        Assert.HasCount((int)(tone.Length / speed), faster);
        Assert.AreEqual(220, Frequency(faster), 4, "the voice stays as high as it was");
    }

    [TestMethod]
    public void Stretch_KeepsTheLoudness()
    {
        var tone = Tone(180, 2);

        var faster = VoiceStretch.Stretch(tone, Rate, 1.5);

        var peak = faster.Skip(Rate / 10).Take(faster.Length - Rate / 5).Max(Math.Abs);
        Assert.AreEqual(0.5, peak, 0.05, "the frames add up without gaps or doubling");
    }

    [TestMethod]
    public void Stretch_AtOne_IsTheSame()
    {
        var tone = Tone(300, 0.5);

        CollectionAssert.AreEqual(tone, VoiceStretch.Stretch(tone, Rate, 1));
    }

    [TestMethod]
    public void Stretch_ATinyNote_IsOnlyShortened()
    {
        var tiny = Tone(300, 0.02);

        Assert.HasCount(tiny.Length / 2, VoiceStretch.Stretch(tiny, Rate, 2));
    }

    [TestMethod]
    public void Wav_HasAHeaderAndTheSamples()
    {
        var wav = VoiceStretch.Wav([0f, 1f, -1f], Rate);

        Assert.HasCount(44 + 6, wav);
        CollectionAssert.AreEqual("RIFF"u8.ToArray(), wav[..4]);
        CollectionAssert.AreEqual("WAVE"u8.ToArray(), wav[8..12]);
        Assert.AreEqual(Rate, BitConverter.ToInt32(wav, 24));
        Assert.AreEqual(6, BitConverter.ToInt32(wav, 40));
        Assert.AreEqual(short.MaxValue, BitConverter.ToInt16(wav, 46));
        Assert.AreEqual(-short.MaxValue, BitConverter.ToInt16(wav, 48));
    }
}
