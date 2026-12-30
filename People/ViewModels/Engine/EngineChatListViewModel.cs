using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using People.Core.Diagnostics;
using People.Core.Engine;
using People.Core.Helpers;
using People.Core.Interfaces;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>What the new core's chat list page shows (plan-09 C1).</summary>
public enum EngineListState
{
    /// <summary>The store is opening.</summary>
    Starting,
    /// <summary>A code to scan.</summary>
    Linking,
    /// <summary>The chats, also while offline or still syncing.</summary>
    List,
    /// <summary>Removed on the phone, or another reason the core stopped for good.</summary>
    Ended,
}

/// <summary>
/// The chat list of the new core (plan-09 C1): the linking code, the list and the archive, the
/// sync line and the end states. Reads come from <see cref="ChatListStore"/>; this class only puts
/// its snapshots on screen, at most once per UI turn per list (ARCH-THREAD-06, UX-CHAT-03).
/// </summary>
public sealed partial class EngineChatListViewModel : ObservableObject
{
    private readonly IEngineClient _engine;
    private readonly ChatListStore _store;
    private readonly EngineLifetime _lifetime;
    private readonly IDispatcherService _dispatcher;
    private readonly ISettingsService _settings;
    private readonly ITrayIconService? _tray;
    private readonly INetworkWatch? _network;
    private readonly ILogger<EngineChatListViewModel>? _logger;
    private long _loggedArchivedUnread = -1;
    private int _activated;
    /// <summary>A sync of the list (index 0) or the archive (1) is waiting for the UI thread.</summary>
    private readonly int[] _queued = new int[2];
    /// <summary>How long the core may be connecting before the page says so (REL-SYNC-04, UX-SHELL-18).</summary>
    private static readonly TimeSpan OfflineNoticeDelay = TimeSpan.FromSeconds(5);
    private string? _shownCode;
    private long _connectingSince; // a Stopwatch timestamp; 0 while not connecting. UI thread.
    private bool _firstPageShown;
    private bool _loadingMore; // UI thread
    private readonly EngineAvatars? _avatars;
    private readonly EngineTyping? _typing;
    private readonly ChatTrail _trail = new(); // UI thread

    public EngineChatListViewModel(
        IEngineClient engine,
        ChatListStore store,
        EngineLifetime lifetime,
        EngineConversationViewModel conversation,
        IDispatcherService dispatcher,
        ISettingsService settings,
        ITrayIconService? tray = null,
        ILogger<EngineChatListViewModel>? logger = null,
        INetworkWatch? network = null,
        EngineAvatars? avatars = null,
        EngineTyping? typing = null)
    {
        _typing = typing;
        _network = network;
        _avatars = avatars;
        _engine = engine;
        _store = store;
        _lifetime = lifetime;
        Conversation = conversation;
        _dispatcher = dispatcher;
        _settings = settings;
        _tray = tray;
        _logger = logger;
    }

    /// <summary>The open chat (plan-09 C2).</summary>
    public EngineConversationViewModel Conversation { get; }

    public ObservableCollection<ChatItemViewModel> Chats { get; } = [];

