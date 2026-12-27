using CommunityToolkit.Mvvm.ComponentModel;

namespace People.Core.Engine;

public enum VoicePhase
{
    Recording,
    Paused,
}

/// <summary>
/// One chat's voice note while it is recorded or paused (plan-09 D4b, UX-CHAT-116): what the record
/// bar shows. It lives in memory only, while People runs: leaving the chat pauses it, and it is there
/// again when the chat opens. UI thread; the microphone writes into <see cref="Writer"/> on its own.
/// </summary>
public sealed partial class VoiceDraft : ObservableObject, IDisposable
{
    /// <summary>The bars the bar draws: the last ones while recording, the whole note's when paused.</summary>
    public const int Bars = VoiceWave.Bars;

    /// <summary>The bars' width in epx, as the bubble's (VoiceWaveShape's 3 epx a bar).</summary>
    public const double BarsWidth = Bars * 3;

    internal VoiceDraft(long chat)
    {
        Chat = chat;
    }

    public long Chat { get; }

    internal VoiceNoteWriter Writer { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecording), nameof(IsPaused), nameof(CanResume), nameof(CanListen))]
    public partial VoicePhase Phase { get; internal set; }

    public bool IsRecording => Phase == VoicePhase.Recording;

    public bool IsPaused => Phase == VoicePhase.Paused;

    /// <summary>More can be recorded: paused, not yet sent once, and under an hour.</summary>
    public bool CanResume => IsPaused && !Writer.IsFinished && !Writer.IsFull;

    /// <summary>Paused with something to hear.</summary>
    public bool CanListen => IsPaused && Length > TimeSpan.Zero;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LengthText), nameof(HeardWidth), nameof(CanListen))]
    public partial TimeSpan Length { get; private set; }

    /// <summary>"0:07", as the bubble's length; while listening, where the player is.</summary>
    public string LengthText => MessageText.Duration((long)(IsListening || Heard > TimeSpan.Zero ? Heard : Length).TotalMilliseconds);

    /// <summary>The bars' heights in epx for <c>VoiceWaveShape</c>.</summary>
    [ObservableProperty]
    public partial double[] Heights { get; private set; } = [];

    /// <summary>The draft plays (listen, while paused).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LengthText))]
    public partial bool IsListening { get; internal set; }

    /// <summary>How far the draft played; zero when it isn't the player's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LengthText), nameof(HeardWidth))]
    public partial TimeSpan Heard { get; internal set; }

    /// <summary>The played part of the bars, in epx.</summary>
    public double HeardWidth => Length > TimeSpan.Zero ? Math.Min(1, Heard / Length) * BarsWidth : 0;

    /// <summary>Reads the writer again: the length, and the bars for the phase.</summary>
    internal void Refresh()
    {
        Length = Writer.Length;
        Heights = IsRecording ? Live(Writer.Levels(Math.Max(0, Writer.LevelCount - Bars))) : VoiceWave.Heights(Writer.Waveform());
        OnPropertyChanged(nameof(CanResume));
    }

    /// <summary>
    /// The newest levels at the right, as the phone's bar moves left while it records; each its own
    /// height, so a bar doesn't change as louder ones come.
    /// </summary>
    internal static double[] Live(byte[] levels)
    {
        var heights = new double[Bars];
        Array.Fill(heights, VoiceWave.LowestBar);
        var start = Bars - levels.Length;
        for (var i = 0; i < levels.Length; i++)
        {
            heights[start + i] = Math.Round(VoiceWave.LowestBar + (VoiceWave.HighestBar - VoiceWave.LowestBar) * levels[i] / 100, 1);
        }
        return heights;
    }

    public void Dispose() => Writer.Dispose();
}
