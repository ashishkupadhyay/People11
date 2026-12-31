using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// The chat list and the archived list of the new core, as far as the user has scrolled
/// (plan-09 stage C1). It reads a first page, reads on by keyset when asked (ARCH-DATA-09), and on
/// every new revision of the store reads only what changed: those rows are replaced and moved to
/// their place, and chats that were hidden or became part of another chat go.
/// </summary>
/// <remarks>
/// <para>Only rows that sort above the last row read are kept: a chat that moves below it comes
/// again with the next page, so paging never skips or repeats a chat while messages arrive.</para>
/// <para>Applying a change is idempotent (a row replaces the row with its ID), so reading changes
/// from an older revision than needed is always safe. That is how a page read at an older revision
/// than the list is made current.</para>
/// <para>Thread-safe. Its events are raised on a thread-pool thread, one at a time.</para>
/// </remarks>
public sealed class ChatListStore : IDisposable
{
    public const int PageSize = 50;

    private readonly IEngineClient _engine;
    private readonly ILogger<ChatListStore>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<ChatFolder, FolderRows> _folders = new()
    {
        [ChatFolder.Chats] = new(),
        [ChatFolder.Archived] = new(),
    };

    /// <summary>The revision the lists are current at; -1 before the first page.</summary>
    private long _rev = -1;
    /// <summary>The newest revision the core reported.</summary>
    private long _latestRev = -1;
    private int _pumping;
    private bool _disposed;

    public ChatListStore(IEngineClient engine, ILogger<ChatListStore>? logger = null)
    {
        _engine = engine;
        _logger = logger;
        _engine.RevisionChanged += OnRevisionChanged;
    }

    /// <summary>A folder's rows changed. Read them with <see cref="Rows"/>.</summary>
    public event EventHandler<ChatFolder>? Changed;

    /// <summary>The unread counts or the archive's size changed.</summary>
    public event EventHandler<UnreadCounts>? UnreadChanged;

    /// <summary><see cref="HistoryWaiting"/> changed.</summary>
    public event EventHandler<long>? HistoryWaitingChanged;

    public UnreadCounts Unread { get; private set; } = UnreadCounts.None;

    /// <summary>Pieces of history from the phone that aren't stored yet, at the last change read.</summary>
    public long HistoryWaiting { get; private set; }

    /// <summary>The rows read so far, in their order. A copy: it doesn't change.</summary>
    public IReadOnlyList<ChatRow> Rows(ChatFolder folder)
    {
        lock (_folders) return _folders[folder].Rows.ToArray();
    }

    /// <summary>True when more rows can be read with <see cref="LoadMoreAsync"/>.</summary>
    public bool HasMore(ChatFolder folder)
    {
        lock (_folders) return !_folders[folder].Complete;
    }

    public bool IsLoaded(ChatFolder folder)
    {
        lock (_folders) return _folders[folder].Loaded;
    }

    /// <summary>Reads the first page of <paramref name="folder"/>, once. The unread counts come with the first one.</summary>
    public async Task LoadAsync(ChatFolder folder, CancellationToken ct = default)
    {
        if (IsLoaded(folder)) return;
        await ReadPageAsync(folder, first: true, ct).ConfigureAwait(false);
    }

    /// <summary>Reads the next page of <paramref name="folder"/>, if there is one.</summary>
    public async Task LoadMoreAsync(ChatFolder folder, CancellationToken ct = default)
    {
        if (!IsLoaded(folder) || !HasMore(folder)) return;
        await ReadPageAsync(folder, first: false, ct).ConfigureAwait(false);
    }