    public ObservableCollection<ChatItemViewModel> Archived { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting), nameof(IsLinking), nameof(IsList), nameof(IsEnded))]
    public partial EngineListState State { get; private set; } = EngineListState.Starting;

    public bool IsStarting => State == EngineListState.Starting;

    /// <summary>Starting for longer than <see cref="RingDelay"/>, so a fast start doesn't flash a ring (UX-CHAT-28).</summary>
    [ObservableProperty]
    public partial bool ShowStartingRing { get; private set; }

    private static readonly TimeSpan RingDelay = TimeSpan.FromMilliseconds(500);
    public bool IsLinking => State == EngineListState.Linking;
    public bool IsList => State == EngineListState.List;
    public bool IsEnded => State == EngineListState.Ended;

    /// <summary>The code to scan, as a PNG. It never goes anywhere else.</summary>
    [ObservableProperty]
    public partial byte[]? QrCodeBytes { get; private set; }

    [ObservableProperty]
    public partial string EndTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanLinkAgain { get; private set; }

    [ObservableProperty]
    public partial bool CanTryAgain { get; private set; }

    /// <summary>Starting and connecting for 5 s or more with nothing stored yet: "Connecting…" under the ring.</summary>
    [ObservableProperty]
    public partial bool IsStartingOffline { get; private set; }

    /// <summary>Connecting for 5 s or more: the quiet "Connecting…" bar of the old list (REL-SYNC-04).</summary>
    [ObservableProperty]
    public partial bool ShowOfflineNotice { get; private set; }

    /// <summary>The line above the list while chats and messages come in (REL-SYNC-05, UX-SHELL-18).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSyncing))]
    public partial string SyncText { get; private set; } = string.Empty;

    public bool IsSyncing => SyncText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChatsVisible), nameof(ShowArchivedRow))]
    public partial bool IsShowingArchived { get; private set; }

    public bool ShowArchivedRow => HasArchived && !IsShowingArchived;

    public bool IsChatsVisible => !IsShowingArchived;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowArchivedRow))]
    public partial bool HasArchived { get; private set; }

    [ObservableProperty]
    public partial string ArchivedCount { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ArchivedRowName { get; private set; } = string.Empty;

    /// <summary>The list is read and has no chats, and nothing is on its way.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Starts the core and reads the list, the first time the page is shown.</summary>
    public async Task ActivateAsync()
    {
        if (Interlocked.Exchange(ref _activated, 1) == 1) return;

        _engine.StatusChanged += (_, status) => _dispatcher.Enqueue(() => ShowStatus(status));
        _store.Changed += (_, folder) => QueueSync(folder);
        _store.UnreadChanged += (_, unread) => _dispatcher.Enqueue(() => ShowUnread(unread));
        _store.HistoryWaitingChanged += (_, _) => _dispatcher.Enqueue(() => ShowSyncLine(_engine.Status));
        _engine.ChangeRefused += OnChatChangeRefused;
        if (_typing is not null) _typing.Changed += (_, chats) => _dispatcher.Enqueue(() => ShowTyping(chats));
        await StartAsync();
    }

    /// <summary>Reads the next page of the list on screen, when the user nears its end.</summary>
    public async Task LoadMoreAsync()
    {
        var folder = IsShowingArchived ? ChatFolder.Archived : ChatFolder.Chats;
        // Scrolling asks many times a second; one page at a time is enough.
        if (_loadingMore || !_store.HasMore(folder)) return;
        _loadingMore = true;
        try
        {
            await _store.LoadMoreAsync(folder);
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Reading more chats failed: {Error}", ex.Error);
        }
        finally
        {
            _loadingMore = false;
        }
    }

    /// <summary>A mouse or pen press on a chat's row: its read starts before the click opens it (C5 follow-up).</summary>
    public void PrepareChat(ChatItemViewModel chat) => Conversation.Prepare(chat);

    /// <summary>Shows a chat the user picked in either list; the chats "Message" left are forgotten.</summary>
    public Task OpenChatAsync(ChatItemViewModel chat)
    {
        if (chat.Id == Conversation.ChatId) return Task.CompletedTask; // the list following what opened
        ForgetTrail();
        PerfLog.NoteChatClick();
        return Conversation.ShowAsync(chat);
    }

    /// <summary>
    /// A contact card's "Message" (C3c, UX-CHAT-60): chat <paramref name="id"/> opens, wherever it is, archived
    /// or not read by the list yet, and Back comes back to the chat it was asked from. UI thread. Null when
    /// there is no such chat.
    /// </summary>
    public async Task<ChatItemViewModel?> OpenLinkedChatAsync(long id)
    {
        var from = Conversation.ChatId;
        if (id == from || await ChatAsync(id) is not { } chat || chat.Id == from) return null;
        _trail.Leave(from);
        Conversation.CanGoBackToChat = _trail.HasAny;
        await Conversation.ShowAsync(chat);
        return chat;
    }

    /// <summary>
    /// A notification's click (D5a, UX-NOTIF-04): chat <paramref name="id"/> opens, archived or not read by
    /// the list yet, at message <paramref name="at"/>. A chat the store doesn't have does nothing: the
    /// numbers come from an activation (SEC-IPC-01). UI thread.
    /// </summary>
    public async Task OpenFromNotificationAsync(long id, MessagePlace at)
    {
        if (await ChatAsync(id) is not { } chat) return;
        if (chat.Id != Conversation.ChatId)
        {
            ForgetTrail();
            await Conversation.ShowAsync(chat);
        }
        if (at.Id > 0 && Conversation.ChatId == chat.Id) await Conversation.GoToAsync(at);
    }

    /// <summary>Back after "Message": the chat it was asked from opens again. UI thread. Null when there is none.</summary>
    public async Task<ChatItemViewModel?> GoBackToChatAsync()
    {
        while (_trail.TryBack(out var id))
        {
            if (await ChatAsync(id) is not { } chat) continue; // deleted since
            Conversation.CanGoBackToChat = _trail.HasAny;
            await Conversation.ShowAsync(chat);
            return chat;
        }
        Conversation.CanGoBackToChat = false;
        return null;
    }

    /// <summary>
    /// The window closed into the tray (D2b test): the chat is left as Back leaves it, so its draft and reply
    /// are saved, audio and video stop, nothing is marked read unseen and its rows are freed; the archive
    /// closes, so the window opens again on the chat list with no chat open. Minimising doesn't come here.
    /// </summary>
    public void LeaveForTray()
    {
        ForgetTrail();
        Conversation.Close();
        IsShowingArchived = false;
    }

    /// <summary>The chat is closed or another was picked: Back no longer goes through the chats "Message" left.</summary>
    public void ForgetTrail()
    {
        _trail.Clear();
        Conversation.CanGoBackToChat = false;
    }

    /// <summary>Chat <paramref name="id"/>'s row: the one on screen, or the core's, in any folder.</summary>
    private async Task<ChatItemViewModel?> ChatAsync(long id)
    {
        if (FindChat(id) is { } shown) return shown;
        try
        {
            return await _engine.ReadChatAsync(id) is { } row ? FindChat(row.Id) ?? new ChatItemViewModel(row, _avatars) : null;
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogWarning("Reading a chat failed: {Error}", (ex as EngineException)?.Error);
            return null;
        }
    }

    /// <summary>Finds a chat on screen by its ID, as after two chats became one.</summary>
    public ChatItemViewModel? FindChat(long id) =>
        Chats.FirstOrDefault(chat => chat.Id == id) ?? Archived.FirstOrDefault(chat => chat.Id == id);

    [RelayCommand]
    private async Task OpenArchivedAsync()
    {
        IsShowingArchived = true;
        try
        {
            await _store.LoadAsync(ChatFolder.Archived);
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Reading the archive failed: {Error}", ex.Error);
        }
    }

    [RelayCommand]
    private void CloseArchived() => IsShowingArchived = false;

    /// <summary>Deletes the preview's account files and shows a new code (SEC-DATA-04).</summary>
    [RelayCommand]
    private async Task LinkAgainAsync()
    {
        ShowStarting();
        IsShowingArchived = false;
        _shownCode = null;
        try
        {
            await _lifetime.LinkAgainAsync();
            await _store.LoadAsync(ChatFolder.Chats);
            ShowStatus(_engine.Status);
        }
        catch (EngineException ex)
        {
            ShowFailure(ex);
        }
    }

    /// <summary>After a failed start, or a code nobody scanned: the same account, a new session.</summary>
    [RelayCommand]
    private Task TryAgainAsync() => StartAsync(again: true);

    private async Task StartAsync(bool again = false)
    {
        ShowStarting();
        _shownCode = null;
        try
        {
            await (again ? _lifetime.StartAgainAsync() : _lifetime.StartAsync());
            // The stored chats show before the network is up, also offline.
            await _store.LoadAsync(ChatFolder.Chats);
            ShowStatus(_engine.Status);
        }
        catch (EngineException ex)
        {
            ShowFailure(ex);
        }
    }

    private void ShowStarting()
    {
        State = EngineListState.Starting;
        _ = ShowRingLaterAsync();

        async Task ShowRingLaterAsync()
        {
            await Task.Delay(RingDelay).ConfigureAwait(false);
            _dispatcher.Enqueue(() => ShowStartingRing = IsStarting);
        }
    }

    partial void OnStateChanged(EngineListState value)
    {
        if (value != EngineListState.Starting) ShowStartingRing = false;
    }

    private void ShowFailure(EngineException ex)
    {
        _logger?.LogWarning("The new core's list couldn't start: {Error}", ex.Error);
        var keyLost = ex.Error == EngineError.KeyLost;
        // A bridge missing or from another build (27 Dec: version 12 under a People that needs 13): trying
        // again can't help, so the screen says what does.
        var mismatch = ex.Error == EngineError.BridgeMissing;
        EndTitle = AppStrings.Get(keyLost ? "EngineEndKeyLost" : mismatch ? "EngineEndMismatch" : "EngineEndFailed");
        CanLinkAgain = keyLost;
        CanTryAgain = !keyLost && !mismatch;
        State = EngineListState.Ended;
    }

    private void ShowStatus(EngineStatus status)
    {
        if (!_lifetime.IsStarted || State == EngineListState.Starting && !_store.IsLoaded(ChatFolder.Chats)) return;

        switch (status.Phase)
        {
            case EnginePhase.Linking:
                if (status.Code != _shownCode)
                {
                    _shownCode = status.Code;
                    QrCodeBytes = status.Code is null ? null : QrCode(status.Code);
                }
                State = EngineListState.Linking;
                break;
            case EnginePhase.Ended:
                EndTitle = AppStrings.Get($"EngineEnd{status.End}");
                CanLinkAgain = status.End == EngineEnd.LoggedOut;
                // A new session gives new codes; the other ends need the phone or an update first.
                CanTryAgain = status.End == EngineEnd.NotLinked;
                State = EngineListState.Ended;
                break;
            default:
                QrCodeBytes = null;
                _shownCode = null;
                // A new account connects before its first code comes: an empty list would flash
                // first (C1 retest, 2026-12-21). It stays on the starting state instead.
                if (status.Phase == EnginePhase.Connecting && NothingStored())
                {
                    if (!IsStarting) ShowStarting();
                }
                else
                {
                    State = EngineListState.List;
                }
                break;
        }
        ShowSyncLine(status);
    }

    private bool NothingStored() =>
        _store.IsLoaded(ChatFolder.Chats) && !_store.HasMore(ChatFolder.Chats) && _store.Rows(ChatFolder.Chats).Count == 0
        && _store.Unread.Archived == 0;

    private void ShowSyncLine(EngineStatus status)
    {
        var connecting = status.Phase == EnginePhase.Connecting;
        if (!connecting)
        {
            _connectingSince = 0;
        }
        else if (_connectingSince == 0)
        {
            _connectingSince = Stopwatch.GetTimestamp();
            _ = LookAgainAsync(OfflineNoticeDelay + TimeSpan.FromMilliseconds(100));
        }
        // Without any network it is clear at once (C3a retest); else a short drop shouldn't flash it.
        var offline = connecting && (_network is { HasNetwork: false } || Stopwatch.GetElapsedTime(_connectingSince) >= OfflineNoticeDelay);
        ShowOfflineNotice = offline && IsList;
        IsStartingOffline = offline && IsStarting;

        SyncText = status.Phase switch
        {
            EnginePhase.Connected when status.CatchingUp > 0 => AppStrings.Format("EngineSyncCatchingUp", status.CatchingUp),
            EnginePhase.Connected when _store.HistoryWaiting > 0 => AppStrings.Get("EngineSyncHistory"),
            _ => string.Empty,
        };
        IsEmpty = IsList && !connecting && Chats.Count == 0 && !_store.HasMore(ChatFolder.Chats) && SyncText.Length == 0;
    }

    private async Task LookAgainAsync(TimeSpan delay)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        _dispatcher.Enqueue(() => ShowSyncLine(_engine.Status));
    }

    private void QueueSync(ChatFolder folder)
    {
        var slot = folder == ChatFolder.Archived ? 1 : 0;
        if (Interlocked.Exchange(ref _queued[slot], 1) == 1) return;
        _dispatcher.Enqueue(() =>
        {
            Volatile.Write(ref _queued[slot], 0);
            Sync(folder);
        });
    }

    /// <summary>Puts the store's newest rows on screen in place. UI thread.</summary>
    private void Sync(ChatFolder folder)
    {
        var list = folder == ChatFolder.Archived ? Archived : Chats;
        KeyedListSync.Apply(list, _store.Rows(folder), item => item.Id, row => row.Id, NewItem, (item, row) => item.Update(row));

        if (folder == ChatFolder.Chats && !_firstPageShown && list.Count > 0)
        {
            _firstPageShown = true;
            PerfLog.Milestone("engine-first-chats", list.Count);
            // The first chat opened would otherwise wait for this (C2 test).
            _ = Task.Run(EngineJson.WarmUp);
        }
        ShowSyncLine(_engine.Status);
    }

    private void ShowUnread(UnreadCounts unread)
    {
        // The row shows while anything is archived; its number counts the archived chats with
        // something unread, as the phone's does (UX-CHAT-48, C1 retest 2026-12-21).
        HasArchived = unread.Archived > 0;
        // Numbers only, once per change, to compare with the phone's Archived row (C4 retest: 98 here, 113 there).
        if (unread.ArchivedUnread != _loggedArchivedUnread)
        {
            _loggedArchivedUnread = unread.ArchivedUnread;
            _logger?.LogInformation("Archived: {Archived} chats, {Unread} with something unread", unread.Archived, unread.ArchivedUnread);
        }
        ArchivedCount = unread.ArchivedUnread > 0 ? unread.ArchivedUnread.ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
        ArchivedRowName = unread.ArchivedUnread > 0
            ? AppStrings.Format("EngineArchivedRowName", unread.ArchivedUnread)
            : AppStrings.Get("EngineArchivedRowNameRead");

        if (_tray is null) return;
        // UX-NOTIF-12: unread chats that aren't muted. The engine counts them.
        _tray.SetBadgeCount(_settings.GetValue<bool>("ShowUnreadBadge", true) ? (int)Math.Min(unread.Chats, int.MaxValue) : 0);
    }

    private static byte[] QrCode(string code)
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(code, QRCoder.QRCodeGenerator.ECCLevel.Q);
        using var png = new QRCoder.PngByteQRCode(data);
        return png.GetGraphic(5);
    }

    private ChatItemViewModel NewItem(ChatRow row)
    {
        var item = new ChatItemViewModel(row, _avatars);
        if (_typing?.In(row.Id) is { } typing) item.ShowTyping(typing);
        return item;
    }

    /// <summary>"typing…" in the rows of <paramref name="chats"/> (D2). UI thread.</summary>
    private void ShowTyping(IReadOnlyCollection<long> chats)
    {
        foreach (var item in Chats.Concat(Archived))
        {
            if (chats.Contains(item.Id)) item.ShowTyping(_typing?.In(item.Id));
        }
    }}
