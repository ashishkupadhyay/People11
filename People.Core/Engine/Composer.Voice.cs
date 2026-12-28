using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// Voice notes (plan-09 D4b, F-MED-04, UX-CHAT-116), as on Android with its recording locked: the
/// microphone button where Send is while the box is empty starts one; the bar then has Delete, the
/// time, the waveform, Pause, and Send. Paused, it can be listened to and recorded on. Leaving the
/// chat, another page or the window closing to the tray pauses it, and it waits as that chat's draft
/// while People runs; quitting forgets it. The note is in memory only until it is sent: then a copy
/// goes to a temporary file the core copies at once, and that file is deleted (SEC-DATA-08). UI thread.
/// </summary>
public sealed partial class Composer
{
    /// <summary>The player plays a draft under this ID: no message has one below zero.</summary>
    public const long DraftVoiceId = -1;

    /// <summary>A note shorter than this isn't sent: a click that wasn't meant, as the phone drops a tap.</summary>
    public static TimeSpan ShortestVoice { get; } = TimeSpan.FromSeconds(1);

    private readonly Dictionary<long, VoiceDraft> _voiceDrafts = [];
    private CancellationTokenSource? _voiceTicks;
    private bool _watchingPlayer;

    /// <summary>The PC's microphone; null where there is none to ask, as in most tests.</summary>
    public IMicrophone? Microphone { get; init; }

    /// <summary>The bubbles' player, which also plays a draft to listen to.</summary>
    public IVoicePlayer? Player { get; init; }

    /// <summary>The open chat's voice note: the record bar shows it instead of the box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVoice), nameof(CanRecord), nameof(ShowsBox))]
    public partial VoiceDraft? Voice { get; private set; }

    public bool HasVoice => Voice is not null;

    private int _voiceBars = VoiceDraft.Bars;

    /// <summary>
    /// The record bar's bars fill <paramref name="width"/> epx, from the time to Pause (d8 retest: "the
    /// waveform should stretch from timer till the pause button"); the view tells it as its size changes.
    /// </summary>
    public void FitVoiceBars(double width)
    {
        _voiceBars = VoiceDraft.BarsFor(width);
        Voice?.Fit(_voiceBars);
    }

    partial void OnVoiceChanged(VoiceDraft? value) => value?.Fit(_voiceBars);

    /// <summary>The microphone button shows: nothing typed, nothing edited, no note yet (UX-CHAT-20).</summary>
    public bool CanRecord => Microphone is not null && CanWrite && Editing is null && Voice is null && string.IsNullOrWhiteSpace(Text);

    /// <summary>The box and its buttons show; the record bar stands in their place while there is a note.</summary>
    public bool ShowsBox => CanWrite && Voice is null;

    /// <summary>
    /// The microphone button: Windows asks for the microphone the first time, then the note starts.
    /// Null when nothing was asked (the user can't record here, or the chat changed meanwhile).
    /// </summary>
    public async Task<MicrophoneStart?> RecordAsync()
    {
        if (!CanRecord || Microphone is not { } microphone) return null;
        var chat = Chat;
        var draft = new VoiceDraft(chat);
        var started = await StartAsync(microphone, draft);
        if (started != MicrophoneStart.Started)
        {
            draft.Dispose();
            return started;
        }
        if (chat != Chat || !CanRecord)
        {
            // Another chat while Windows asked: that recording is no one's.
            await microphone.StopAsync();
            draft.Dispose();
            return null;
        }
        StopTyping();
        Problem = null;
        FilesNotSent = 0;
        _voiceDrafts[chat] = draft;
        draft.Phase = VoicePhase.Recording;
        Voice = draft;
        StartTicks(draft);
        return started;
    }

    /// <summary>Pause: the microphone goes, and what is recorded can be listened to.</summary>
    public void PauseVoice()
    {
        if (Voice is not { IsRecording: true } draft) return;
        Park(draft);
    }

    /// <summary>The microphone button of a paused note: it records on, after what is there.</summary>
    public async Task<MicrophoneStart?> ResumeVoiceAsync()
    {
        if (Voice is not { CanResume: true } draft || Microphone is not { } microphone) return null;
        StopListening(draft);
        var started = await StartAsync(microphone, draft);
        if (started != MicrophoneStart.Started) return started;
        if (Voice != draft || !draft.CanResume)
        {
            await microphone.StopAsync();
            return null;
        }
        draft.Phase = VoicePhase.Recording;
        StartTicks(draft);
        return started;
    }

    /// <summary>Delete: the note is gone, without asking, as on the phone.</summary>
    public void DeleteVoice()
    {
        if (Voice is not { } draft) return;
        Voice = null;
        _voiceDrafts.Remove(draft.Chat);
        Forget(draft);
    }

    /// <summary>Listen to the paused note, or pause it; it plays from where it stopped.</summary>
    public void ListenToVoice()
    {
        if (Voice is not { CanListen: true } draft || Player is not { } player) return;
        WatchPlayer(player);
        if (player.Current == DraftVoiceId)
        {
            if (player.IsPlaying) player.Pause();
            else player.Resume();
            return;
        }
        player.Play(DraftVoiceId, draft.Writer.Snapshot(), draft.Heard);
    }

