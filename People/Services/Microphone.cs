using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using People.Core.Engine;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace People.Services;

/// <summary>
/// The PC's microphone for voice notes (plan-09 D4b, F-MED-04), through <see cref="MediaCapture"/>
/// and a <see cref="MediaFrameReader"/> on its audio source: frames come on the reader's thread,
/// are mixed to mono and go to the note's writer there, so the UI thread only starts and stops it.
/// Windows asks the user the first time, in <see cref="MediaCapture.InitializeAsync()"/>; when the
/// privacy setting is off, People doesn't ask and says so (UX-CHAT-116). The microphone is held only
/// while recording: a pause lets it go, so Windows' microphone mark goes too.
/// </summary>
public sealed partial class Microphone(ILogger<Microphone>? logger = null) : IMicrophone, IDisposable
{
    /// <summary>MF_E_NO_CAPTURE_DEVICES_AVAILABLE.</summary>
    private const int NoDevices = unchecked((int)0xC00DABE0);

    private readonly SemaphoreSlim _turn = new(1, 1);
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private volatile IAudioSink? _sink;
    private float[] _mono = [];

    // The frame's samples copied out of its locked buffer (the project has no unsafe code), reused between frames.
    private float[] _floats = [];
    private short[] _shorts = [];

    public async Task<MicrophoneStart> StartAsync(IAudioSink sink)
    {
        await _turn.WaitAsync();
        try
        {
            if (_reader is not null)
            {
                _sink = sink;
                return MicrophoneStart.Started;
            }
            // AppCapability is there from Windows 10 1903; before it, InitializeAsync below says when access is denied.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            {
                var access = AppCapability.Create("microphone").CheckAccess();
                if (access is AppCapabilityAccessStatus.DeniedByUser or AppCapabilityAccessStatus.DeniedBySystem) return MicrophoneStart.Denied;
                if (access == AppCapabilityAccessStatus.NotDeclaredByApp) return MicrophoneStart.Failed;
            }
            var capture = new MediaCapture();
            try
            {
                // On the UI thread, as Microsoft asks: the first time, Windows' consent prompt shows here.
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    StreamingCaptureMode = StreamingCaptureMode.Audio,
                    MediaCategory = MediaCategory.Speech,
                    SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                });
            }
            catch (UnauthorizedAccessException)
            {
                capture.Dispose();
                return MicrophoneStart.Denied;
            }
            catch (Exception ex) when (ex.HResult == NoDevices)
            {
                capture.Dispose();
                return MicrophoneStart.NoMicrophone;
            }
            var source = capture.FrameSources.Values.FirstOrDefault(found => found.Info.MediaStreamType == MediaStreamType.Audio);
            if (source is null)
            {
                capture.Dispose();
                return MicrophoneStart.NoMicrophone;
            }
            var reader = await capture.CreateFrameReaderAsync(source);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Buffered;
            _sink = sink;
            reader.FrameArrived += OnFrameArrived;
            if (await reader.StartAsync() != MediaFrameReaderStartStatus.Success)
            {
                _sink = null;
                reader.FrameArrived -= OnFrameArrived;
                reader.Dispose();
                capture.Dispose();
                return MicrophoneStart.Failed;
            }
            _capture = capture;
            _reader = reader;
            return MicrophoneStart.Started;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // The kind only (SEC-LOG-01).
            logger?.LogWarning("The microphone didn't start: {Kind} {Code:X8}", ex.GetType().Name, ex.HResult);
            _sink = null;
            await StopCoreAsync();
            return ex.HResult == NoDevices ? MicrophoneStart.NoMicrophone : MicrophoneStart.Failed;
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task StopAsync()
    {
        // No sample goes anywhere from now on, even before the reader has stopped.
        _sink = null;
        await _turn.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _turn.Release();
        }
    }

    public void Dispose()
    {
        _sink = null;
        _reader?.Dispose();
        _capture?.Dispose();
        _reader = null;
        _capture = null;
    }

    private async Task StopCoreAsync()
    {
        if (_reader is { } reader)
        {
            reader.FrameArrived -= OnFrameArrived;
            try
            {
                await reader.StopAsync();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                logger?.LogInformation("The microphone's reader didn't stop cleanly: {Kind}", ex.GetType().Name);
            }
            reader.Dispose();
        }
        _capture?.Dispose();
        _reader = null;
        _capture = null;
    }

    /// <summary>The reader's thread: the frame, mixed to mono, to the writer.</summary>
    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using var reference = sender.TryAcquireLatestFrame();
            if (reference?.AudioMediaFrame is not { } frame || _sink is not { } sink) return;
            var format = frame.AudioEncodingProperties;
            using var audio = frame.GetAudioFrame();
            var count = AudioFrameBytes.Read(audio, (data, length) => Mix(data, length, format));
            if (count > 0) sink.Write(_mono.AsSpan(0, count), (int)format.SampleRate);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // A frame lost while the microphone stops; the next one goes on.
            logger?.LogDebug("A microphone frame was dropped: {Kind}", ex.GetType().Name);
        }
    }

    /// <summary>The frame's samples (32-bit float or 16-bit PCM, any channels) as mono floats in <see cref="_mono"/>.</summary>
    private int Mix(nint data, int length, AudioEncodingProperties format)
    {
        var channels = (int)Math.Max(1, format.ChannelCount);
        var isFloat = string.Equals(format.Subtype, MediaEncodingSubtypes.Float, StringComparison.OrdinalIgnoreCase) || format.BitsPerSample == 32;
        var bytesPerSample = isFloat ? 4 : 2;
        var frames = length / (bytesPerSample * channels);
        if (_mono.Length < frames) _mono = new float[frames];
        if (isFloat)
        {
            if (_floats.Length < frames * channels) _floats = new float[frames * channels];
            Marshal.Copy(data, _floats, 0, frames * channels);
            var samples = _floats;
            for (var i = 0; i < frames; i++)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++) sum += samples[i * channels + c];
                _mono[i] = sum / channels;
            }
        }
        else
        {
            if (_shorts.Length < frames * channels) _shorts = new short[frames * channels];
            Marshal.Copy(data, _shorts, 0, frames * channels);
            var samples = _shorts;
            for (var i = 0; i < frames; i++)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++) sum += samples[i * channels + c] / 32768f;
                _mono[i] = sum / channels;
            }
        }
        return frames;
    }
}
