namespace People.Core.Engine;

/// <summary>
/// Whether Windows has a network, and when that changes (C3a retest: with Wi-Fi off a download kept
/// trying for minutes, until the connection's own pings gave up).
/// </summary>
/// <remarks>
/// Windows' word is a hint (Microsoft Learn, <c>ConnectionProfile</c>): apps should still try whenever
/// any network is there. So only "no network at all" counts as offline; a network without internet
/// access is a network, and the core checks the connection itself.
/// </remarks>
public interface INetworkWatch
{
    /// <summary>False only while Windows has no network at all.</summary>
    bool HasNetwork { get; }

    /// <summary>
    /// The network changed: false at once when the last one went, true (after a short pause that
    /// merges a burst of changes) when one came or another one took its place. Raised on a
    /// thread-pool thread.
    /// </summary>
    event EventHandler<bool>? Changed;
}
