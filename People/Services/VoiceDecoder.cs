using System.Runtime.InteropServices;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using Windows.Storage;

namespace People.Services;

/// <summary>
/// Decodes a voice note to mono samples for <see cref="People.Core.Engine.VoiceStretch"/> (C3b retest).
/// Windows' own decoder, through an <see cref="AudioGraph"/> with no speaker: with no device to keep
/// time, the graph runs as fast as it can (a minute of speech in well under a second). Nothing is
/// written to disk; the samples live only while the note plays at another speed.
/// </summary>
internal static class VoiceDecoder
{
    /// <summary>WhatsApp records voice notes at 16 kHz; the stretch needs no more.</summary>
    public const int Rate = 16000;

    /// <summary>The file's samples, or <see langword="null"/> when Windows can't read it.</summary>
    public static async Task<float[]?> DecodeAsync(string path, CancellationToken cancel)
    {
        var settings = new AudioGraphSettings(AudioRenderCategory.Speech)
        {
            EncodingProperties = AudioEncodingProperties.CreatePcm(Rate, 1, 32),
            MaxPlaybackSpeedFactor = 1,
        };
        settings.EncodingProperties.Subtype = MediaEncodingSubtypes.Float;
        var made = await AudioGraph.CreateAsync(settings).AsTask(cancel);
        if (made.Status != AudioGraphCreationStatus.Success) return null;
        using var graph = made.Graph;
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(cancel);
        var input = await graph.CreateFileInputNodeAsync(file).AsTask(cancel);
        if (input.Status != AudioFileNodeCreationStatus.Success) return null;
        using var node = input.FileInputNode;
        using var output = graph.CreateFrameOutputNode();
        node.AddOutgoingConnection(output);
        var wanted = (int)Math.Ceiling(node.Duration.TotalSeconds * Rate);
        var samples = new float[wanted];
        var written = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        node.FileCompleted += (_, _) => done.TrySetResult();
        graph.QuantumStarted += (_, _) =>
        {
            using var frame = output.GetFrame();
            written += Copy(frame, samples, written);
            if (written >= samples.Length) done.TrySetResult();
        };
        graph.Start();
        using (cancel.Register(() => done.TrySetCanceled(cancel)))
        {
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel);
        }
        graph.Stop();
        return written >= samples.Length ? samples : samples[..written];
    }

    /// <summary>The frame's samples into <paramref name="into"/> from <paramref name="at"/>, as many as fit.</summary>
    private static int Copy(AudioFrame frame, float[] into, int at) => AudioFrameBytes.Read(frame, (data, length) =>
    {
        var count = Math.Min(length / sizeof(float), into.Length - at);
        if (count > 0) Marshal.Copy(data, into, at, count);
        return Math.Max(0, count);
    });
}