    /// <summary>Reads what changed since the lists were read, until they are current.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_rev < 0) return;
            await CatchUpAsync(_rev, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Forgets every row, for a new link.</summary>
    public void Clear()
    {
        lock (_folders)
        {
            foreach (var rows in _folders.Values) rows.Reset();
            _rev = -1;
            _latestRev = -1;
        }
        Unread = UnreadCounts.None;
        Changed?.Invoke(this, ChatFolder.Chats);
        Changed?.Invoke(this, ChatFolder.Archived);
        UnreadChanged?.Invoke(this, Unread);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.RevisionChanged -= OnRevisionChanged;
    }

    private async Task ReadPageAsync(ChatFolder folder, bool first, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ChatPlace? after;
            lock (_folders)
            {
                var rows = _folders[folder];
                if (first ? rows.Loaded : rows.Complete) return;
                after = first || rows.Rows.Count == 0 ? null : rows.Rows[^1].Place;
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var page = await _engine.ReadChatsAsync(folder, after, PageSize, ct).ConfigureAwait(false);
            Diagnostics.PerfLog.Stage("engine-chat-page", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, page.Chats.Count);

            long since;
            lock (_folders)
            {
                var rows = _folders[folder];
                rows.Loaded = true;
                foreach (var row in page.Chats)
                {
                    // Pages are read by place, so a chat can come again after it moved down.
                    RemoveEverywhere(row.Id);
                    if (row.Folder == folder) rows.Rows.Add(row);
                }
                rows.Rows.Sort(ByPlace);
                rows.Complete = page.Chats.Count < PageSize;
                since = _rev < 0 ? page.Rev : Math.Min(_rev, page.Rev);
                _rev = Math.Max(_rev, page.Rev);
            }

            Changed?.Invoke(this, folder);
            // A page read at an older revision than the list is brought up to date the same way.
            await CatchUpAsync(since, ct).ConfigureAwait(false);
            if (first) await ReadUnreadAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Applies the changes after <paramref name="since"/>, and again while the core reports newer ones. Holds the gate.</summary>
    private async Task CatchUpAsync(long since, CancellationToken ct)
    {
        while (true)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var changes = await _engine.ReadChangesAsync(since, ct).ConfigureAwait(false);
            Diagnostics.PerfLog.Stage("engine-chat-changes", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, changes.Chats.Count);

            var touched = Apply(changes);
            var historyChanged = HistoryWaiting != changes.HistoryWaiting;
            HistoryWaiting = changes.HistoryWaiting;
            foreach (var folder in touched) Changed?.Invoke(this, folder);
            // The last piece of history often holds only old chats below the rows read: the line
            // that says history is coming must still go (C1 retest, 2026-12-21: it stayed for half
            // an hour). The counts follow every chat that changed, read or not: the archive's chats
            // are counted before it is opened.
            if (historyChanged) HistoryWaitingChanged?.Invoke(this, HistoryWaiting);
            if (changes.Chats.Count > 0 || changes.Merged.Count > 0) await ReadUnreadAsync(ct).ConfigureAwait(false);

            lock (_folders)
            {
                if (_latestRev <= _rev) return;
                since = _rev;
            }
        }
    }

    private async Task ReadUnreadAsync(CancellationToken ct)
    {
        var unread = await _engine.ReadUnreadAsync(ct).ConfigureAwait(false);
        if (unread == Unread) return;
        Unread = unread;
        UnreadChanged?.Invoke(this, unread);
    }

    /// <summary>Applies one set of changes and returns the folders whose rows changed.</summary>
    private HashSet<ChatFolder> Apply(ChatChanges changes)
    {
        var touched = new HashSet<ChatFolder>();
        lock (_folders)
        {
            _rev = Math.Max(_rev, changes.Rev);
            foreach (var merged in changes.Merged)
            {
                touched.UnionWith(RemoveEverywhere(merged.Gone));
            }

            foreach (var row in changes.Chats)
            {
                touched.UnionWith(RemoveEverywhere(row.Id));
                if (!_folders.TryGetValue(row.Folder, out var rows) || !rows.Loaded) continue;

                // Below the last row read, it comes with the next page instead.
                if (!rows.Complete && rows.Rows.Count > 0 && row.Place.CompareTo(rows.Rows[^1].Place) > 0) continue;

                var at = rows.Rows.BinarySearch(row, ByPlace);
                rows.Rows.Insert(at < 0 ? ~at : at, row);
                touched.Add(row.Folder);
            }
        }

        // Names of people in previews change with the chat's own row: the store reports those chats too.
        return touched;
    }

    /// <summary>Removes the chat from every list. Returns the folders it was in. Holds the lock.</summary>
    private List<ChatFolder> RemoveEverywhere(long id)
    {
        var from = new List<ChatFolder>(1);
        foreach (var (folder, rows) in _folders)
        {
            if (rows.Rows.RemoveAll(row => row.Id == id) > 0) from.Add(folder);
        }
        return from;
    }

    private void OnRevisionChanged(object? sender, long rev)
    {
        lock (_folders)
        {
            if (rev <= _latestRev) return;
            _latestRev = rev;
            if (_rev < 0 || rev <= _rev) return;
        }

        if (Interlocked.Exchange(ref _pumping, 1) == 1) return;
        _ = Task.Run(PumpAsync);
    }

    private async Task PumpAsync()
    {
        var failed = false;
        try
        {
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (EngineException ex)
        {
            failed = true;
            _logger?.LogWarning("Reading the chat list's changes failed: {Error}", ex.Error);
        }
        catch (Exception ex)
        {
            failed = true;
            _logger?.LogError(ex, "Reading the chat list's changes failed.");
        }
        finally
        {
            Volatile.Write(ref _pumping, 0);
            // A revision that came while the gate was held, after the last read. Not after a failed
            // read: the next revision tries again (d16: while quitting, the stopped core's NotStarted
            // was read 9742 times in 1.3 s).
            bool again;
            lock (_folders) again = !failed && _rev >= 0 && _latestRev > _rev && !_disposed;
            if (again && Interlocked.Exchange(ref _pumping, 1) == 0) _ = Task.Run(PumpAsync);
        }
    }

    private static readonly Comparer<ChatRow> ByPlace = Comparer<ChatRow>.Create((a, b) => a.Place.CompareTo(b.Place));

    private sealed class FolderRows
    {
        public List<ChatRow> Rows { get; } = [];
        public bool Loaded { get; set; }
        public bool Complete { get; set; }

        public void Reset()
        {
            Rows.Clear();
            Loaded = false;
            Complete = false;
        }
    }
}
