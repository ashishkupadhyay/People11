namespace People.Core.Helpers;

/// <summary>
/// IDs of the messages the user deleted for themselves during this run, on this PC or on another
/// of their devices (F-SYNC-07). The one record of it: the provider, the repositories and the view
/// models share it, so a copy that was already on its way (a bridge read, a chat preview, a
/// finished download, a late ack) neither stores nor shows the message again. Kept in memory only:
/// after a restart the message is gone from both stores. Thread-safe.
/// </summary>
public sealed class DeletedMessages
{
    /// <summary>The oldest IDs go first; a first sync can bring thousands.</summary>
    internal const int Capacity = 4096;

    private readonly Lock _lock = new();
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public void Add(string? messageId)
    {
        if (string.IsNullOrEmpty(messageId)) return;
        lock (_lock)
        {
            if (!_ids.Add(messageId)) return;
            _order.Enqueue(messageId);
            if (_order.Count > Capacity) _ids.Remove(_order.Dequeue());
        }
    }

    public bool Contains(string? messageId)
    {
        if (string.IsNullOrEmpty(messageId)) return false;
        lock (_lock) return _ids.Contains(messageId);
    }

    /// <summary>Forgets every message, for sign-out.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _ids.Clear();
            _order.Clear();
        }
    }
}
