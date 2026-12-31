using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>What happened to an open chat's rows.</summary>
public enum ConversationChangeKind
{
    /// <summary>The first page is there.</summary>
    Opened,
    /// <summary>Older messages came above the others.</summary>
    Older,
    /// <summary>Messages came, changed or went while it was open.</summary>
    Live,
    /// <summary>The chat became part of another one: open <see cref="ConversationStore.MovedTo"/>.</summary>
    Moved,
    /// <summary>There is no such chat.</summary>
    Missing,
}

/// <summary>How a jump to a message went (<see cref="ConversationStore.LoadBackToAsync"/>).</summary>
public enum JumpResult
{
    /// <summary>The message is in the rows.</summary>
    Here,
    /// <summary>This PC doesn't have it: deleted, or older than what came here.</summary>
    NotHere,
    /// <summary>More than <see cref="ConversationStore.MostRowsToJump"/> messages back.</summary>
    TooFar,
}

/// <param name="NewAtEnd">Messages of others that came after the newest one shown before.</param>
public sealed record ConversationChange(ConversationChangeKind Kind, int NewAtEnd = 0);

/// <summary>
/// One open chat of the new core (plan-09 stage C2): a window of its messages, from the oldest one
/// read to the newest. It reads the newest page when it opens, older pages by keyset when asked
/// (ARCH-DATA-09, UX-CHAT-11), and on a new revision of the store only what changed from the
/// window's first message on. Rows are replaced by ID, so applying changes twice does no harm.
/// </summary>
/// <remarks>
/// <para>Only an active store follows the revisions; an inactive one catches up when it becomes
/// active again. The app keeps the last few chats this way (PERF-MEM-01).</para>
/// <para>Thread-safe. Its events are raised on a thread-pool thread, one at a time.</para>
/// </remarks>
public sealed class ConversationStore : IDisposable
{
    public const int PageSize = 40;
    /// <summary>The most one read may ask for (<c>MAX_PAGE</c> in the bridge).</summary>
    private const int MaxRead = 500;

    private readonly IEngineClient _engine;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly List<MessageRow> _rows = [];

    private long _rev = -1;
    private long _latestRev = -1;
    private int _pumping;
    private bool _active;
    private bool _disposed;
    private MessagePlace _markedUpTo;

    public ConversationStore(IEngineClient engine, long chat, ILogger? logger = null)
    {
        _engine = engine;
        _logger = logger;
        Chat = chat;
        _engine.RevisionChanged += OnRevisionChanged;
    }

    public event EventHandler<ConversationChange>? Changed;

    public long Chat { get; }

    public bool IsOpen { get; private set; }

    /// <summary>Read up to here when it opened. The unread line stays there while the chat is open.</summary>
    public MessagePlace ReadAtOpen { get; private set; }

    public long UnreadAtOpen { get; private set; }

    /// <summary>Marked unread when it opened, on the phone or here.</summary>
    public bool MarkedAtOpen { get; private set; }

    public IReadOnlyList<PersonRow> Members { get; private set; } = [];

    /// <summary>The text left in the chat's message box, as the core had it at the last open (D1).</summary>
    public string? Draft { get; private set; }

    /// <summary>The message the draft's reply bar answers, as the core had it at the last open (D2).</summary>
    public MessageRow? DraftQuoted { get; private set; }

    public bool HasOlder { get; private set; }

    /// <summary>The user is an admin of the group, as it opened (D2b).</summary>
    public bool Admin { get; private set; }

    /// <summary>The user may pin here, as it opened (D2b).</summary>
    public bool CanPin { get; private set; }

    /// <summary>How long WhatsApp offers Edit, in seconds, as the core had it when the chat opened.</summary>
    public long EditLimitS { get; private set; } = 900;

    private IReadOnlyList<PinnedRow> _pins = [];

    /// <summary>The chat's pinned messages, the newest pin first; they follow the revisions (D2b).</summary>
    public IReadOnlyList<PinnedRow> Pins
    {
        get { lock (_lock) return _pins; }
    }

    public long? MovedTo { get; private set; }

    /// <summary>The rows, oldest first. A copy: it doesn't change.</summary>
    public IReadOnlyList<MessageRow> Rows()
    {
        lock (_lock) return _rows.ToArray();
    }

