using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>
/// Voice notes (plan-09 D4b, UX-CHAT-116) with a made-up microphone: a tone, never a real recording
/// (SEC-REL-03). The writer encodes Opus in Ogg; the composer records, pauses, keeps and sends.
/// </summary>
[TestClass]
public sealed class VoiceNoteTests
{
    private const long Ana = 5;
    private const long Ben = 6;
    private const string Folder = @"C:\made-up\media";

    /// <summary>A microphone that hands over <see cref="Seconds"/> of a tone at each start, then stops.</summary>
    private sealed class FakeMicrophone : IMicrophone
    {
        public double Seconds { get; set; } = 2;

        public int Rate { get; init; } = 48_000;

        public MicrophoneStart Answer { get; set; } = MicrophoneStart.Started;

        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public Task<MicrophoneStart> StartAsync(IAudioSink sink)
        {
            Starts++;
            if (Answer == MicrophoneStart.Started) sink.Write(Tone(Seconds, Rate, 0.5f), Rate);
            return Task.FromResult(Answer);
        }

        public Task StopAsync()
        {
            Stops++;
            return Task.CompletedTask;
        }
    }

    private static float[] Tone(double seconds, int rate, float amplitude)
    {
        var samples = new float[(int)(seconds * rate)];
        for (var i = 0; i < samples.Length; i++) samples[i] = amplitude * MathF.Sin(2 * MathF.PI * 440 * i / rate);
        return samples;
    }

    private static (FakeEngine Engine, Composer Composer, FakeMicrophone Microphone) Open(double seconds = 2)
    {
        var engine = new FakeEngine();
        var microphone = new FakeMicrophone { Seconds = seconds };
        var composer = new Composer(engine) { Microphone = microphone, MediaFolder = Folder };
        composer.Show(Ana, ChatWriting.Yes);
        return (engine, composer, microphone);
    }

    [TestMethod]
    public void Writer_EncodesOpusInOggAt16kHz()
    {
        using var writer = new VoiceNoteWriter();

        writer.Write(Tone(2, 48_000, 0.5f), 48_000);
        var ogg = writer.Finish();

        Assert.AreEqual(2.0, writer.Length.TotalSeconds, 0.01, "48 kHz in, 16 kHz counted");
        CollectionAssert.AreEqual("OggS"u8.ToArray(), ogg[..4]);
        Assert.IsGreaterThan(0, ogg.AsSpan().IndexOf("OpusHead"u8), "an Opus stream");
        Assert.IsLessThan(12_000, ogg.Length, "about 24 kbit/s: a few KB for 2 s");
        Assert.AreSame(ogg, writer.Finish(), "the same bytes again");

        writer.Write(Tone(1, 16_000, 0.5f), 16_000);
        Assert.AreEqual(2.0, writer.Length.TotalSeconds, 0.01, "nothing is taken after the end");
    }

    /// <summary>The Ogg pages of <paramref name="ogg"/>: each one's flags and granule position.</summary>
    /// <summary>The note's pages; each page's CRC must hold, and no packet may be empty (d9 retest: Windows stopped on one).</summary>
    private static List<(byte Flags, long Granule)> Pages(byte[] ogg)
    {
        var pages = new List<(byte, long)>();
        var packet = 0;
        for (var at = 0; at + 27 <= ogg.Length;)
        {
            Assert.IsTrue(ogg.AsSpan(at, 4).SequenceEqual("OggS"u8), $"a page at {at}");
            var segments = ogg[at + 26];
            var body = 0;
            for (var i = 0; i < segments; i++)
            {
                var lace = ogg[at + 27 + i];
                body += lace;
                packet += lace;
                if (lace == 255) continue;
                Assert.AreNotEqual(0, packet, $"an empty packet on page {pages.Count}");
                packet = 0;
            }
            Assert.IsTrue(OggEnd.CrcHolds(ogg.AsSpan(at, 27 + segments + body)), $"page {pages.Count}'s CRC");
            pages.Add((ogg[at + 5], BitConverter.ToInt64(ogg, at + 6)));
            at += 27 + segments + body;
        }
        return pages;
    }

