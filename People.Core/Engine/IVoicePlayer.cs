namespace People.Core.Engine;

/// <summary>
/// The one player of voice notes and audio files in bubbles (plan-09 C3b, F-MED-03, PERF-IMG-03): one
/// plays at a time, and it stops when the chat closes. <see cref="Changed"/> comes on the UI thread,
/// at most about ten times a second while playing.
/// </summary>
public interface IVoicePlayer
{
    /// <summary>The message playing or paused; null when stopped.</summary>
    long? Current { get; }

    bool IsPlaying { get; }

    TimeSpan Position { get; }

    /// <summary>The file's length once it is open; zero before.</summary>
    TimeSpan Duration { get; }

    /// <summary>1, 1.5 or 2, for every note, as on the phone.</summary>
    double Speed { get; set; }

    event EventHandler? Changed;

    /// <summary>The message whose note played to its end, on the UI thread, after <see cref="Changed"/>.</summary>
    event EventHandler<long>? Ended;

    /// <summary>Plays <paramref name="path"/> from <paramref name="from"/>; another note stops.</summary>
    void Play(long message, string path, TimeSpan from);

    /// <summary>
    /// Plays a voice note held in memory (a draft being recorded, D4b) from <paramref name="from"/>,
    /// at 1× whatever <see cref="Speed"/> is; nothing of it is written to disk.
    /// </summary>
    void Play(long message, byte[] ogg, TimeSpan from);

    /// <summary>
    /// The pointer or focus is on a note's play button: Windows opens it now, which takes about 370 ms,
    /// so the click starts it at once. Nothing happens while a note is the player's (C3b retest).
    /// </summary>
    void Prepare(long message, string path);

    void Pause();

    /// <summary>Goes on with <see cref="Current"/> after a pause.</summary>
    void Resume();

    void Seek(TimeSpan to);

    void Stop();
}

/// <summary>
/// Which note plays next when one ends (UX-CHAT-106, D2 test), as on Android: the very next message,
/// past day and unread lines, when it is a voice note from the same sender. Anything else between them,
/// a text, a notice, another sender's message, ends the run. It plays at the speed the player has.
/// </summary>
public static class VoiceQueue
{
    /// <summary>The index in <paramref name="rows"/> of the note after the one at <paramref name="ended"/>; -1 for none. A null row is a day or unread line.</summary>
    public static int Next(IReadOnlyList<MessageRow?> rows, int ended)
    {
        if (ended < 0 || ended >= rows.Count || rows[ended] is not { } played) return -1;
        for (var i = ended + 1; i < rows.Count; i++)
        {
            if (rows[i] is not { } row) continue;
            return row is { Kind: MessageKind.Voice, Revoked: false } && row.Sender.Id == played.Sender.Id ? i : -1;
        }
        return -1;
    }
}

/// <summary>A voice note's waveform and speeds, as plain numbers for the bubble (C3b).</summary>
public static class VoiceWave
{
    /// <summary>The bubble draws this many bars, as the phone does.</summary>
    public const int Bars = 64;

    public const double LowestBar = 3;
    public const double HighestBar = 24;

    /// <summary>
    /// Bar heights in epx from the message's values (0 to 100, one byte each; louder notes reach the
    /// top). Fewer or more values are spread over <see cref="Bars"/>; none gives a quiet flat line.
    /// </summary>
    public static double[] Heights(byte[]? values) => Heights(values, Bars);

    /// <summary><see cref="Heights(byte[])"/> over <paramref name="bars"/> bars: the record bar's, as wide as it is.</summary>
    public static double[] Heights(byte[]? values, int bars)
    {
        var heights = new double[bars];
        if (values is not { Length: > 0 })
        {
            Array.Fill(heights, LowestBar);
            return heights;
        }
        var loudest = Math.Max((int)values.Max(), 1);
        for (var i = 0; i < bars; i++)
        {
            var value = values[(int)((long)i * values.Length / bars)];
            heights[i] = Math.Round(LowestBar + (HighestBar - LowestBar) * value / loudest, 1);
        }
        return heights;
    }

    /// <summary>The next speed: 1, 1.5, 2, then 1 again.</summary>
    public static double NextSpeed(double speed) => speed switch
    {
        < 1.25 => 1.5,
        < 1.75 => 2,
        _ => 1,
    };

    /// <summary>"1×", "1.5×" or "2×", with <paramref name="format"/> from <c>.resw</c> (UX-LOC-01).</summary>
    public static string SpeedLabel(double speed, string format) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, format, speed.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture));
}
