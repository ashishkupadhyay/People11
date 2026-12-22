using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using People.Core.Diagnostics;
using People.Core.Engine;
using People.Core.Helpers;
using People.Core.Interfaces;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>
/// The open chat of the new core (plan-09 C2): its header, its messages, older pages, "jump to
/// latest" and marking read. Reads come from <see cref="ConversationStore"/>; this class only puts
/// their snapshots on screen, at most once per UI turn (ARCH-THREAD-06). The last few chats stay
/// open, so going back to one is instant (PERF-MEM-01). Since C3a it also hosts its items' downloads:
/// progress at most once per UI turn, and the error bar for downloads the user asked for (UX-CHAT-34).
/// UI thread, except the store's and the core's events.
/// </summary>
public sealed partial class EngineConversationViewModel : ObservableObject, IMessageItemHost
{
    /// <summary>How many chats stay open (PERF-MEM-01).</summary>
    private const int KeptOpen = 5;
    /// <summary>More new messages at once than this are a sync, not a conversation: Narrator isn't told.</summary>
    private const int MostAnnounced = 3;
    private static readonly TimeSpan RingDelay = TimeSpan.FromMilliseconds(500);
    private static readonly Func<string, string> Text = AppStrings.Get;

    private readonly IEngineClient _engine;
    private readonly IDispatcherService _dispatcher;
    private readonly ILogger<EngineConversationViewModel>? _logger;
    private readonly ISettingsService? _settings;
    /// <summary>Items downloading now, by message ID. UI thread.</summary>
    private readonly Dictionary<long, MessageItemViewModel> _downloading = [];
    /// <summary>The newest progress of each download since the last flush, from the core's thread.</summary>
    private readonly ConcurrentDictionary<long, DownloadProgress> _progress = new();
    private int _progressQueued;
    /// <summary>The open chats, the one on screen last.</summary>
    private readonly List<ConversationStore> _open = [];
    private ConversationStore? _store;
    private ConversationContext _context = new(false, TimeZoneInfo.Local, DateOnly.FromDateTime(DateTime.Now));
    private int _syncQueued;
    private bool _windowActive = true;
    private bool _marking;
    private bool _memoryNoted;

    public EngineConversationViewModel(IEngineClient engine, IDispatcherService dispatcher, EngineMedia media,
        ILogger<EngineConversationViewModel>? logger = null, ISettingsService? settings = null)
    {
        _engine = engine;
        _dispatcher = dispatcher;
        Media = media;
        _logger = logger;
        _settings = settings;
        _engine.DownloadProgressed += OnDownloadProgressed;
    }

    public EngineMedia Media { get; }

    /// <summary>A download the user asked for failed: the error bar says why (UX-CHAT-34). Null text closes it.</summary>
    public event EventHandler<DownloadNotice>? DownloadNoticed;

    /// <summary>For the view's file opening, which logs only the file's type (SEC-LOG-01).</summary>
    public ILogger? Logger => _logger;

    /// <summary>The web link that shows <paramref name="item"/>'s place on the map chosen in Settings.</summary>
    public Uri? PlaceLink(MessageItemViewModel item) =>
        item.Place is { } place ? MapLinks.For(MapLinks.Parse(_settings?.GetValue<string>(MapLinks.SettingKey)), place.Latitude, place.Longitude) : null;

    /// <summary>The chat's photos and videos that are here, oldest first, for the viewer (UX-CHAT-26).</summary>
    public IReadOnlyList<MessageItemViewModel> ViewerItems() =>
        Items.Where(item => item.IsHere && item.Row is { } row && EngineMedia.OpensInViewer(row.Kind)).ToList();

    Task<byte[]?> IMessageItemHost.ReadPictureAsync(long message) => _engine.ReadThumbnailAsync(message);

    void IMessageItemHost.DownloadStarted(MessageItemViewModel item, bool asked)
    {
        if (item.Row is not { } row) return;
        _downloading[row.Id] = item;
        // A new try of the file the bar is about closes the bar.
        if (asked) DownloadNoticed?.Invoke(this, new DownloadNotice(row.Id, null, null));
    }

    void IMessageItemHost.DownloadFailed(MessageItemViewModel item, EngineError error, bool asked)
    {
        if (item.Row is not { } row) return;
        _downloading.Remove(row.Id);
        _logger?.LogInformation("A download failed: {Error}, asked {Asked}", error, asked);
        if (!asked || !Items.Contains(item)) return;
        if (EngineMedia.FailureText(row, IsGroup, error, Text) is { } words)
        {
            DownloadNoticed?.Invoke(this, new DownloadNotice(row.Id, Text("MediaDownloadUnavailableTitle"), words));
        }
    }

    // The core's thread: keeps the newest numbers and flushes them once per UI turn.
    private void OnDownloadProgressed(object? sender, DownloadProgress progress)
    {
        _progress[progress.Message] = progress;
        if (Interlocked.Exchange(ref _progressQueued, 1) == 1) return;
        _dispatcher.Enqueue(() =>
        {
            Volatile.Write(ref _progressQueued, 0);
            foreach (var id in _progress.Keys)
            {
                if (!_progress.TryRemove(id, out var latest) || !_downloading.TryGetValue(id, out var item)) continue;
                if (item.IsDownloading) item.SetProgress(latest.Written, latest.Total);
                else _downloading.Remove(id);
            }
        });
    }