    [TestMethod]
    public void OggEnd_ANoteWithAnEmptyLastPage_EndsOnThePageBefore()
    {
        using var writer = new VoiceNoteWriter();
        writer.Write(Tone(2, 16_000, 0.4f), 16_000);
        var ogg = writer.Finish();
        // As Concentus ended a note before the fix: one more page, only an empty packet, the stream's end.
        var plain = ogg.ToArray();
        var lastAt = plain.AsSpan().LastIndexOf("OggS"u8);
        plain[lastAt + 5] &= 0xFB;
        var empty = new byte[28];
        "OggS"u8.CopyTo(empty);
        empty[5] = 4;
        plain.AsSpan(lastAt + 6, 16).CopyTo(empty.AsSpan(6));
        empty[26] = 1;
        var broken = plain.Concat(empty).ToArray();

        Assert.IsTrue(OggEnd.NeedsFix(broken.AsSpan(Math.Max(0, broken.Length - 4096))));
        var fixedOgg = OggEnd.Fix(broken);
        Assert.IsFalse(OggEnd.NeedsFix(fixedOgg));
        Assert.AreEqual(4, Pages(fixedOgg)[^1].Flags & 4, "the page before ends the stream now");
        CollectionAssert.AreEqual(ogg, OggEnd.Fix(ogg), "a note without one stays as it is");
    }

    [TestMethod]
    [DataRow(7.0)]
    [DataRow(31.5)]
    [DataRow(95.0)]
    public void Writer_TheLastPageEndsTheNoteAtItsWholeLength(double seconds)
    {
        using var writer = new VoiceNoteWriter();
        // In 10 ms pieces, as the microphone gives them.
        var tone = Tone(seconds, 48_000, 0.4f);
        for (var at = 0; at < tone.Length; at += 480) writer.Write(tone.AsSpan(at, Math.Min(480, tone.Length - at)), 48_000);
        var ogg = writer.Finish();

        var pages = Pages(ogg);
        var head = ogg.AsSpan().IndexOf("OpusHead"u8);
        var preSkip = BitConverter.ToUInt16(ogg, head + 10);
        var last = pages[^1];
        Assert.AreEqual(4, last.Flags & 4, "the last page says the stream ends");
        // Ogg Opus counts at 48 kHz (RFC 7845); the player's length is the last granule less the pre-skip.
        var played = (last.Granule - preSkip) / 48_000.0;
        Assert.AreEqual(writer.Length.TotalSeconds, played, 0.05, $"granule {last.Granule}, pre-skip {preSkip}, {pages.Count} pages");
        for (var i = 3; i < pages.Count; i++) Assert.IsGreaterThanOrEqualTo(pages[i - 1].Granule, pages[i].Granule, $"page {i} goes on from the one before");
    }

    [TestMethod]
    public void Writer_GivesOneLevelPer100msAnd64Bars()
    {
        using var writer = new VoiceNoteWriter();

        writer.Write(new float[16_000], 16_000);
        writer.Write(Tone(1, 16_000, 0.5f), 16_000);

        var levels = writer.Levels();
        Assert.HasCount(20, levels);
        Assert.AreEqual(0, levels[0], "silence");
        Assert.AreEqual(VoiceNoteWriter.Level(0.5 / Math.Sqrt(2)), levels[^1]);
        Assert.HasCount(10, writer.Levels(10), "only the new ones");
        var bars = writer.Waveform();
        Assert.HasCount(VoiceWave.Bars, bars);
        Assert.AreEqual(0, bars[0]);
        Assert.AreEqual(levels[^1], bars[^1]);
    }

    [TestMethod]
    public void Draft_BarsStartEmptyGrowFromTheRightAndFillTheirWidth()
    {
        using var draft = new VoiceDraft(1);
        draft.Refresh();
        Assert.IsEmpty(draft.Heights, "nothing recorded yet: no bars, not a row of dots (d8 retest)");

        draft.Writer.Write(Tone(1, 16_000 / 2, 0.5f), 16_000);
        draft.Refresh();
        Assert.HasCount(5, draft.Heights, "only the levels that came; the view puts them at the right");

        draft.Fit(VoiceDraft.BarsFor(30));
        Assert.AreEqual(10, draft.BarCount, "30 epx hold 10 bars of 3 epx");
        Assert.AreEqual(30, draft.BarsWidth);
        draft.Writer.Write(Tone(1, 16_000 * 2, 0.5f), 16_000);
        draft.Refresh();
        Assert.HasCount(10, draft.Heights, "recording: the newest that fit");

        draft.Phase = VoicePhase.Paused;
        draft.Fit(VoiceDraft.BarsFor(300));
        Assert.HasCount(100, draft.Heights, "paused: the whole note over the whole width");
        Assert.AreEqual(8, VoiceDraft.BarsFor(0), "a few at least");
    }

