using System.Buffers.Binary;
using Concentus.Common;
using Concentus.Enums;
using Concentus.Oggfile;
using Concentus.Structs;

namespace People.Core.Engine;

/// <summary>
/// Encodes a voice note while it is recorded (plan-09 D4b, F-MED-04, UX-CHAT-116): mono Opus in Ogg at
/// 16 kHz and 24 kbit/s, as WhatsApp's phones record, into memory only, so nothing of the recording
/// is on disk until it is sent (SEC-DATA-08). The microphone's thread writes each piece as it comes
/// (<see cref="Write"/>), so the encoding runs off the UI thread and in pieces; the UI thread reads the
/// length, the levels and a copy to listen to. A minute is about 180 KB.
/// <para>
/// Concentus is managed code only: its factory may load a native libopus instead, which the
/// package doesn't ship, so the classes are made directly (their constructors are marked obsolete for
/// that reason alone).
/// </para>
/// </summary>
public sealed class VoiceNoteWriter : IAudioSink, IDisposable
{
    public const int Rate = 16_000;

    /// <summary>One level per this many samples: 100 ms, which the live waveform draws as one bar.</summary>
    public const int LevelSamples = Rate / 10;

    /// <summary>The most one note may hold; recording stops there (an hour, far past any note people send).</summary>
    public static TimeSpan Longest { get; } = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private readonly MemoryStream _stream = new();
    private readonly OpusOggWriteStream _ogg;
    private readonly List<byte> _levels = [];
#pragma warning disable CS0618 // Managed Concentus on purpose, see the summary.
    private SpeexResampler? _resampler;
#pragma warning restore CS0618
    private int _resamplerRate;
    private float[] _resampled = new float[Rate / 10];
    private long _samples;
    private double _levelSum;
    private int _levelCount;
    private byte[]? _finished;

