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
/// </summary>
public sealed partial class VoicePlayer(IDispatcherService dispatcher, ILogger<VoicePlayer>? logger = null) : IVoicePlayer, IDisposable
{
    private readonly Lock _lock = new();
    private MediaPlayer? _player;
    private long? _current;
    private bool _playing;
    private TimeSpan _position;
    private TimeSpan _duration;
    private double _speed = 1;
    private long _asked;
    private int _queued;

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
            if (_player is { } player) player.PlaybackSession.PlaybackRate = value;
            Raise();
        }
    }

    public event EventHandler? Changed;

    public void Play(long message, string path, TimeSpan from)
    {
        var player = _player ??= Make();
        lock (_lock)
        {
            _current = message;
            _position = from;
            _duration = TimeSpan.Zero;
            _playing = false;
            _asked = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        // The file is already checked and marked by the core (SEC-FILE-01); Windows decodes it.
        player.Source = MediaSource.CreateFromUri(new Uri(path));
        player.PlaybackSession.Position = from;
        player.PlaybackSession.PlaybackRate = Speed;
        player.Play();
        Raise();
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
        player.PlaybackSession.Position = to;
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
        _player?.Dispose();
        _player = null;
    }

    private MediaPlayer Make()
    {
        // Not the system's media controls: a voice note in a chat is not "now playing" (as the phone).
        var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Speech };
        player.CommandManager.IsEnabled = false;
        player.PlaybackSession.PlaybackStateChanged += (session, _) => OnState(session);
        player.PlaybackSession.PositionChanged += (session, _) =>
        {
            lock (_lock) _position = session.Position;
            Raise();
        };
        player.MediaOpened += (sender, _) =>
        {
            lock (_lock) _duration = sender.PlaybackSession.NaturalDuration;
            Raise();
        };
        player.MediaEnded += (_, _) =>
        {
            // Back to the start, as the phone shows a note that played to its end.
            lock (_lock)
            {
                _playing = false;
                _position = TimeSpan.Zero;
                _current = null;
            }
            Raise();
        };
        player.MediaFailed += (_, args) =>
        {
            // The error's kind only (SEC-LOG-01).
            logger?.LogWarning("A voice note didn't play: {Error}", args.Error);
            Stop();
        };
        return player;
    }

    private void OnState(MediaPlaybackSession session)
    {
        var playing = session.PlaybackState == MediaPlaybackState.Playing;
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