    /// <summary>
    /// Sends the note in its chat, answering the reply bar's message. The bar closes at once; when the
    /// core couldn't store it, the note comes back paused, so nothing recorded is lost.
    /// </summary>
    public async Task SendVoiceAsync()
    {
        if (Voice is not { } draft || !CanWrite || MediaFolder is not { } folder) return;
        var chat = Chat;
        var quoted = Replying?.Id ?? 0;
        if (draft.IsRecording) StopRecording(draft);
        StopListening(draft);
        Voice = null;
        _voiceDrafts.Remove(chat);
        var ogg = draft.Writer.Finish();
        var length = draft.Writer.Length;
        if (length < ShortestVoice)
        {
            draft.Dispose();
            return;
        }
        if (Replying is not null) CancelReply();
        var file = new OutgoingFile(string.Empty, OutgoingKind.Voice)
        {
            Quoted = quoted,
            DurationMs = (long)length.TotalMilliseconds,
            Waveform = draft.Writer.Waveform(),
        };
        string? path = null;
        await _sending.WaitAsync();
        try
        {
            path = Preparer?.NewPath(".ogg") ?? Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.ogg");
            await File.WriteAllBytesAsync(path, ogg);
            var id = await engine.SendMediaAsync(chat, file with { Path = path }, folder);
            draft.Dispose();
            Sent?.Invoke(this, id);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("A voice note wasn't stored for sending: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            if (_voiceDrafts.TryAdd(chat, draft))
            {
                // Sent while recording: the microphone has gone, so it comes back paused, ready to send again.
                draft.Phase = VoicePhase.Paused;
                draft.Refresh();
                if (chat == Chat && Voice is null) Voice = draft;
                if (chat == Chat) FilesNotSent = 1;
            }
            else
            {
                draft.Dispose();
            }
        }
        finally
        {
            _sending.Release();
            // The core has its own copy, or none was made: this one goes either way.
            if (path is not null) Attachments.Drop(path, temporary: true);
        }
    }

    /// <summary>The chat goes off the screen (another chat, page or the tray): a recording pauses and waits.</summary>
    private void ParkVoice()
    {
        if (Voice is not { } draft) return;
        Park(draft);
    }

    /// <summary>The note of the chat that opens, if one waits.</summary>
    private void ShowVoice(long chat) => Voice = _voiceDrafts.GetValueOrDefault(chat);

    private void Park(VoiceDraft draft)
    {
        StopListening(draft);
        if (!draft.IsRecording) return;
        StopRecording(draft);
        draft.Phase = VoicePhase.Paused;
        draft.Refresh();
    }

    private void StopRecording(VoiceDraft draft)
    {
        StopTicks();
        // The microphone takes no more samples once this call is made; letting it go finishes later.
        _ = Microphone?.StopAsync();
        draft.Refresh();
    }

    private async Task<MicrophoneStart> StartAsync(IMicrophone microphone, VoiceDraft draft)
    {
        try
        {
            return await microphone.StartAsync(draft.Writer);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger?.LogWarning("The microphone didn't start: {Kind}", ex.GetType().Name);
            return MicrophoneStart.Failed;
        }
    }

    private void Forget(VoiceDraft draft)
    {
        StopListening(draft);
        if (draft.IsRecording) StopRecording(draft);
        draft.Dispose();
    }

    private void StopListening(VoiceDraft draft)
    {
        if (Player?.Current == DraftVoiceId) Player.Stop();
        draft.IsListening = false;
        draft.Heard = TimeSpan.Zero;
    }

    /// <summary>The time and the waveform ten times a second while recording, on the UI thread.</summary>
    private void StartTicks(VoiceDraft draft)
    {
        StopTicks();
        var ticks = new CancellationTokenSource();
        _voiceTicks = ticks;
        _ = TickAsync(draft, ticks.Token);
    }

    private void StopTicks()
    {
        _voiceTicks?.Cancel();
        _voiceTicks?.Dispose();
        _voiceTicks = null;
    }

    private async Task TickAsync(VoiceDraft draft, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                draft.Refresh();
                // An hour: the recording stops there and waits to be sent.
                if (draft.Writer.IsFull && draft.IsRecording) Park(draft);
            }
        }
        catch (OperationCanceledException)
        {
            // Paused, sent or deleted.
        }
    }

    private void WatchPlayer(IVoicePlayer player)
    {
        if (_watchingPlayer) return;
        _watchingPlayer = true;
        player.Changed += (_, _) =>
        {
            if (Voice is not { } draft) return;
            var mine = player.Current == DraftVoiceId;
            draft.IsListening = mine && player.IsPlaying;
            if (mine) draft.Heard = player.Position;
        };
        player.Ended += (_, message) =>
        {
            if (message == DraftVoiceId && Voice is { } draft) draft.Heard = TimeSpan.Zero;
        };
    }
}