    public VoiceNoteWriter()
    {
#pragma warning disable CS0618
        var encoder = new OpusEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP)
        {
            Bitrate = 24_000,
            UseVBR = true,
            SignalType = OpusSignal.OPUS_SIGNAL_VOICE,
        };
#pragma warning restore CS0618
        // Pages of 200 ms: what is recorded can be listened to after a pause, short of the last page.
        _ogg = new OpusOggWriteStream(encoder, _stream, null, Rate, 5, leaveOpen: true)
        {
            MaxAudioLengthPerPage = TimeSpan.FromMilliseconds(200),
        };
    }

    /// <summary>How long the note is.</summary>
    public TimeSpan Length
    {
        get
        {
            lock (_lock) return TimeSpan.FromSeconds((double)_samples / Rate);
        }
    }

    /// <summary>The recording reached <see cref="Longest"/>: nothing more is taken.</summary>
    public bool IsFull => Length >= Longest;

    /// <summary>Sent or given up: nothing more is taken.</summary>
    public bool IsFinished
    {
        get
        {
            lock (_lock) return _finished is not null;
        }
    }

    /// <summary>
    /// One level per 100 ms so far, 0 (silence, -50 dBFS and lower) to 100 (full scale), from
    /// <paramref name="from"/> on: the live waveform takes only the new ones.
    /// </summary>
    public byte[] Levels(int from = 0)
    {
        lock (_lock) return from >= _levels.Count ? [] : _levels.GetRange(from, _levels.Count - from).ToArray();
    }

    public int LevelCount
    {
        get
        {
            lock (_lock) return _levels.Count;
        }
    }

    /// <summary>Mono samples from the microphone at <paramref name="rate"/>, -1 to 1. The microphone's thread.</summary>
    public void Write(ReadOnlySpan<float> samples, int rate)
    {
        if (samples.IsEmpty || rate <= 0) return;
        lock (_lock)
        {
            if (_finished is not null || _samples >= (long)(Longest.TotalSeconds * Rate)) return;
            var input = Resample(samples, rate);
            var room = (long)(Longest.TotalSeconds * Rate) - _samples;
            if (input.Length > room) input = input[..(int)room];
            if (input.Length == 0) return;
            _ogg.WriteSamples(input, 0, input.Length);
            _samples += input.Length;
            Measure(input);
        }
    }

    /// <summary>The samples at 16 kHz, as an array for Concentus; the microphone may change between a pause and the next part.</summary>
    private float[] Resample(ReadOnlySpan<float> samples, int rate)
    {
        if (rate == Rate) return samples.ToArray();
        if (_resampler is null || _resamplerRate != rate)
        {
            _resampler?.Dispose();
#pragma warning disable CS0618
            _resampler = new SpeexResampler(1, rate, Rate, 5);
#pragma warning restore CS0618
            _resamplerRate = rate;
        }
        var wanted = (int)((long)samples.Length * Rate / rate) + 16;
        if (_resampled.Length < wanted) _resampled = new float[wanted];
        var inLength = samples.Length;
        var outLength = _resampled.Length;
        // Speex reads but doesn't change its input; Concentus asks for a writable span all the same.
        var copy = samples.ToArray();
        _resampler.Process(0, copy.AsSpan(), ref inLength, _resampled.AsSpan(), ref outLength);
        return _resampled[..outLength];
    }

    private void Measure(ReadOnlySpan<float> samples)
    {
        foreach (var sample in samples)
        {
            _levelSum += sample * sample;
            if (++_levelCount < LevelSamples) continue;
            _levels.Add(Level(Math.Sqrt(_levelSum / _levelCount)));
            _levelSum = 0;
            _levelCount = 0;
        }
    }

    /// <summary>An RMS of 0 to 1 as 0 to 100 over the 50 dB below full scale, where speech is.</summary>
    public static byte Level(double rms)
    {
        if (rms <= 0) return 0;
        var db = 20 * Math.Log10(rms);
        return (byte)Math.Clamp(Math.Round((db + 50) * 2), 0, 100);
    }

    /// <summary>What is recorded so far, to listen to while paused: all but the last 200 ms at most.</summary>
    public byte[] Snapshot()
    {
        lock (_lock) return _finished ?? _stream.ToArray();
    }

    /// <summary>The whole note, ended; the same bytes again after the first call.</summary>
    public byte[] Finish()
    {
        lock (_lock)
        {
            if (_finished is not null) return _finished;
            _ogg.Finish();
            _finished = WithoutEmptyEnd(_stream.ToArray());
            _stream.SetLength(0);
            return _finished;
        }
    }

    /// <summary>
    /// Concentus.Oggfile 1.0.7's <c>OpusOggWriteStream.Finish</c> ends the stream with one more page that
    /// holds a single empty packet. An Opus packet has at least one byte (RFC 6716, 3.1), and Windows'
    /// decoder stopped the note about 4 s early on it (d9 retest). So the note ends on the page before
    /// instead: it has the same granule position, so the same length.
    /// </summary>
    private static byte[] WithoutEmptyEnd(byte[] ogg)
    {
        int before = -1, last = -1;
        for (var at = 0; at + 27 <= ogg.Length;)
        {
            int segments = ogg[at + 26];
            var next = at + 27 + segments;
            for (var i = 0; i < segments && at + 27 + i < ogg.Length; i++) next += ogg[at + 27 + i];
            (before, last) = (last, at);
            at = next;
        }
        var emptyEnd = before >= 0 && ogg.Length - last == 28 && (ogg[last + 5] & 0x04) != 0 && ogg[last + 26] == 1 && ogg[last + 27] == 0;
        if (!emptyEnd) return ogg;
        var ended = ogg[..last];
        ended[before + 5] |= 0x04; // the end of the stream
        ended.AsSpan(before + 22, 4).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(ended.AsSpan(before + 22), OggCrc(ended.AsSpan(before)));
        return ended;
    }

    /// <summary>Ogg's page CRC: polynomial 0x04C11DB7, not reflected, over the page with its CRC field at 0.</summary>
    private static uint OggCrc(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        foreach (var b in page)
        {
            crc ^= (uint)b << 24;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }

    /// <summary>
    /// The 64 values the message carries (0 to 100, <see cref="VoiceWave.Bars"/>), each the loudest
    /// level of its part of the note, as the phone's bars rise with the voice.
    /// </summary>
    public byte[] Waveform(int count = VoiceWave.Bars)
    {
        var levels = Levels();
        var bars = new byte[count];
        if (levels.Length == 0) return bars;
        for (var i = 0; i < bars.Length; i++)
        {
            var start = (int)((long)i * levels.Length / bars.Length);
            var end = Math.Max(start + 1, (int)((long)(i + 1) * levels.Length / bars.Length));
            byte loudest = 0;
            for (var j = start; j < end && j < levels.Length; j++) loudest = Math.Max(loudest, levels[j]);
            bars[i] = loudest;
        }
        return bars;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _finished ??= [];
            _resampler?.Dispose();
            _resampler = null;
            _stream.Dispose();
        }
    }
}
