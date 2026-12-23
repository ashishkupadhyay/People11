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

    private static readonly Guid ByteAccess = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");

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

    /// <summary>IMemoryBufferByteAccess.GetBuffer: CsWinRT has no projection of it.</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBuffer(nint self, out nint data, out uint capacity);

    private static GetBuffer? _getBuffer;
    private static nint _getBufferAt;

    /// <summary>The frame's samples into <paramref name="into"/> from <paramref name="at"/>, as many as fit.</summary>
    private static int Copy(AudioFrame frame, float[] into, int at)
    {
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        var unknown = WinRT.MarshalInspectable<object>.FromManaged(reference);
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in ByteAccess, out var access));
            try
            {
                // Its third method after IUnknown's three.
                var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(access), 3 * IntPtr.Size);
                if (_getBuffer is null || _getBufferAt != method)
                {
                    _getBuffer = Marshal.GetDelegateForFunctionPointer<GetBuffer>(method);
                    _getBufferAt = method;
                }
                Marshal.ThrowExceptionForHR(_getBuffer(access, out var data, out _));
                var count = Math.Min((int)(buffer.Length / sizeof(float)), into.Length - at);
                if (count > 0) Marshal.Copy(data, into, at, count);
                return Math.Max(0, count);
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}