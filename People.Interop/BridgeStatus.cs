namespace People.Interop;

/// <summary>
/// Status codes returned by the bridge's command exports and passed to the completion callback
/// (plan-02 stage 1). The values mirror the <c>WA_*</c> constants in <c>lib.rs</c>; keep the two
/// lists in step and bump the ABI version when they change.
/// </summary>
public enum BridgeStatus
{
    Ok = 0,
    InvalidArgument = 1,
    NoClient = 2,
    NotConnected = 3,
    Timeout = 4,
    /// <summary>The WhatsApp server or protocol layer returned an error.</summary>
    Remote = 5,
    Io = 6,
    NotFound = 7,
    RateLimited = 8,
    /// <summary>The client was destroyed or the app is shutting down before the command finished.</summary>
    Cancelled = 9,
    /// <summary>The bridge caught a panic while running the command. The details are in the log.</summary>
    Panic = 10,
    /// <summary>No completion callback was registered. <see cref="BridgeRequests"/> always registers one.</summary>
    NotRegistered = 11,
    /// <summary>Too many commands were in flight (SEC-FFI-06). Try again later.</summary>
    Busy = 12,
    /// <summary>The file is over WhatsApp's limit for the type it was sent as (UX-CHAT-33). Nothing was uploaded.</summary>
    TooLarge = 13,
    /// <summary>
    /// A media send that a later try can finish (plan-02 stage 2b, ABI 7): the upload lost its
    /// connection, or the message couldn't be written after the upload. Like <see cref="Timeout"/>,
    /// the message keeps the clock and goes again (ADR-P11).
    /// </summary>
    Network = 14,
    /// <summary>The new core's store can't be opened without linking again (plan-09 C1, ABI 11).</summary>
    KeyLost = 15,
    /// <summary>A newer People made the new core's store (ABI 11).</summary>
    TooNew = 16,
    /// <summary>
    /// A photo or video sent as it is whose structure can't be read, so where it was taken can't be
    /// taken out (ABI 20): the app sends a copy of it instead.
    /// </summary>
    Unclean = 17,

    /// <summary>C# only: the bridge's reply failed validation (SEC-FFI-02).</summary>
    InvalidResponse = 100,
}

/// <summary>The outcome of one bridge command.</summary>
/// <param name="Status">The bridge status.</param>
/// <param name="Payload">The UTF-8 payload copied out of the completion, or <see langword="null"/> when it was empty.</param>
public readonly record struct BridgeResult(BridgeStatus Status, string? Payload)
{
    public bool IsSuccess => Status == BridgeStatus.Ok;
}
