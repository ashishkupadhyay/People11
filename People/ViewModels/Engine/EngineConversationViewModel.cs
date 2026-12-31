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
    /// <summary>Link pictures read before the bubbles are made, from the newest: about two screens.</summary>
    private const int PicturesBeforeShowing = 24;
    private static readonly Func<string, string> Text = AppStrings.Get;

    private readonly IEngineClient _engine;
    private readonly IDispatcherService _dispatcher;
    private readonly ILogger<EngineConversationViewModel>? _logger;
    private readonly EngineAvatars? _avatars;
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
    /// <summary>The newest message when the window went to the background with the chat read to the end.</summary>
    private MessagePlace? _awaySince;
    /// <summary>The unread line moved to what came while the window was away; else it stays where the chat opened.</summary>
    private (MessagePlace Read, long Unread)? _lineAgain;
    private bool _memoryNoted;
    /// <summary>The item whose note is the player's, playing or paused (C3b).</summary>
    private MessageItemViewModel? _voiceItem;

    public EngineConversationViewModel(IEngineClient engine, IDispatcherService dispatcher, EngineMedia media,
        ILogger<EngineConversationViewModel>? logger = null, ISettingsService? settings = null, IVoicePlayer? voice = null,
        EngineAvatars? avatars = null, EngineVideoFrames? frames = null,
        EnginePresence? presence = null, EngineTyping? typing = null, ILinkPreviews? links = null, IMediaPreparer? files = null,
        IMicrophone? microphone = null, EngineNotifications? notifications = null)
    {
        _presence = presence;
        _notifications = notifications;
        WatchTyping(typing);
        Frames = frames;
        _avatars = avatars;
        _engine = engine;
        _dispatcher = dispatcher;
        Media = media;
        _logger = logger;
        _settings = settings;
        Voice = voice;
        Composer = new Composer(engine, logger)
        {
            Links = links,
            Preparer = files,
            MediaFolder = media.Folder,
            Media = media,
            Microphone = microphone,
            Player = voice,
        };
        Composer.PropertyChanged += OnComposerChanged;
        _engine.DownloadProgressed += OnDownloadProgressed;
        WatchUploads();
        WatchChanges();
        if (voice is not null)
        {
            voice.Changed += OnVoiceChanged;
            voice.Ended += OnVoiceEnded;
        }
    }

    /// <summary>The message box (plan D1): the chat's draft and sending. Its state, not the view's.</summary>
    public Composer Composer { get; }

    /// <summary>Enter sends and Shift+Enter starts a new line, unless Settings turned it off (Ashish's D1 choice 3).</summary>
    public bool EnterSends => _settings?.GetValue<bool>("EnterSendsMessage", true) ?? true;

    /// <summary>"Try again" (<paramref name="again"/>) or "Delete" on the user's message that wasn't sent (UX-CHAT-29).</summary>
    public async Task UnsentAsync(MessageItemViewModel item, bool again)
    {
        if (item.Row is not { } row || !item.IsNotSent) return;
        try
        {
            if (!await _engine.UnsentAsync(row.Id, again)) _logger?.LogInformation("A message wasn't one that failed any more");
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogWarning("Try again or Delete on a message failed: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
    }

    public IVoicePlayer? Voice { get; }

    /// <summary>Videos' first frames, kept beside them; null where there are none, as in tests.</summary>
    public EngineVideoFrames? Frames { get; }

    void IMessageItemHost.PlayVoice(MessageItemViewModel item, TimeSpan from)
    {
        if (Voice is null || item.Row is not { } row || item.FilePath is not { } path) return;
        if (Voice.Current == row.Id)
        {
            if (Voice.IsPlaying) Voice.Pause();
            else Voice.Resume();
            return;
        }
        // A note played to its end starts again.
        var length = TimeSpan.FromMilliseconds(item.VoiceDurationMs);
        Voice.Play(row.Id, path, length > TimeSpan.Zero && from >= length ? TimeSpan.Zero : from);
        // Plan C3 decision 4: the sender hears it was played, unless read receipts are off on the phone.
        if (!row.IsMine && row.Kind == MessageKind.Voice && row.Ack != MessageAck.Played) _ = MarkPlayedAsync(row.Id);
    }

    void IMessageItemHost.SeekVoice(MessageItemViewModel item, TimeSpan to)
    {
        if (Voice?.Current == item.Row?.Id) Voice?.Seek(to);
    }

    void IMessageItemHost.NextVoiceSpeed()
    {
        if (Voice is not null) Voice.Speed = VoiceWave.NextSpeed(Voice.Speed);
    }

    /// <summary>The open chat's downloaded files, for the Free up space dialog; null on an error.</summary>
    public async Task<ChatMedia?> ChatSizeAsync()
    {
        if (ChatId <= 0) return null;
        try
        {
            return await Media.ChatSizeAsync(ChatId);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogInformation("The chat's files weren't counted: {Kind}", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Free up space (UX-CHAT-52): the open chat's files leave this PC and its bubbles show the
    /// download button again; the chat stays open. Null on an error.
    /// </summary>
    public async Task<ChatMedia?> FreeUpSpaceAsync()
    {
        if (ChatId <= 0) return null;
        // The note playing may be one of them.
        Voice?.Stop();
        try
        {
            var freed = await Media.FreeChatAsync(ChatId);
            _logger?.LogInformation("Freed a chat's files: {Files} files, {Bytes} bytes", freed.Files, freed.Bytes);
            return freed;
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogInformation("Freeing a chat's files failed: {Kind}", ex.GetType().Name);
            return null;
        }
    }

    private async Task MarkPlayedAsync(long message)
    {
        try
        {
            await _engine.MarkPlayedAsync(message);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogInformation("Marking a voice note played failed: {Kind}", ex.GetType().Name);
        }
    }

    /// <summary>The player changed: the note it had and the one it has now show it. UI thread.</summary>
    private void OnVoiceChanged(object? sender, EventArgs e)
    {
        if (Voice is null) return;
        var current = Voice.Current;
        if (_voiceItem is { } old && old.Row?.Id != current)
        {
            _voiceItem = null;
            old.ShowVoice(Voice);
        }
        if (current is { } id && _voiceItem is null) _voiceItem = Items.FirstOrDefault(item => item.Row?.Id == id);
        _voiceItem?.ShowVoice(Voice);
    }

    /// <summary>A note played to its end: the next one plays when it follows it (UX-CHAT-106). UI thread.</summary>
    private void OnVoiceEnded(object? sender, long message)
    {
        var rows = Items.Select(item => item.Kind == EntryKind.Message ? item.Row : null).ToList();
        var next = VoiceQueue.Next(rows, rows.FindIndex(row => row?.Id == message));
        if (next >= 0) Items[next].PlayVoice();
    }

    public EngineMedia Media { get; }

    /// <summary>A download the user asked for failed: the error bar says why (UX-CHAT-34). Null text closes it.</summary>
    public event EventHandler<DownloadNotice>? DownloadNoticed;

    /// <summary>For the view's file opening, which logs only the file's type (SEC-LOG-01).</summary>
    public ILogger? Logger => _logger;

    /// <summary>The web link that shows <paramref name="item"/>'s place on the map chosen in Settings.</summary>
    public Uri? PlaceLink(MessageItemViewModel item) =>
        item.Place is { } place ? MapLinks.For(MapLinks.Parse(_settings?.GetValue<string>(MapLinks.SettingKey)), place.Latitude, place.Longitude) : null;

    /// <summary>
    /// The chat's photos and videos, oldest first, for the viewer (UX-CHAT-26): those that are here, and
    /// every one of an album's, here or not. The grid shows four (UX-CHAT-44), so the fifth and later
    /// could be seen only in the viewer, which showed only files that were here (d8 retest: "if there are
    /// more than 4 photos, then they never appear"). One not here shows its small picture and a download
    /// button there, or downloads by itself as in the chat.
    /// </summary>
    public IReadOnlyList<MessageItemViewModel> ViewerItems() =>
        Items.SelectMany(item => item.IsAlbum ? item.Members : item.Members.Where(member => member.IsHere))
            .Where(item => item.Row is { } row && EngineMedia.OpensInViewer(row.Kind))
            .ToList();

    /// <summary>A tile's place in its album, from 1, for the viewer's "2 of 3"; null outside an album.</summary>
    public (int At, int Of)? AlbumPlaceOf(MessageItemViewModel item)
    {
        if (ShownItemOf(item) is not { Album: { } album } || album.Items.Count < 2) return null;
        var at = album.Items.ToList().IndexOf(item);
        return at < 0 ? null : (at + 1, album.Items.Count);
    }

    /// <summary>The list's item that shows <paramref name="item"/>: its album for a tile, else itself (UX-CHAT-44).</summary>
    public MessageItemViewModel? ShownItemOf(MessageItemViewModel item) =>
        Items.Contains(item) ? item : item.Row is { } row ? Items.FirstOrDefault(shown => shown.IsAlbum && shown.Shows(row.Id)) : null;

    Task<byte[]?> IMessageItemHost.ReadPictureAsync(long message) => _engine.ReadThumbnailAsync(message);

    bool IMessageItemHost.DownloadsBySelf(MessageRow row) =>
        _settings is { } settings ? EngineMedia.DownloadsBySelf(row, (key, fallback) => settings.GetValue(key, fallback)) : EngineMedia.DownloadsBySelf(row.Kind);

    string? IMessageItemHost.VoicePicture(bool mine) => mine ? _avatars?.OwnPath : IsGroup ? null : PicturePath;

    Task<PersonPhoto?> IMessageItemHost.PersonPhotoAsync(string jid) => _avatars?.PersonAsync(jid) ?? Task.FromResult<PersonPhoto?>(null);

    void IMessageItemHost.OpenChat(long chat)
    {
        if (chat != ChatId) OpenAsked?.Invoke(this, chat);
    }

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
        if (EngineMedia.FailureText(row, error, Text) is { } words)
        {
            DownloadNoticed?.Invoke(this, new DownloadNotice(row.Id, Text("MediaDownloadUnavailableTitle"), words, EngineMedia.MayTryAgain(error)));
        }
    }

    /// <summary>The error bar's "Try again" for message <paramref name="message"/>, if it is still in the chat.</summary>
    public void TryDownloadAgain(long message) => Items.SelectMany(item => item.Members).FirstOrDefault(item => item.Row?.Id == message)?.TryAgain();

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

    /// <summary>A contact card's "Message" asked for chat N (C3c): the page opens it from the list.</summary>
    public event EventHandler<long>? OpenAsked;

    /// <summary>The chat on screen is about to change or close: what is shown over it closes (the viewer).</summary>
    public event EventHandler? ChatLeaving;

    /// <summary>The list changed in place: bubbles came, changed or went (a disappearing message ended).</summary>
    public event EventHandler? ItemsSynced;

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

    /// <summary>A group's members, saved names first; "Name (You)" in the chat with oneself; else empty.</summary>
    [ObservableProperty] public partial string Subtitle { get; private set; } = string.Empty;

    [ObservableProperty] public partial string Initials { get; private set; } = string.Empty;

    /// <summary>A verified business: the blue badge after the title (UX-CHAT-61).</summary>
    [ObservableProperty] public partial bool IsVerified { get; private set; }

    /// <summary>Messages disappear: the timer's cut-out on the header's photo, as the row has it (UX-CHAT-84).</summary>
    [ObservableProperty] public partial bool HasTimer { get; private set; }

    [ObservableProperty] public partial string ColorSeed { get; private set; } = string.Empty;

    /// <summary>The chat's profile photo, as its row in the list has it (C3b).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGroupGlyph))]
    public partial string? PicturePath { get; private set; }

    /// <summary>The group glyph only without a photo: PersonPicture prefers the glyph (C3b retest).</summary>
    public bool ShowsGroupGlyph => IsGroup && PicturePath is null;

    private ChatItemViewModel? _followed;

    /// <summary>The header shows the photo the chat's row has, also when it comes later.</summary>
    private void Follow(ChatItemViewModel? chat)
    {
        if (_followed is not null) _followed.PropertyChanged -= OnFollowedChanged;
        _followed = chat;
        PicturePath = chat?.PicturePath;
        IsVerified = chat?.IsVerified ?? false;
        HasTimer = chat?.HasTimer ?? false;
        if (chat is not null) chat.PropertyChanged += OnFollowedChanged;
    }

    private void OnFollowedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatItemViewModel.PicturePath)) PicturePath = _followed?.PicturePath;
        // A name or number that came while the chat is open shows in the header too (C3b retest 3).
        else if (e.PropertyName == nameof(ChatItemViewModel.Title)) Title = _followed?.Title ?? Title;
        else if (e.PropertyName == nameof(ChatItemViewModel.Initials)) Initials = _followed?.Initials ?? Initials;
        else if (e.PropertyName == nameof(ChatItemViewModel.IsVerified)) IsVerified = _followed?.IsVerified ?? false;
        else if (e.PropertyName == nameof(ChatItemViewModel.HasTimer)) HasTimer = _followed?.HasTimer ?? false;
        else if (e.PropertyName == nameof(ChatItemViewModel.Writing) && _followed is { } followed) Composer.WritingChanged(followed.Id, followed.Writing);
        else if (e.PropertyName == nameof(ChatItemViewModel.PersonLine) && _followed is { IsGroup: false } chat) Subtitle = chat.PersonLine;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGroupGlyph))]
    public partial bool IsGroup { get; private set; }

    /// <summary>Reading the first page has taken longer than 500 ms (UX-CHAT-28).</summary>
    [ObservableProperty] public partial bool ShowRing { get; private set; }

    [ObservableProperty] public partial bool IsLoadingOlder { get; private set; }

    /// <summary>
    /// The ring above the messages: only when an older page takes longer than <see cref="RingDelay"/>
    /// (C4 retest 2: a ring flashed at the top as chats opened, for a page read in a few ms).
    /// </summary>
    [ObservableProperty] public partial bool ShowOlderRing { get; private set; }

    /// <summary>
    /// The opened chat's first screen has been drawn, or there is nothing to draw. Until then a narrow
    /// window keeps the list on screen, and the chat comes in at once with drill in (UX-MOTION-02).
    /// Set by the view; false from the start of each open.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    public partial bool FirstScreenShown { get; set; }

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

    /// <summary>A narrow window shows the chat alone, with the title bar's Back (UX-SHELL-10). Set by the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowDetail))]
    public partial bool ShowBack { get; set; }

    /// <summary>A contact card's "Message" opened this chat: Back goes to the one before (C3c). Set by the list.</summary>
    [ObservableProperty]
    public partial bool CanGoBackToChat { get; set; }

    /// <summary>The list shows beside the chat, or alone in a narrow window while no chat is open (C2 test).</summary>
    public bool ShowList => !ShowBack || HasNoChat || !FirstScreenShown;

    public bool ShowDetail => !ShowBack || HasChat;

    /// <summary>The chat a press on its row started reading, the read, when the press came, and whether it was kept open.</summary>
    private (long Chat, Task Reading, long PressedAt, long ReadAt, bool Kept)? _pressed;

    /// <summary>
    /// A press longer ago than this is not the click's: its chat is read again, for where it is read now
    /// and who is in it. A click is a fraction of that.
    /// </summary>
    private const double PressKeptMs = 2000;

    /// <summary>
    /// A mouse or pen press on <paramref name="chat"/>'s row: its read starts now, and the click, on the
    /// release, waits for it instead of starting its own (C5 follow-up). Reading opens nothing: it marks
    /// nothing read and shows nothing. The chat is kept as an open one would be (PERF-MEM-01). UI thread.
    /// </summary>
    public void Prepare(ChatItemViewModel chat)
    {
        if (chat.Id == ChatId || _pressed is { } earlier && earlier.Chat == chat.Id && System.Diagnostics.Stopwatch.GetElapsedTime(earlier.PressedAt).TotalMilliseconds < PressKeptMs) return;
        var kept = _open.Any(open => open.Chat == chat.Id && open.IsOpen);
        var store = Keep(chat.Id);
        var pressedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var reading = ReadPressedAsync(store);
        _pressed = (chat.Id, reading, pressedAt, 0, kept);
        // A press that isn't a click: its read ends unseen, a failure only logged.
        _ = reading.ContinueWith(task => _logger?.LogWarning("Reading a pressed chat failed: {Error}", (task.Exception?.InnerException as EngineException)?.Error),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private async Task ReadPressedAsync(ConversationStore store)
    {
        await store.OpenAsync();
        if (_pressed is { } pressed && pressed.Chat == store.Chat) _pressed = pressed with { ReadAt = System.Diagnostics.Stopwatch.GetTimestamp() };
    }

    /// <summary>The read a press started for <paramref name="chat"/> just now, once; null when none did.</summary>
    private (Task Reading, bool Kept)? TakePressed(long chat)
    {
        if (_pressed is not { } pressed) return null;
        _pressed = null;
        var since = (long)System.Diagnostics.Stopwatch.GetElapsedTime(pressed.PressedAt).TotalMilliseconds;
        if (pressed.Chat != chat || since > PressKeptMs) return null;
        var done = pressed.Reading.IsCompleted;
        var readMs = done && pressed.ReadAt != 0 ? (long)System.Diagnostics.Stopwatch.GetElapsedTime(pressed.PressedAt, pressed.ReadAt).TotalMilliseconds : since;
        PerfProbe.ChatPressOpened(since, done, readMs);
        return (pressed.Reading, pressed.Kept);
    }

    /// <summary>Shows <paramref name="chat"/>; keeps the last few chats open (PERF-MEM-01).</summary>
    public async Task ShowAsync(ChatItemViewModel chat)
    {
        if (chat.Id == ChatId) return;
        if (ChatId != 0) ChatLeaving?.Invoke(this, EventArgs.Empty);
        var row = chat.Row;
        FirstScreenShown = false;
        ChatId = chat.Id;
        Title = chat.Title;
        Initials = chat.Initials;
        ColorSeed = chat.ColorSeed;
        Follow(chat);
        // The draft typed here last shows at once; the core's comes with the open (D1).
        Composer.Show(chat.Id, chat.Writing);
        IsGroup = chat.IsGroup;
        Subtitle = chat.IsGroup ? string.Empty : chat.PersonLine;
        // Its person's "typing…" comes while it is open (D2).
        _presence?.ChatOpen(chat.Id);
        // Its notifications go once it is open (UX-NOTIF-06, D5a).
        _notifications?.Opened(chat.Id);
        ShowTyping();
        NewCount = 0;
        IsLoadingOlder = false;
        ShowOlderRing = false;
        ResetOlder(row);
        // Read only once the view says the newest is in view (UX-CHAT-13), after it scrolled.
        IsAtBottom = false;
        // One note plays at a time, and only in the chat on screen (plan C3).
        Voice?.Stop();
        _voiceItem = null;
        CloseInfo();
        Items = [];
        _downloading.Clear();
        _context = new ConversationContext(chat.IsGroup, TimeZoneInfo.Local, DateOnly.FromDateTime(DateTime.Now));

        _store?.SetActive(false);
        _awaySince = null;
        _lineAgain = null;
        var pressed = TakePressed(chat.Id);
        var kept = pressed?.Kept ?? _open.Any(open => open.Chat == chat.Id && open.IsOpen);
        var store = Keep(chat.Id);
        _store = store;
        ShowPins();

        PerfLog.BeginChatOpen();
        PerfProbe.ChatOpenStarted();
        PerfProbe.WatchUiThread(_dispatcher.Enqueue);
        var reading = System.Diagnostics.Stopwatch.GetTimestamp();
        _ = ShowRingLaterAsync(store);
        try
        {
            await (pressed?.Reading ?? store.OpenAsync());
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Opening a chat failed: {Error}", ex.Error);
        }
        // UX-CHAT-11: a slow read must not fill another chat that opened meanwhile.
        if (!ReferenceEquals(store, _store)) return;
        ShowRing = false;
        if (!store.IsOpen)
        {
            FirstScreenShown = true;
            return;
        }

        Subtitle = row.Kind == ChatKind.Person ? chat.PersonLine : MessageText.MemberLine(store.Members, Text);
        Composer.DraftRead(chat.Id, store.Draft, store.DraftQuoted);
        var building = System.Diagnostics.Stopwatch.GetTimestamp();
        var items = Build(store).Select(NewItem).ToList();
        // A link card's picture goes across the top or beside the words by its own sides, so a bubble
        // without it would change height after the first frame (C4 retest 2: bubbles dropped as the chat
        // slid in). The small pictures are in the store: a few ms.
        var built = System.Diagnostics.Stopwatch.GetTimestamp();
        var preload = items.Skip(Math.Max(0, items.Count - PicturesBeforeShowing)).Where(item => item.LayoutNeedsPicture).ToList();
        if (preload.Count > 0)
        {
            await Task.WhenAll(preload.Select(item => item.PreloadPictureAsync()));
            if (!ReferenceEquals(store, _store)) return;
        }
        var pictures = (long)System.Diagnostics.Stopwatch.GetElapsedTime(built).TotalMilliseconds;
        Items = new ObservableCollection<MessageItemViewModel>(items);
        ShowPins();
        PerfProbe.ChatOpenBuilt((long)System.Diagnostics.Stopwatch.GetElapsedTime(reading, building).TotalMilliseconds,
            (long)System.Diagnostics.Stopwatch.GetElapsedTime(building, built).TotalMilliseconds, Items.Count,
            Items.Count(item => item.HasPicture && !item.IsVideo), Items.Count(item => item.IsVideo), kept, preload.Count, pictures);
        PerfLog.ChatOpenSource("engine", Items.Count);
        PerfLog.EndChatOpen();
        if (!_memoryNoted)
        {
            _memoryNoted = true;
            PerfLog.MemorySnapshot("after-engine-chat-open");
        }
        if (Items.Count == 0) FirstScreenShown = true;
        ScrollRequested?.Invoke(this, Items.FirstOrDefault(item => item.Kind == EntryKind.Unread));
        ShowOlder();
        store.SetActive(true);
    }

    /// <summary>No chat shown, as after Back in a narrow window.</summary>
    public void Close()
    {
        if (ChatId != 0) ChatLeaving?.Invoke(this, EventArgs.Empty);
        Follow(null);
        _awaySince = null;
        _lineAgain = null;
        Composer.Leave();
        CloseInfo();
        _presence?.ChatOpen(0);
        Voice?.Stop();
        _voiceItem = null;
        _store?.SetActive(false);
        _store = null;
        ChatId = 0;
        ShowPins();
        ShowTyping();
        Items = [];
        NewCount = 0;
    }

    /// <summary>Reads the page above the oldest message, when the user nears the top (UX-CHAT-11).</summary>
    public async Task LoadOlderAsync()
    {
        if (_store is not { IsOpen: true, HasOlder: true } store || IsLoadingOlder) return;
        IsLoadingOlder = true;
        _ = ShowOlderRingLaterAsync(store);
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
            if (ReferenceEquals(store, _store))
            {
                IsLoadingOlder = false;
                ShowOlderRing = false;
                ShowOlder();
            }
        }
    }

    private async Task ShowOlderRingLaterAsync(ConversationStore store)
    {
        await Task.Delay(RingDelay).ConfigureAwait(false);
        _dispatcher.Enqueue(() => ShowOlderRing = ReferenceEquals(store, _store) && IsLoadingOlder);
    }

    /// <summary>
    /// The main window's activation, for marking read (UX-CHAT-13): minimised, behind another window or
    /// hidden, nothing new is read. Back in front, what came meanwhile gets the unread line above it, as a
    /// chat that opens with unread messages (UX-CHAT-114), and is read once the newest shows.
    /// </summary>
    public void SetWindowActive(bool active)
    {
        _windowActive = active;
        if (!active)
        {
            // The window may be closed next: what was typed is kept (D1).
            _ = Composer.SaveNowAsync();
            _awaySince = IsAtBottom && _store is { IsOpen: true } open && open.Rows() is { Count: > 0 } rows ? rows[^1].Place : null;
            return;
        }
        if (_awaySince is { } since && _store is { IsOpen: true } store)
        {
            _awaySince = null;
            var came = store.Rows().Count(row => row.Place > since && !row.IsMine && !ConversationLayout.IsNotice(row));
            if (came > 0)
            {
                _lineAgain = (since, came);
                Sync();
                // The view shows the line, and asks for the read once it has scrolled (MarkReadIfSeen).
                UnreadLineMoved?.Invoke(this, Items.FirstOrDefault(item => item.Kind == EntryKind.Unread));
                return;
            }
        }
        _ = MarkReadIfSeenAsync();
    }

    /// <summary>The unread line moved to what came while the window was away (UX-CHAT-114); the view shows it.</summary>
    public event EventHandler<MessageItemViewModel?>? UnreadLineMoved;

    /// <summary>The view settled after showing the moved unread line: read now if the newest shows.</summary>
    public void MarkReadIfSeen() => _ = MarkReadIfSeenAsync();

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
        if (KeyedListSync.Apply(Items, Build(store), item => item.Key, entry => entry.Key, NewItem, (item, entry) => item.Update(entry, context)))
        {
            ItemsSynced?.Invoke(this, EventArgs.Empty);
        }
        ShowPins();
        RefreshInfo();
        _ = MarkReadIfSeenAsync();
    }

    private IReadOnlyList<ConversationEntry> Build(ConversationStore store) =>
        ConversationLayout.Build(store.Rows(), _lineAgain?.Read ?? store.ReadAtOpen, _lineAgain?.Unread ?? store.UnreadAtOpen, !store.HasOlder, _context.Zone);

    private MessageItemViewModel NewItem(ConversationEntry entry) => new(entry, _context, this);
}

/// <summary>
/// What the error bar says about a download, or null words to close it (UX-CHAT-34), and whether it
/// offers "Try again".
/// </summary>
public sealed record DownloadNotice(long Message, string? Title, string? Text, bool MayTryAgain = false);
