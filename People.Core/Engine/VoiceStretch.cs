using System.Buffers.Binary;
using System.Numerics;

namespace People.Core.Engine;

/// <summary>
/// A voice note played faster without a higher voice (C3b retest, UX-CHAT-56). Windows plays
/// WhatsApp's Ogg Opus notes, but its Ogg source has no other rates: the player takes 1.5 and stays
/// at 1, and Windows' own speed change (AudioGraph) raises the pitch. So the note is decoded once and
/// stretched here with WSOLA (waveform-similarity overlap-add): frames are taken further apart than
/// they are laid down, each at the place that best continues the one before, so the waves match.
/// Pure, so it is tested with made-up tones.
/// </summary>
public static class VoiceStretch
{
    /// <summary>A frame: 30 ms. Speech pitch periods are under 20 ms, so a frame holds more than one.</summary>
    private const double FrameSeconds = 0.030;

    /// <summary>How far a frame may move to match the one before: 8 ms, under one pitch period of a low voice.</summary>
    private const double SearchSeconds = 0.008;

    /// <summary><paramref name="samples"/> (mono, -1 to 1) at <paramref name="speed"/> times, the same pitch.</summary>
    public static float[] Stretch(ReadOnlySpan<float> samples, int rate, double speed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(rate, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(speed, 0);
        if (Math.Abs(speed - 1) < 0.01) return samples.ToArray();
        var frame = Math.Max(16, (int)(rate * FrameSeconds) & ~1);
        var hop = frame / 2;
        var search = Math.Max(1, (int)(rate * SearchSeconds));
        var length = (int)(samples.Length / speed);
        if (samples.Length < frame * 2) return Resample(samples, length);

        var window = new float[frame];
        for (var i = 0; i < frame; i++) window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / frame);
        var output = new float[length + frame];
        var weight = new float[length + frame];
        var previous = 0;
        for (var k = 0; ; k++)
        {
            var at = k * hop;
            if (at >= length) break;
            var from = k == 0 ? 0 : Best(samples, previous + hop, (int)(k * hop * speed), frame, hop, search);
            if (from + frame > samples.Length) break;
            for (var i = 0; i < frame && at + i < output.Length; i++)
            {
                output[at + i] += samples[from + i] * window[i];
                weight[at + i] += window[i];
            }
            previous = from;
        }
        var result = new float[length];
        for (var i = 0; i < length; i++) result[i] = weight[i] > 1e-3f ? output[i] / weight[i] : 0;
        return result;
    }

    /// <summary>
    /// Where near <paramref name="nominal"/> the next frame starts: the place whose first half looks
    /// most like what follows the last frame (<paramref name="natural"/>), so the overlap adds up.
    /// </summary>
    private static int Best(ReadOnlySpan<float> samples, int natural, int nominal, int frame, int overlap, int search)
    {
        if (natural + overlap > samples.Length) return Math.Clamp(nominal, 0, Math.Max(0, samples.Length - frame));
        var target = samples.Slice(natural, overlap);
        var best = Math.Clamp(nominal, 0, Math.Max(0, samples.Length - frame));
        var bestScore = float.NegativeInfinity;
        for (var delta = -search; delta <= search; delta++)
        {
            var start = nominal + delta;
            if (start < 0 || start + frame > samples.Length) continue;
            var score = Dot(samples.Slice(start, overlap), target);
            if (score > bestScore)
            {
                bestScore = score;
                best = start;
            }
        }
        return best;
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        }
        var total = Vector.Sum(sum);
        for (; i < a.Length; i++) total += a[i] * b[i];
        return total;
    }

    /// <summary>A note too short to stretch: only made shorter (a few milliseconds).</summary>
    private static float[] Resample(ReadOnlySpan<float> samples, int length)
    {
        var result = new float[length];
        for (var i = 0; i < length; i++) result[i] = samples[Math.Min(samples.Length - 1, (int)((long)i * samples.Length / Math.Max(1, length)))];
        return result;
    }

    /// <summary>A 16-bit mono WAV file of <paramref name="samples"/>, for the player.</summary>
    public static byte[] Wav(ReadOnlySpan<float> samples, int rate)
    {
        const int Header = 44;
        var data = samples.Length * 2;
        var wav = new byte[Header + data];
        var span = wav.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], Header - 8 + data);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], data);
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(span[(Header + i * 2)..], (short)Math.Round(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue));
        }
        return wav;
    }
}
