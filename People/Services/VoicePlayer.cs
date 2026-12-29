using Microsoft.Extensions.Logging;
using People.Core.Diagnostics;
using People.Core.Engine;
using People.Core.Interfaces;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace People.Services;

/// <summary>
/// The app's one <see cref="MediaPlayer"/> for voice notes and audio files in bubbles (plan-09 C3b,
/// PERF-IMG-03). It is made on the first play, so a session without one costs nothing. The player's
/// events come on its own threads; <see cref="Changed"/> goes out on the UI thread, at most once per
/// UI turn. It logs how long a note took to start after the click (<c>voice-start</c>, budget 200 ms).
/// <para>
/// Speeds (C3b retest): Windows' Ogg source plays WhatsApp's notes at 1× only; it takes another rate
/// and ignores it. So at 1.5× or 2× the note is decoded once (<see cref="VoiceDecoder"/>, about a
/// twentieth of its length) and played stretched from memory (<see cref="VoiceStretch"/>: faster, the
/// voice as high as it was). Until the decoding is done the note goes on at 1×. Positions and lengths
/// are the note's own, whatever the speed. At 1× nothing is decoded.
/// </para>
/// </summary>
public sealed partial class VoicePlayer(IDispatcherService dispatcher, ILogger<VoicePlayer>? logger = null) : IVoicePlayer, IDisposable
{
    private readonly Lock _lock = new();
    private MediaPlayer? _player;
    private MediaSource? _source;
    private long? _current;
    private string? _path;
    private bool _playing;
    private TimeSpan _position;
    private TimeSpan _duration;
    private double _speed = 1;
    /// <summary>How much faster than the note the source plays: 1 for the file itself.</summary>
    private double _sourceSpeed = 1;
    private long _asked;
    private long _speedAsked;
    /// <summary>The note opened ahead of its click, while no note is the player's.</summary>
    private long? _prepared;
    private int _queued;

    /// <summary>The current note's samples once decoded, and its stretched copies by speed.</summary>
    private float[]? _samples;
    private long? _samplesOf;
    private readonly Dictionary<double, byte[]> _stretched = [];
    private CancellationTokenSource? _decoding;

    public long? Current { get { lock (_lock) return _current; } }

    public bool IsPlaying { get { lock (_lock) return _playing; } }

    public TimeSpan Position { get { lock (_lock) return _position; } }

    public TimeSpan Duration { get { lock (_lock) return _duration; } }