    [TestMethod]
    public void Level_SpansThe50dBBelowFullScale()
    {
        Assert.AreEqual(0, VoiceNoteWriter.Level(0));
        Assert.AreEqual(0, VoiceNoteWriter.Level(0.001), "-60 dBFS is silence");
        Assert.AreEqual(50, VoiceNoteWriter.Level(Math.Pow(10, -25 / 20.0)));
        Assert.AreEqual(100, VoiceNoteWriter.Level(1));
    }

    [TestMethod]
    public async Task RecordPauseSend_SendsOneVoiceNoteWithItsLengthAndBars()
    {
        var (engine, composer, microphone) = Open();
        Assert.IsTrue(composer.CanRecord);

        Assert.AreEqual(MicrophoneStart.Started, await composer.RecordAsync());
        Assert.IsTrue(composer.Voice?.IsRecording);
        Assert.IsFalse(composer.ShowsBox, "the record bar stands in the box's place");

        composer.PauseVoice();
        Assert.IsTrue(composer.Voice?.IsPaused);
        Assert.IsTrue(composer.Voice?.CanListen);
        Assert.AreEqual(1, microphone.Stops);

        await composer.SendVoiceAsync();

        Assert.IsNull(composer.Voice);
        var (chat, file) = Assert.ContainsSingle(engine.FilesSent);
        Assert.AreEqual(Ana, chat);
        Assert.AreEqual(OutgoingKind.Voice, file.Kind);
        Assert.AreEqual(2000L, file.DurationMs, 20L);
        Assert.HasCount(VoiceWave.Bars, file.Waveform!);
        Assert.IsFalse(System.IO.File.Exists(file.Path), "the temporary copy is deleted once the core has its own");
    }

    [TestMethod]
    public async Task SendVoiceAsync_DropsANoteUnderASecond()
    {
        var (engine, composer, _) = Open(seconds: 0.5);
        await composer.RecordAsync();

        await composer.SendVoiceAsync();

        Assert.IsNull(composer.Voice);
        Assert.IsEmpty(engine.FilesSent);
    }

    [TestMethod]
    public async Task RecordAsync_DeniedLeavesTheBox()
    {
        var (_, composer, microphone) = Open();
        microphone.Answer = MicrophoneStart.Denied;

        Assert.AreEqual(MicrophoneStart.Denied, await composer.RecordAsync());

        Assert.IsNull(composer.Voice);
        Assert.IsTrue(composer.ShowsBox);
    }

    [TestMethod]
    public async Task AnotherChat_PausesTheNoteAndKeepsItForItsChat()
    {
        var (_, composer, microphone) = Open();
        await composer.RecordAsync();
        var draft = composer.Voice;

        composer.Show(Ben, ChatWriting.Yes);
        Assert.IsNull(composer.Voice, "Ben's chat has no note");
        Assert.AreEqual(1, microphone.Stops);

        composer.Show(Ana, ChatWriting.Yes);
        Assert.AreSame(draft, composer.Voice);
        Assert.IsTrue(composer.Voice?.IsPaused);

        Assert.AreEqual(MicrophoneStart.Started, await composer.ResumeVoiceAsync());
        Assert.AreEqual(4.0, composer.Voice!.Writer.Length.TotalSeconds, 0.01, "recorded on after what was there");
    }

    [TestMethod]
    public async Task SendVoiceAsync_ACoreThatFailsBringsTheNoteBackPaused()
    {
        var (engine, composer, _) = Open();
        await composer.RecordAsync();
        engine.FailNextFile = EngineError.Io;

        await composer.SendVoiceAsync();

        Assert.IsNotNull(composer.Voice, "nothing recorded is lost");
        Assert.IsTrue(composer.Voice.IsPaused);
        Assert.AreEqual(1, composer.FilesNotSent);
        Assert.IsEmpty(engine.FilesSent);

        await composer.SendVoiceAsync();
        Assert.AreEqual(2000L, Assert.ContainsSingle(engine.FilesSent).File.DurationMs, 20L, "it goes on a second try");
    }

    [TestMethod]
    public async Task DeleteVoice_ForgetsTheNote()
    {
        var (engine, composer, _) = Open();
        await composer.RecordAsync();

        composer.DeleteVoice();

        Assert.IsNull(composer.Voice);
        Assert.IsTrue(composer.CanRecord);
        composer.Show(Ben, ChatWriting.Yes);
        composer.Show(Ana, ChatWriting.Yes);
        Assert.IsNull(composer.Voice);
        Assert.IsEmpty(engine.FilesSent);
    }

    [TestMethod]
    public void CanRecord_OnlyWithAnEmptyBox()
    {
        var (_, composer, _) = Open();

        composer.Text = "made up";

        Assert.IsFalse(composer.CanRecord);
    }
}
