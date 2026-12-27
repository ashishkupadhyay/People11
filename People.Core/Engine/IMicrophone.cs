namespace People.Core.Engine;

/// <summary>Where the microphone's samples go: mono, -1 to 1, at the microphone's rate, on its own thread.</summary>
public interface IAudioSink
{
    void Write(ReadOnlySpan<float> samples, int rate);
}

/// <summary>Whether the microphone started (UX-CHAT-116).</summary>
public enum MicrophoneStart
{
    Started,
    /// <summary>The user or the system turned it off for People in Windows' privacy settings, or said No.</summary>
    Denied,
    NoMicrophone,
    Failed,
}

/// <summary>
/// The PC's microphone for voice notes (plan-09 D4b, F-MED-04). Windows asks the user the first time
/// <see cref="StartAsync"/> runs, never before (SEC-PRIV): People holds the microphone only while it
/// records, so Windows' microphone mark shows only then. Started and stopped on the UI thread.
/// </summary>
public interface IMicrophone
{
    /// <summary>Starts sending samples to <paramref name="sink"/>; a second start while one runs changes the sink.</summary>
    Task<MicrophoneStart> StartAsync(IAudioSink sink);

    /// <summary>Lets the microphone go; no samples come after the returned task.</summary>
    Task StopAsync();
}