    public double Speed
    {
        get { lock (_lock) return _speed; }
        set
        {
            lock (_lock) _speed = value;
            _speedAsked = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Current is { } current && _path is { } path)
            {
                if (_samples is null && _decoding is null && !IsOne(value)) Decode(current, path);
                SwitchIfReady();
            }
            Raise();
        }
    }

    public event EventHandler? Changed;

    public event EventHandler<long>? Ended;

    public void Play(long message, string path, TimeSpan from)
    {
        var player = _player ??= Make();
        if (_samplesOf != message) Forget();
        lock (_lock)
        {
            _current = message;
            _path = path;
            _position = from;
            _duration = TimeSpan.Zero;
            _playing = false;
            _asked = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        var speed = Speed;
        var wav = Stretched(speed);
        if (_prepared == message && wav is null && IsOne(speed) && _source is not null)
        {
            player.PlaybackSession.Position = from;
            lock (_lock) _duration = player.PlaybackSession.NaturalDuration;
        }
        else Open(wav is null ? 1 : speed, from, wav);
        _prepared = null;
        player.Play();
        if (_samples is null && !IsOne(speed)) Decode(message, path);
        Raise();
    }

    public void Play(long message, byte[] ogg, TimeSpan from)
    {
        var player = _player ??= Make();
        Forget();
        _prepared = null;
        lock (_lock)
        {
            _current = message;
            // No path: Speed leaves it at 1×, as there is no file to decode.
            _path = null;
            _position = from;
            _duration = TimeSpan.Zero;
            _playing = false;
            _asked = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        var old = _source;
        // The draft is in memory only (SEC-DATA-08); Windows decodes the Ogg from it.
        _source = MediaSource.CreateFromStream(new MemoryStream(ogg, writable: false).AsRandomAccessStream(), "audio/ogg");
        _sourceSpeed = 1;
        player.Source = _source;
        player.PlaybackSession.Position = from;
        old?.Dispose();
        player.Play();
        Raise();
    }

    public void Prepare(long message, string path)
    {
        // At another speed the decoding is the wait; a note that is the player's stays as it is.
        if (Current is not null || _prepared == message || !IsOne(Speed)) return;
        _player ??= Make();
        Forget();
        _prepared = message;
        _path = path;
        Open(1, TimeSpan.Zero, null);
    }

    public void Pause()
    {
        _player?.Pause();
    }

    public void Resume()
    {
        if (_player is null || Current is null) return;
        _player.Play();
    }

    public void Seek(TimeSpan to)
    {
        if (_player is not { } player || Current is null) return;
        player.PlaybackSession.Position = to / _sourceSpeed;
        lock (_lock) _position = to;
        Raise();
    }

    public void Stop()
    {
        if (_player is { } player)
        {
            player.Pause();
            player.Source = null;
        }
        _source?.Dispose();
        _source = null;
        _prepared = null;
        Forget();
        lock (_lock)
        {
            if (_current is null) return;
            _current = null;
            _playing = false;
            _position = TimeSpan.Zero;
        }
        Raise();
    }

    public void Dispose()
    {
        Forget();
        _source?.Dispose();
        _player?.Dispose();
        _player = null;
    }

    private static bool IsOne(double speed) => Math.Abs(speed - 1) < 0.01;

    /// <summary>Plays the file itself (<paramref name="wav"/> null) or a stretched copy, from the note's <paramref name="at"/>.</summary>
    private void Open(double sourceSpeed, TimeSpan at, byte[]? wav)
    {
        if (_player is not { } player || _path is not { } path) return;
        var old = _source;
        // The file is already checked and marked by the core (SEC-FILE-01); Windows decodes it. The
        // stretched copy is in memory only.
        _source = wav is not null
            ? MediaSource.CreateFromStream(new MemoryStream(wav, writable: false).AsRandomAccessStream(), "audio/wav")
            : Mended(path) is { } ogg
                ? MediaSource.CreateFromStream(new MemoryStream(ogg, writable: false).AsRandomAccessStream(), "audio/ogg")
                : MediaSource.CreateFromUri(new Uri(path));
        _sourceSpeed = sourceSpeed;
        player.Source = _source;
        player.PlaybackSession.Position = at / sourceSpeed;
        old?.Dispose();
    }

    /// <summary>
    /// A note People sent before d10 ends with an empty packet, and Windows stopped it about 4 s early
    /// (<see cref="OggEnd"/>): such a note plays from a mended copy in memory, the file as it is. Only
    /// its last 4 KB are read to tell; a note is about 180 KB a minute.
    /// </summary>
    private byte[]? Mended(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            if (file.Length is < 28 or > 32 * 1024 * 1024) return null;
            var tail = new byte[(int)Math.Min(4096, file.Length)];
            file.Seek(-tail.Length, SeekOrigin.End);
            file.ReadExactly(tail);
            if (!OggEnd.NeedsFix(tail)) return null;
            var whole = new byte[file.Length];
            file.Seek(0, SeekOrigin.Begin);
            file.ReadExactly(whole);
            return OggEnd.Fix(whole);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogInformation("A voice note's end couldn't be read: {Kind}", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>The note stretched to <paramref name="speed"/>, once its samples are here; null at 1×.</summary>
    private byte[]? Stretched(double speed)
    {
        if (IsOne(speed) || _samples is not { } samples) return null;
        if (!_stretched.TryGetValue(speed, out var wav))
        {
            wav = VoiceStretch.Wav(VoiceStretch.Stretch(samples, VoiceDecoder.Rate, speed), VoiceDecoder.Rate);
            _stretched[speed] = wav;
        }
        return wav;
    }

    /// <summary>After a speed change or the decoding: the player goes on at the speed asked for, from where it is.</summary>
    private void SwitchIfReady()
    {
        var speed = Speed;
        var wav = Stretched(speed);
        var wanted = wav is null ? 1 : speed;
        if (Math.Abs(wanted - _sourceSpeed) < 0.01) return;
        bool playing;
        TimeSpan at;
        lock (_lock)
        {
            playing = _playing;
            at = _position;
        }
        Open(wanted, at, wav);
        if (playing) _player?.Play();
        if (_speedAsked != 0) PerfLog.Stage("voice-speed", (long)System.Diagnostics.Stopwatch.GetElapsedTime(_speedAsked).TotalMilliseconds);
        _speedAsked = 0;
    }

    /// <summary>Decodes the note off the UI thread; when it is done, the player takes the speed asked for.</summary>
    private void Decode(long message, string path)
    {
        _decoding?.Cancel();
        var cancel = _decoding = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var samples = await VoiceDecoder.DecodeAsync(path, cancel.Token);
                PerfLog.Stage("voice-decode", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if (samples is null) logger?.LogInformation("A voice note couldn't be decoded for another speed");
                if (samples is null || cancel.IsCancellationRequested) return;
                dispatcher.Enqueue(() =>
                {
                    if (cancel.IsCancellationRequested || Current != message) return;
                    _samples = samples;
                    _samplesOf = message;
                    SwitchIfReady();
                });
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                // Stopped, or another note: nothing to keep.
            }
            catch (Exception ex)
            {
                // The kind only (SEC-LOG-01). The note still plays at 1×.
                logger?.LogInformation("Decoding a voice note failed: {Kind}", ex.GetType().Name);
            }
        }, cancel.Token);
    }

    private void Forget()
    {
        _decoding?.Cancel();
        _decoding = null;
        _samples = null;
        _samplesOf = null;
        _stretched.Clear();
    }

    private MediaPlayer Make()
    {
        // Not the system's media controls: a voice note in a chat is not "now playing" (as the phone).
        var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Speech };
        player.CommandManager.IsEnabled = false;
        player.PlaybackSession.PlaybackStateChanged += (session, _) => OnState(session);
        player.PlaybackSession.PositionChanged += (session, _) =>
        {
            lock (_lock) _position = session.Position * _sourceSpeed;
            Raise();
        };
        player.MediaOpened += (sender, _) =>
        {
            // A note opened ahead (Prepare) gets its length again when it plays.
            lock (_lock) _duration = sender.PlaybackSession.NaturalDuration * _sourceSpeed;
            Raise();
        };
        player.MediaEnded += (_, _) =>
        {
            // Back to the start, as the phone shows a note that played to its end.
            long? ended;
            lock (_lock)
            {
                ended = _current;
                _playing = false;
                _position = TimeSpan.Zero;
                _current = null;
            }
            Raise();
            // After Changed: the chat may start the next note (UX-CHAT-106).
            if (ended is { } message) dispatcher.Enqueue(() => Ended?.Invoke(this, message));
        };
        player.MediaFailed += (_, args) =>
        {
            // The error's kind only (SEC-LOG-01).
            logger?.LogWarning("A voice note didn't play: {Error}", args.Error);
            dispatcher.Enqueue(Stop);
        };
        return player;
    }

    private void OnState(MediaPlaybackSession session)
    {
        var state = session.PlaybackState;
        // A change of speed opens the note again: that isn't a pause.
        if (state is MediaPlaybackState.Opening or MediaPlaybackState.Buffering) return;
        var playing = state == MediaPlaybackState.Playing;
        long asked;
        lock (_lock)
        {
            _playing = playing;
            asked = _asked;
            if (playing) _asked = 0;
        }
        if (playing && asked != 0) PerfLog.Stage("voice-start", (long)System.Diagnostics.Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
        Raise();
    }

    /// <summary>One <see cref="Changed"/> per UI turn, however often the player reports (ARCH-THREAD-06).</summary>
    private void Raise()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        dispatcher.Enqueue(() =>
        {
            Volatile.Write(ref _queued, 0);
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }
}
