namespace People.Core.Engine;

/// <summary>
/// The new WhatsApp core (plan-09), one account. <c>People.Interop.Engine.EngineClient</c> runs it in
/// the bridge DLL; the tests use a fake, so nothing above this interface needs the DLL.
/// </summary>
/// <remarks>Events are raised on a thread-pool thread, never on the UI thread or a bridge thread.</remarks>
public interface IEngineClient
{
    /// <summary>The newest connection state.</summary>
    EngineStatus Status { get; }

    event EventHandler<EngineStatus>? StatusChanged;

    /// <summary>The store has something newer than this revision.</summary>
    event EventHandler<long>? RevisionChanged;

    /// <summary>
    /// Opens the account in <paramref name="folder"/>, or makes a new one, and connects. Throws
    /// <see cref="EngineException"/>: <see cref="EngineError.KeyLost"/> means the folder has to be
    /// forgotten and the PC linked again.
    /// </summary>
    Task StartAsync(string folder, CancellationToken ct = default);

    /// <summary>A page of chats in <paramref name="folder"/>, after <paramref name="after"/> or from the top.</summary>
    Task<ChatPage> ReadChatsAsync(ChatFolder folder, ChatPlace? after, int count, CancellationToken ct = default);

    /// <summary>Everything that changed after <paramref name="rev"/>.</summary>
    Task<ChatChanges> ReadChangesAsync(long rev, CancellationToken ct = default);

    Task<UnreadCounts> ReadUnreadAsync(CancellationToken ct = default);

    /// <summary>Tries to connect now: the network is back, or the PC woke up.</summary>
    void ReconnectNow();

    /// <summary>Disconnects, stores what has come and closes the files. Also when nothing runs.</summary>
    Task ShutDownAsync();

    /// <summary>Deletes the account's files in <paramref name="folder"/> after the phone removed this device. Only after <see cref="ShutDownAsync"/>.</summary>
    Task ForgetAsync(string folder);
}

public enum EngineError
{
    /// <summary>The core isn't started, or was shut down.</summary>
    NotStarted,
    /// <summary>It is starting or stopping: try again.</summary>
    Busy,
    /// <summary>The store's key is gone or the store is damaged: link again (SEC-DATA-04).</summary>
    KeyLost,
    /// <summary>A newer People made the store.</summary>
    TooNew,
    /// <summary>A file couldn't be read or written.</summary>
    Io,
    /// <summary>The bridge's answer failed its checks (SEC-FFI-02).</summary>
    InvalidResponse,
    /// <summary>The bridge isn't there or speaks another version (ARCH-FFI-13).</summary>
    BridgeMissing,
    Other,
}

/// <summary>A call to the new core failed. Its message holds no names or content (SEC-LOG-01).</summary>
public sealed class EngineException(EngineError error, string? detail = null)
    : Exception(detail is null ? $"The new core failed: {error}." : $"The new core failed: {error} ({detail}).")
{
    public EngineError Error { get; } = error;
}