    /// <summary>The open chat became part of another one; the list opens that one (its ID).</summary>
    public event EventHandler<long>? Moved;

    /// <summary>The view scrolls to this item, or to the newest when null, after a chat opens.</summary>
    public event EventHandler<MessageItemViewModel?>? ScrollRequested;

    /// <summary>Words for Narrator about messages that came while the chat is open (UX-A11Y-06).</summary>
    public event EventHandler<string>? Announced;

    /// <summary>A new list for each chat, assigned once it is read (UX-CHAT-10).</summary>
    [ObservableProperty] public partial ObservableCollection<MessageItemViewModel> Items { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoChat), nameof(HasChat), nameof(ShowJump), nameof(ShowList), nameof(ShowDetail))]
    public partial long ChatId { get; private set; }

    public bool HasNoChat => ChatId == 0;

    public bool HasChat => ChatId != 0;

    [ObservableProperty] public partial string Title { get; private set; } = string.Empty;

    /// <summary>A group's members, saved names first; empty for a chat of two.</summary>
    [ObservableProperty] public partial string Subtitle { get; private set; } = string.Empty;

    [ObservableProperty] public partial string Initials { get; private set; } = string.Empty;

    [ObservableProperty] public partial string ColorSeed { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool IsGroup { get; private set; }

    /// <summary>Reading the first page has taken longer than 500 ms (UX-CHAT-28).</summary>
    [ObservableProperty] public partial bool ShowRing { get; private set; }

    [ObservableProperty] public partial bool IsLoadingOlder { get; private set; }

    /// <summary>Messages of others that came while the newest wasn't in view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewCountText), nameof(HasNewCount), nameof(JumpName))]
    public partial int NewCount { get; private set; }

    public bool HasNewCount => NewCount > 0;

    public string NewCountText => NewCount > 99 ? "99+" : NewCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The jump button's name, with the count, which Narrator can't get from the badge (UX-A11Y-01).</summary>
    public string JumpName => HasNewCount
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Text("EngineJumpNew"), NewCountText)
        : Text("EngineJumpName");

    /// <summary>The newest message is in view: set by the view as it scrolls.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowJump))]
    public partial bool IsAtBottom { get; set; } = true;

    /// <summary>"Jump to the newest", while it is out of view.</summary>
    public bool ShowJump => !IsAtBottom && ChatId != 0;

    /// <summary>A narrow window shows the chat alone, with Back (UX-SHELL-10). Set by the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowDetail))]
    public partial bool ShowBack { get; set; }

    /// <summary>The list shows beside the chat, or alone in a narrow window while no chat is open (C2 test).</summary>
    public bool ShowList => !ShowBack || HasNoChat;

    public bool ShowDetail => !ShowBack || HasChat;

    /// <summary>Shows <paramref name="chat"/>; keeps the last few chats open (PERF-MEM-01).</summary>
    public async Task ShowAsync(ChatItemViewModel chat)
    {
        if (chat.Id == ChatId) return;
        var row = chat.Row;
        ChatId = chat.Id;
        Title = chat.Title;
        Initials = chat.Initials;
        ColorSeed = chat.ColorSeed;
        IsGroup = chat.IsGroup;
        Subtitle = string.Empty;
        NewCount = 0;
        IsLoadingOlder = false;
        // Read only once the view says the newest is in view (UX-CHAT-13), after it scrolled.
        IsAtBottom = false;
        Items = [];
        _downloading.Clear();
        _context = new ConversationContext(chat.IsGroup, TimeZoneInfo.Local, DateOnly.FromDateTime(DateTime.Now));

        _store?.SetActive(false);
        var store = Keep(chat.Id);
        _store = store;

        PerfLog.BeginChatOpen();
        _ = ShowRingLaterAsync(store);
        try
        {
            await store.OpenAsync();
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Opening a chat failed: {Error}", ex.Error);
        }
        // UX-CHAT-11: a slow read must not fill another chat that opened meanwhile.
        if (!ReferenceEquals(store, _store)) return;
        ShowRing = false;
        if (!store.IsOpen) return;

        Subtitle = row.Kind == ChatKind.Person ? string.Empty
            : MessageText.MemberLine(store.Members, Text);
        Items = new ObservableCollection<MessageItemViewModel>(Build(store).Select(NewItem));
        PerfLog.ChatOpenSource("engine", Items.Count);
        PerfLog.EndChatOpen();
        if (!_memoryNoted)
        {
            _memoryNoted = true;
            PerfLog.MemorySnapshot("after-engine-chat-open");
        }
        ScrollRequested?.Invoke(this, Items.FirstOrDefault(item => item.Kind == EntryKind.Unread));
        store.SetActive(true);
    }

    /// <summary>No chat shown, as after Back in a narrow window.</summary>
    public void Close()
    {
        _store?.SetActive(false);
        _store = null;
        ChatId = 0;
        Items = [];
        NewCount = 0;
    }

    /// <summary>Reads the page above the oldest message, when the user nears the top (UX-CHAT-11).</summary>
    public async Task LoadOlderAsync()
    {
        if (_store is not { IsOpen: true, HasOlder: true } store || IsLoadingOlder) return;
        IsLoadingOlder = true;
        try
        {
            await store.LoadOlderAsync();
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Reading older messages failed: {Error}", ex.Error);
        }
        finally
        {
            if (ReferenceEquals(store, _store)) IsLoadingOlder = false;
        }
    }

    /// <summary>The main window's activation, for marking read (UX-CHAT-13).</summary>
    public void SetWindowActive(bool active)
    {
        _windowActive = active;
        _ = MarkReadIfSeenAsync();
    }

    partial void OnIsAtBottomChanged(bool value)
    {
        if (!value) return;
        NewCount = 0;
        _ = MarkReadIfSeenAsync();
    }

    /// <summary>UX-CHAT-13: read only when the newest message showed while the window was active.</summary>
    private async Task MarkReadIfSeenAsync()
    {
        if (!_windowActive || !IsAtBottom || _marking || _store is not { IsOpen: true } store) return;
        _marking = true;
        try
        {
            await store.MarkReadAsync();
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Marking a chat read failed: {Error}", ex.Error);
        }
        finally
        {
            _marking = false;
        }
    }

    private ConversationStore Keep(long chat)
    {
        var store = _open.FirstOrDefault(open => open.Chat == chat);
        if (store is not null)
        {
            _open.Remove(store);
        }
        else
        {
            store = new ConversationStore(_engine, chat, _logger);
            store.Changed += OnStoreChanged;
        }
        _open.Add(store);
        while (_open.Count > KeptOpen)
        {
            var oldest = _open[0];
            _open.RemoveAt(0);
            oldest.Changed -= OnStoreChanged;
            oldest.Dispose();
        }
        return store;
    }

    private async Task ShowRingLaterAsync(ConversationStore store)
    {
        await Task.Delay(RingDelay).ConfigureAwait(false);
        _dispatcher.Enqueue(() => ShowRing = ReferenceEquals(store, _store) && !store.IsOpen && store.MovedTo is null);
    }

    // A thread-pool thread.
    private void OnStoreChanged(object? sender, ConversationChange change)
    {
        if (sender is not ConversationStore store) return;
        switch (change.Kind)
        {
            case ConversationChangeKind.Moved:
                _dispatcher.Enqueue(() =>
                {
                    if (ReferenceEquals(store, _store) && store.MovedTo is { } into) Moved?.Invoke(this, into);
                });
                break;
            case ConversationChangeKind.Missing:
                _dispatcher.Enqueue(() => { if (ReferenceEquals(store, _store)) Close(); });
                break;
            case ConversationChangeKind.Live:
            case ConversationChangeKind.Older:
                var newAtEnd = change.NewAtEnd;
                _dispatcher.Enqueue(() =>
                {
                    if (!ReferenceEquals(store, _store)) return;
                    if (!IsAtBottom) NewCount += newAtEnd;
                    // UX-A11Y-06: one or a few at a time, not the bursts of a sync.
                    if (newAtEnd is > 0 and <= MostAnnounced && store.Rows() is { Count: > 0 } rows
                        && rows.LastOrDefault(row => !row.IsMine) is { } newest)
                    {
                        Announced?.Invoke(this, MessageText.AccessibleName(newest, _context.Zone, Text));
                    }
                });
                QueueSync();
                break;
        }
    }

    private void QueueSync()
    {
        if (Interlocked.Exchange(ref _syncQueued, 1) == 1) return;
        _dispatcher.Enqueue(() =>
        {
            Volatile.Write(ref _syncQueued, 0);
            Sync();
        });
    }

    /// <summary>Puts the store's newest rows on screen in place (UX-CHAT-03). UI thread.</summary>
    private void Sync()
    {
        if (_store is not { IsOpen: true } store || Items.Count == 0 && !store.Rows().Any()) return;
        _context = _context with { Today = DateOnly.FromDateTime(DateTime.Now) };
        var context = _context;
        KeyedListSync.Apply(Items, Build(store), item => item.Key, entry => entry.Key, NewItem, (item, entry) => item.Update(entry, context));
        _ = MarkReadIfSeenAsync();
    }

    private IReadOnlyList<ConversationEntry> Build(ConversationStore store) =>
        ConversationLayout.Build(store.Rows(), store.ReadAtOpen, store.UnreadAtOpen, !store.HasOlder, _context.Zone);

    private MessageItemViewModel NewItem(ConversationEntry entry) => new(entry, _context, this);
}

/// <summary>What the error bar says about a download, or null words to close it (UX-CHAT-34).</summary>
public sealed record DownloadNotice(long Message, string? Title, string? Text);
