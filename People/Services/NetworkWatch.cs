using People.Core.Engine;
using Windows.Networking.Connectivity;

namespace People.Services;

/// <summary>
/// Windows' network for the new core (C3a retest), from <see cref="NetworkInformation"/>: "no network"
/// when Windows has no internet connection profile or it has no connectivity at all. A network with
/// local access only still counts, as Microsoft Learn advises (<c>ConnectionProfile</c> remarks).
/// </summary>
public sealed partial class NetworkWatch : INetworkWatch, IDisposable
{
    /// <summary>Merges a burst of changes (Windows raises several while a network comes up).</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Timer _settled;
    private bool _hasNetwork;

    public NetworkWatch()
    {
        _hasNetwork = Read();
        _settled = new Timer(_ => Settled());
        NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
    }

    public bool HasNetwork
    {
        get { lock (_lock) return _hasNetwork; }
    }

    public event EventHandler<bool>? Changed;

    public void Dispose()
    {
        NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
        _settled.Dispose();
    }

    private void OnNetworkStatusChanged(object sender)
    {
        // Windows' own thread: kept short. The loss of the last network goes on at once, so that a
        // download ends within a second; anything else waits for the burst to end.
        var hasNetwork = Read();
        bool lost;
        lock (_lock)
        {
            lost = _hasNetwork && !hasNetwork;
            _hasNetwork = hasNetwork;
        }
        if (lost)
        {
            _settled.Change(Timeout.Infinite, Timeout.Infinite);
            ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(this, false));
        }
        else if (hasNetwork)
        {
            _settled.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Settled()
    {
        if (HasNetwork) Changed?.Invoke(this, true);
    }

    private static bool Read()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            return profile is not null && profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Unknown: the core tries, as it would without this watch.
            return true;
        }
    }
}