    /// <summary>
    /// Reads the newest page. Again on a chat kept open, it reads where the chat is read now and
    /// who is in it, then what changed meanwhile.
    /// </summary>
    public async Task OpenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var reopening = IsOpen;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            // A chat kept open reads only where it is read now and who is in it; its rows catch up below.
            var opening = await _engine.OpenChatAsync(Chat, reopening ? 1 : PageSize, ct).ConfigureAwait(false);
            Diagnostics.PerfLog.Stage("engine-chat-open", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, opening?.Messages.Count ?? 0);
            if (opening is null)
            {
                Changed?.Invoke(this, new(ConversationChangeKind.Missing));
                return;
            }
            if (opening.MovedTo is { } into)
            {
                MovedTo = into;
                Changed?.Invoke(this, new(ConversationChangeKind.Moved));
                return;
            }

            long since;
            lock (_lock)
            {
                if (!reopening)
                {
                    _rows.Clear();
                    _rows.AddRange(opening.Messages);
                    _rev = Math.Max(_rev, opening.Rev);
                    HasOlder = opening.More;
                    IsOpen = true;
                }
                since = _rev;
            }
            ReadAtOpen = opening.Read;
            UnreadAtOpen = opening.Unread;
            MarkedAtOpen = opening.MarkedUnread;
            if (opening.MarkedUnread)
            {
                // Opened again after the phone marked it unread: this open reads it. While it stays
                // open, a mark from the phone stands until something new is read (C4).
                lock (_lock) _markedUpTo = default;
            }
            Members = opening.Members;
            Draft = opening.Draft;
            DraftQuoted = opening.DraftQuoted;
            Admin = opening.Admin;
            CanPin = opening.CanPin;
            EditLimitS = opening.EditLimitS;
            lock (_lock) _pins = opening.Pins ?? [];
            Changed?.Invoke(this, new(ConversationChangeKind.Opened));
            await CatchUpAsync(since, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads the page above the oldest row, if there is one.</summary>
    public async Task LoadOlderAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            MessagePlace first;
            lock (_lock)
            {
                if (!IsOpen || !HasOlder || _rows.Count == 0) return;
                first = _rows[0].Place;
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var page = await _engine.ReadMessagesAsync(Chat, MessagePart.Before, first, PageSize, ct).ConfigureAwait(false);
            Diagnostics.PerfLog.Stage("engine-message-page", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, page.Messages.Count);

            long since;
            lock (_lock)
            {
                var ids = _rows.Select(row => row.Id).ToHashSet();
                _rows.InsertRange(0, page.Messages.Where(row => !ids.Contains(row.Id)));
                HasOlder = page.More;
                // The older rows are current at the page's revision, the others at the store's.
                since = Math.Min(_rev, page.Rev);
                _rev = Math.Max(_rev, page.Rev);
            }
            Changed?.Invoke(this, new(ConversationChangeKind.Older));
            await CatchUpAsync(since, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// "Get older messages from your phone" (E3): asks the phone through the core, and reads the page above
    /// the oldest row once new ones came. Doesn't hold the gate while the phone answers (up to 10 s).
    /// </summary>
    public async Task<OlderAnswer> RequestOlderAsync(CancellationToken ct = default)
    {
        var answer = await _engine.RequestOlderAsync(Chat, ct).ConfigureAwait(false);
        if (answer is { Kind: OlderFromPhone.Got, Added: > 0 })
        {
            lock (_lock) HasOlder = true;
            await LoadOlderAsync(ct).ConfigureAwait(false);
        }
        return answer;
    }

    /// <summary>The most rows a jump reads above the window at once: a few MB of rows and bubbles.</summary>
    public const int MostRowsToJump = 5000;

    /// <summary>
    /// Makes the window reach back to <paramref name="target"/> in one go, with a page above it, so that
    /// a jump to a pinned or quoted message lands there at once instead of page after page (D2b test).
    /// The window stays whole from there to the newest. Returns whether the message is in the rows now:
    /// false when the store doesn't have it (deleted, or never on this PC) or it is further back than
    /// <see cref="MostRowsToJump"/>.
    /// </summary>
    public async Task<JumpResult> LoadBackToAsync(MessagePlace target, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            MessagePlace first;
            lock (_lock)
            {
                if (!IsOpen) return JumpResult.NotHere;
                if (_rows.Any(row => row.Id == target.Id)) return JumpResult.Here;
                if (_rows.Count == 0 || target >= _rows[0].Place || !HasOlder) return JumpResult.NotHere;
                first = _rows[0].Place;
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            // The target and what follows it up to the window's first row, in reads of the most there is.
            var between = new List<MessageRow>();
            var place = target;
            long rev = long.MaxValue;
            var reached = false;
            while (!reached)
            {
                var page = await _engine.ReadMessagesAsync(Chat, MessagePart.From, place, MaxRead, ct).ConfigureAwait(false);
                rev = Math.Min(rev, page.Rev);
                var fresh = between.Count == 0 ? page.Messages : page.Messages.Skip(1);
                foreach (var row in fresh)
                {
                    if (row.Place >= first)
                    {
                        reached = true;
                        break;
                    }
                    between.Add(row);
                }
                if (between.Count == 0 || between[0].Id != target.Id) return JumpResult.NotHere;
                if (between.Count > MostRowsToJump) return JumpResult.TooFar;
                if (!page.More || page.Messages.Count == 0) break;
                place = page.Messages[^1].Place;
            }
            // A page above it, so that it doesn't sit at the very top with older ones loading over it.
            var above = await _engine.ReadMessagesAsync(Chat, MessagePart.Before, target, PageSize, ct).ConfigureAwait(false);
            rev = Math.Min(rev, above.Rev);
            Diagnostics.PerfLog.Stage("engine-message-jump", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, between.Count + above.Messages.Count);

            long since;
            lock (_lock)
            {
                // The window may have moved meanwhile: only rows above its first one go in.
                var top = _rows.Count > 0 ? _rows[0].Place : first;
                var ids = _rows.Select(row => row.Id).ToHashSet();
                _rows.InsertRange(0, above.Messages.Concat(between).Where(row => row.Place < top && !ids.Contains(row.Id)));
                HasOlder = above.More;
                since = Math.Min(_rev, rev);
                _rev = Math.Max(_rev, rev);
            }
            Changed?.Invoke(this, new(ConversationChangeKind.Older));
            await CatchUpAsync(since, ct).ConfigureAwait(false);
            return JumpResult.Here;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Follows the store's revisions while true; catches up when it becomes true.</summary>
    public void SetActive(bool active)
    {
        bool catchUp;
        lock (_lock)
        {
            _active = active;
            catchUp = active && IsOpen && _latestRev > _rev;
        }
        if (catchUp) StartPump();
    }

    /// <summary>Reads what changed since the rows were read, until they are current.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsOpen) return;
            long since;
            lock (_lock) since = _rev;
            await CatchUpAsync(since, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The user saw the newest message while the window was active (UX-CHAT-13): the chat is read up
    /// to it, here and on the phone. False when there was nothing new to mark.
    /// </summary>
    public async Task<bool> MarkReadAsync(CancellationToken ct = default)
    {
        MessagePlace newest;
        lock (_lock)
        {
            if (!IsOpen || _rows.Count == 0) return false;
            newest = _rows[^1].Place;
            if (newest <= _markedUpTo || newest <= ReadAtOpen && UnreadAtOpen == 0 && !MarkedAtOpen) return false;
            _markedUpTo = newest;
        }
        return await _engine.MarkReadAsync(Chat, newest, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.RevisionChanged -= OnRevisionChanged;
    }

    /// <summary>Applies the changes after <paramref name="since"/>, and again while newer ones came. Holds the gate.</summary>
    private async Task CatchUpAsync(long since, CancellationToken ct)
    {
        while (true)
        {
            MessagePlace from;
            lock (_lock) from = _rows.Count > 0 ? _rows[0].Place : MessagePlace.Start;

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var changes = await _engine.ReadMessageChangesAsync(Chat, from, since, ct).ConfigureAwait(false);
            Diagnostics.PerfLog.Stage("engine-message-changes", (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, changes.Messages.Count);

            if (changes.MovedTo is { } into)
            {
                MovedTo = into;
                Changed?.Invoke(this, new(ConversationChangeKind.Moved));
                return;
            }

            var (changed, newAtEnd, readAgain) = Apply(changes);
            if (readAgain) await ReadWindowAgainAsync(from, ct).ConfigureAwait(false);
            if (changed || readAgain) Changed?.Invoke(this, new(ConversationChangeKind.Live, newAtEnd));

            lock (_lock)
            {
                if (_latestRev <= _rev || !_active) return;
                since = _rev;
            }
        }
    }

    /// <summary>Returns whether rows changed, how many new ones of others came at the end, and whether the window has to be read again.</summary>
    private (bool Changed, int NewAtEnd, bool ReadAgain) Apply(MessageChanges changes)
    {
        lock (_lock)
        {
            _rev = Math.Max(_rev, changes.Rev);
            var newest = _rows.Count > 0 ? _rows[^1].Place : MessagePlace.Start;
            int newAtEnd = 0;
            // The pins come whole with each read of changes: a new pin, an unpin, or a pin that ended.
            var pins = changes.Pins ?? _pins;
            bool changed = pins.Count != _pins.Count || pins.Where((pin, at) => !pin.SameAs(_pins[at])).Any();
            _pins = pins;

            if (changes.Gone.Count > 0)
            {
                var gone = changes.Gone.ToHashSet();
                changed |= _rows.RemoveAll(row => gone.Contains(row.Id)) > 0;
            }

            foreach (var row in changes.Messages)
            {
                // A row whose time changed (it came after a change to it) moves.
                var at = _rows.FindIndex(shown => shown.Id == row.Id);
                if (at >= 0)
                {
                    if (_rows[at].SameAs(row)) continue;
                    _rows.RemoveAt(at);
                }
                else if (row.Place > newest && !row.IsMine)
                {
                    newAtEnd++;
                }
                var place = _rows.BinarySearch(row, ByPlace);
                _rows.Insert(place < 0 ? ~place : place, row);
                changed = true;
            }

            // Rows that went without a trace (a cleared chat, two copies that became one), or that
            // show a person with a new name: the window is read again.
            var people = changes.People.ToHashSet();
            var readAgain = _rows.Count != changes.Count || people.Count > 0 && _rows.Any(row => Shows(row, people));
            return (changed, newAtEnd, readAgain);
        }
    }

    private async Task ReadWindowAgainAsync(MessagePlace from, CancellationToken ct)
    {
        var rows = new List<MessageRow>();
        var place = from;
        long rev = -1;
        while (true)
        {
            var page = await _engine.ReadMessagesAsync(Chat, MessagePart.From, place, MaxRead, ct).ConfigureAwait(false);
            rev = rev < 0 ? page.Rev : Math.Min(rev, page.Rev);
            // From a place on includes that place: the next page starts with the last row again.
            rows.AddRange(rows.Count == 0 ? page.Messages : page.Messages.Skip(1));
            if (!page.More || page.Messages.Count == 0) break;
            place = page.Messages[^1].Place;
        }

        lock (_lock)
        {
            _rows.Clear();
            _rows.AddRange(rows);
            // What changed while the pages were read comes with the next changes.
            _rev = Math.Min(_rev, rev);
        }
    }

    private static bool Shows(MessageRow row, HashSet<long> people) =>
        people.Contains(row.Sender.Id)
        || row.Quote?.Sender is { } quoted && people.Contains(quoted.Id)
        || row.Reactions.Any(reaction => people.Contains(reaction.Sender.Id))
        || row.Named?.Any(person => person is not null && people.Contains(person.Id)) == true;

    private void OnRevisionChanged(object? sender, long rev)
    {
        lock (_lock)
        {
            if (rev <= _latestRev) return;
            _latestRev = rev;
            if (!_active || !IsOpen || rev <= _rev) return;
        }
        StartPump();
    }

    private void StartPump()
    {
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
            _logger?.LogWarning("Reading an open chat's changes failed: {Error}", ex.Error);
        }
        catch (Exception ex)
        {
            failed = true;
            _logger?.LogError(ex, "Reading an open chat's changes failed.");
        }
        finally
        {
            Volatile.Write(ref _pumping, 0);
            // Not again after a failed read: the next revision tries (as the chat list, d16).
            bool again;
            lock (_lock) again = !failed && _active && IsOpen && _latestRev > _rev && !_disposed;
            if (again) StartPump();
        }
    }

    private static readonly Comparer<MessageRow> ByPlace = Comparer<MessageRow>.Create((a, b) => a.Place.CompareTo(b.Place));
}
