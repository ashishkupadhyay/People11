using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>
/// The new core without the DLL: a made-up store with revisions, read the way the Rust queries read
/// it (SEC-REL-03: no real data).
/// </summary>
internal sealed partial class FakeEngine : IEngineClient
{
    private readonly Dictionary<long, (ChatRow Row, long Rev)> _chats = [];
    private readonly List<(MergedChat Merged, long Rev)> _merged = [];
    private long _rev;

    public EngineStatus Status { get; private set; } = EngineStatus.Starting;

    public event EventHandler<EngineStatus>? StatusChanged;
    public event EventHandler<long>? RevisionChanged;

    /// <summary>Runs after a page was read and before it is returned: a change that comes meanwhile.</summary>
    public Action? AfterPageRead { get; set; }

    public int ChangeReads { get; private set; }

    /// <summary>The core has stopped (quitting): every read of changes fails with NotStarted, and is counted.</summary>
    public bool Stopped { get; set; }

    private void ThrowIfStopped()
    {
        if (Stopped) throw new EngineException(EngineError.NotStarted, "made up");
    }

    public long Rev { get { lock (_chats) return _rev; } }

    private long _historyWaiting;

    /// <summary>Pieces of history waiting, changed in a commit of its own that touches no chat.</summary>
    public void SetHistoryWaiting(long count)
    {
        long rev;
        lock (_chats)
        {
            rev = ++_rev;
            _historyWaiting = count;
        }
        RevisionChanged?.Invoke(this, rev);
    }

    /// <summary>Stores <paramref name="rows"/> in one commit and tells, like the core, when <paramref name="tell"/>.</summary>
    public void Put(bool tell, params ChatRow[] rows)
    {
        long rev;
        lock (_chats)
        {
            rev = ++_rev;
            foreach (var row in rows) _chats[row.Id] = (row, rev);
        }
        if (tell) RevisionChanged?.Invoke(this, rev);
    }

    public void Put(params ChatRow[] rows) => Put(false, rows);

    /// <summary><paramref name="gone"/> became part of <paramref name="into"/>.</summary>
    public void Merge(long gone, long into)
    {
        lock (_chats)
        {
            var rev = ++_rev;
            _chats.Remove(gone);
            _merged.Add((new MergedChat(gone, into), rev));
        }
    }

    public ChatRow Get(long id)
    {
        lock (_chats) return _chats[id].Row;
    }

    /// <summary>What the list should show, read from scratch.</summary>
    public IReadOnlyList<long> Truth(ChatFolder folder)
    {
        lock (_chats)
        {
            return _chats.Values.Select(c => c.Row).Where(r => r.Folder == folder)
                .OrderBy(r => r.Place).Select(r => r.Id).ToArray();
        }
    }

    public void Tell(EngineStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(this, status);
    }

    public Task<ChatPage> ReadChatsAsync(ChatFolder folder, ChatPlace? after, int count, CancellationToken ct = default)
    {
        ChatPage page;
        lock (_chats)
        {
            var rows = _chats.Values.Select(c => c.Row).Where(r => r.Folder == folder)
                .Where(r => after is not { } place || r.Place.CompareTo(place) > 0)
                .OrderBy(r => r.Place).Take(count).ToArray();
            page = new ChatPage(_rev, rows);
        }
        AfterPageRead?.Invoke();
        return Task.FromResult(page);
    }

    /// <summary>The chats <see cref="ReadChatAsync"/> was asked for.</summary>
    public List<long> ChatsAsked { get; } = [];

    public Task<ChatRow?> ReadChatAsync(long id, CancellationToken ct = default)
    {
        lock (_chats)
        {
            ChatsAsked.Add(id);
            return Task.FromResult(_chats.TryGetValue(id, out var chat) ? chat.Row : null);
        }
    }

    public Task<ChatChanges> ReadChangesAsync(long rev, CancellationToken ct = default)
    {
        lock (_chats)
        {
            ChangeReads++;
            ThrowIfStopped();
            var chats = _chats.Values.Where(c => c.Rev > rev).Select(c => c.Row).ToArray();
            var merged = _merged.Where(m => m.Rev > rev).Select(m => m.Merged).ToArray();
            return Task.FromResult(new ChatChanges(_rev, chats, merged, [], _historyWaiting));
        }
    }

    public Task<UnreadCounts> ReadUnreadAsync(CancellationToken ct = default)
    {
        lock (_chats)
        {
            var rows = _chats.Values.Select(c => c.Row).ToArray();
            var unread = rows.Where(r => r.Folder == ChatFolder.Chats && (r.Unread > 0 || r.MarkedUnread)).ToArray();
            var archived = rows.Where(r => r.Folder == ChatFolder.Archived).ToArray();
            return Task.FromResult(new UnreadCounts(unread.Length, unread.Sum(r => r.Unread), archived.Length, archived.Count(r => r.Unread > 0 || r.MarkedUnread)));
        }
    }

    /// <summary>The lifetime calls, in order: "start", "shut down", "forget".</summary>
    public List<string> Calls { get; } = [];

    /// <summary>Makes the next start fail with this error.</summary>
    public EngineError? FailNextStart { get; set; }

    public Task StartAsync(string folder, CancellationToken ct = default)
    {
        Calls.Add("start");
        if (FailNextStart is not { } error) return Task.CompletedTask;
        FailNextStart = null;
        return Task.FromException(new EngineException(error, "made up"));
    }

    public void ReconnectNow() { }

    /// <summary>What <see cref="NetworkChanged"/> was told, in order.</summary>
    public List<bool> Networks { get; } = [];

    public void NetworkChanged(bool hasNetwork) => Networks.Add(hasNetwork);

    public Task ShutDownAsync()
    {
        Calls.Add("shut down");
        return Task.CompletedTask;
    }

    public Task ForgetAsync(string folder)
    {
        Calls.Add("forget");
        return Task.CompletedTask;
    }

    /// <summary>A made-up chat with a person.</summary>
    public static ChatRow Chat(long id, long lastTsMs, ChatFolder folder = ChatFolder.Chats, long pinnedTsMs = 0, long unread = 0) =>
        new(id, ChatKind.Person, folder, pinnedTsMs, lastTsMs, null, null, null, unread, false, 0, 0, false,
            new PersonRow(id, $"49{id:D6}@s.whatsapp.net", $"Person {id}", true), null);
}
