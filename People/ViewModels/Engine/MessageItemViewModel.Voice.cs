using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// A voice note or an audio file in its bubble (plan-09 C3b, F-MED-03): the play button, the waveform
/// from the message's values with the played part, the time, and the speed while it plays. The one
/// player is the chat's (<see cref="IMessageItemHost.PlayVoice"/>); this item only shows its numbers.
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>The waveform's width in epx: 64 bars of 2 with 1 between.</summary>
    public const double VoiceWaveWidth = VoiceWave.Bars * 3 - 1;

    /// <summary>Set while the player's numbers are shown, so the slider's echo isn't taken for a seek.</summary>
    private bool _voiceShowing;
    /// <summary>Where a note that isn't playing starts: where the user dragged it, or where it was paused.</summary>
    private TimeSpan _voiceFrom;
    private bool _playWhenHere;

    [ObservableProperty] public partial bool IsVoice { get; private set; }

    [ObservableProperty] public partial double[] VoiceBars { get; private set; } = [];

    /// <summary>This note is the player's, playing or paused.</summary>
    [ObservableProperty] public partial bool IsVoiceCurrent { get; private set; }

    [ObservableProperty] public partial bool IsVoicePlaying { get; private set; }

    /// <summary>0 to 100; the user's change seeks.</summary>
    [ObservableProperty] public partial double VoicePercent { get; set; }

    [ObservableProperty] public partial double VoicePlayedWidth { get; private set; }

    /// <summary>The note's length, or where it is while it plays or is paused.</summary>
    [ObservableProperty] public partial string VoiceTime { get; private set; } = string.Empty;

    [ObservableProperty] public partial string VoiceSpeed { get; private set; } = string.Empty;

    /// <summary>Play, pause, or download first.</summary>
    [ObservableProperty] public partial string VoiceGlyph { get; private set; } = "\uE768";

    [ObservableProperty] public partial string VoiceAction { get; private set; } = string.Empty;

    /// <summary>For Narrator: "Voice message, 0:42, played 0:10".</summary>
    [ObservableProperty] public partial string VoiceName { get; private set; } = string.Empty;

    /// <summary>
    /// The microphone is in the accent colour once played: a received note by the user, the user's own
    /// by the other person, as on the phone. Not shown while it is the player's: the speed is.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVoiceUnplayed))]
    public partial bool IsVoicePlayed { get; private set; }

    public bool IsVoiceUnplayed => !IsVoicePlayed;

    [ObservableProperty] public partial bool ShowVoiceMic { get; private set; }

    public long VoiceDurationMs => Row?.Media?.DurationMs ?? 0;

    /// <summary>The play button: plays, pauses, goes on; a note not here downloads, then plays.</summary>
    public void PlayVoice()
    {
        if (!IsVoice) return;
        if (IsHere)
        {
            _host.PlayVoice(this, _voiceFrom);
            return;
        }
        _playWhenHere = true;
        Download();
    }

    public void NextVoiceSpeed() => _host.NextVoiceSpeed();

    partial void OnVoicePercentChanged(double value)
    {
        if (_voiceShowing || !IsVoice) return;
        var length = TimeSpan.FromMilliseconds(VoiceDurationMs);
        _voiceFrom = length * Math.Clamp(value / 100, 0, 1);
        if (IsVoiceCurrent) _host.SeekVoice(this, _voiceFrom);
        else ShowVoice(null);
    }

    /// <summary>
    /// The player's state for this note, or <see langword="null"/> when another one (or none) is the
    /// player's. Called by the chat when the player changes, and when the row changes.
    /// </summary>
    public void ShowVoice(IVoicePlayer? player)
    {
        if (!IsVoice || Row is not { } row) return;
        var current = player is not null && player.Current == row.Id;
        var length = current && player!.Duration > TimeSpan.Zero ? player.Duration : TimeSpan.FromMilliseconds(VoiceDurationMs);
        var at = current ? player!.Position : _voiceFrom;
        if (current) _voiceFrom = at;
        else if (IsVoiceCurrent && player is not null && player.Current is null) _voiceFrom = TimeSpan.Zero; // played to its end
        IsVoiceCurrent = current;
        IsVoicePlaying = current && player!.IsPlaying;
        var shown = at > TimeSpan.Zero || current;
        var fraction = length > TimeSpan.Zero ? Math.Clamp(at / length, 0, 1) : 0;
        _voiceShowing = true;
        VoicePercent = fraction * 100;
        _voiceShowing = false;
        VoicePlayedWidth = Math.Round(VoiceWaveWidth * fraction, 1);
        var lengthText = MessageText.Duration((long)length.TotalMilliseconds);
        VoiceTime = shown ? MessageText.Duration((long)at.TotalMilliseconds) : lengthText;
        VoiceSpeed = current ? VoiceWave.SpeedLabel(player!.Speed, Text("EngineVoiceSpeed")) : string.Empty;
        VoiceGlyph = !IsHere ? "\uE896" : IsVoicePlaying ? "\uE769" : "\uE768";
        var kind = MessageText.KindWord(row.Kind, Text);
        VoiceAction = !IsHere ? PictureAction
            : string.Format(CultureInfo.CurrentCulture, Text(IsVoicePlaying ? "EngineVoicePause" : "EngineVoicePlay"), kind);
        VoiceName = shown
            ? string.Format(CultureInfo.CurrentCulture, Text("EngineVoiceNamePlayed"), kind, lengthText, VoiceTime)
            : string.Format(CultureInfo.CurrentCulture, Text("EngineVoiceName"), kind, lengthText);
        IsVoicePlayed = row.Ack == MessageAck.Played;
        ShowVoiceMic = !current && row.Kind == MessageKind.Voice;
    }

    /// <summary>The note's file came after a click on play: it plays now.</summary>
    private void PlayIfAsked()
    {
        if (!_playWhenHere || !IsHere) return;
        _playWhenHere = false;
        _host.PlayVoice(this, _voiceFrom);
    }
}
