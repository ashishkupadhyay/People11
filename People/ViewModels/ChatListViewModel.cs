using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using People.Core.Interfaces;
using People.Core.Interfaces.Repositories;
using People.Core.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace People.ViewModels;

public partial class ChatListViewModel : ViewModelBase
{
    public ObservableCollection<Chat> Chats { get; } = new();
    public ObservableCollection<Contact> FilteredContacts { get; } = new();
    private readonly List<Contact> _allContacts = new();
    private readonly object _contactsLock = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnboardingActive))]
    public partial bool IsWelcomeVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnboardingActive))]
    public partial bool IsQrLinkVisible { get; set; }

    partial void OnIsQrLinkVisibleChanged(bool value)
    {
        if (!value)
        {
            StopQrCountdown();
        }
    }

    public bool IsOnboardingActive => IsWelcomeVisible || IsQrLinkVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQrCodeBytes))]
    public partial byte[]? QrCodeBytes { get; set; }

    public bool HasQrCodeBytes => QrCodeBytes != null && QrCodeBytes.Length > 0;

    [ObservableProperty]
    public partial string QrRefreshCountdownText { get; set; } = string.Empty;

    private System.Threading.Timer? _qrCountdownTimer;
    private int _qrSecondsRemaining = 60;
    private const int FirstQrLifetimeSeconds = 60;
    private const int SubsequentQrLifetimeSeconds = 20;
    private bool _isFirstQrInSession = true;
    private int _stalledRefreshSeconds = 0;
    private bool _isRefreshingSession = false;

    public event EventHandler? RequestSlideToQr;
    public event EventHandler? RequestDrillInToSync;
    public event EventHandler? RequestDrillInToMain;

    [ObservableProperty]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBlockingError))]
    [NotifyPropertyChangedFor(nameof(HasNonBlockingError))]
    public partial bool HasError { get; set; }

    public bool HasBlockingError => HasError && Chats.Count == 0;
    public bool HasNonBlockingError => HasError && Chats.Count > 0;

    /// <summary>
    /// The connection has been down for <see cref="OfflineNoticeDelay"/>: the chat list shows a quiet
    /// "Connecting…" bar until WhatsApp is connected again (REL-SYNC-04, Ashish 2026-12-16). Not
    /// closable, no timeout. Short drops (the log shows many of about 1 s) never show it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOfflineNotice))]
    public partial bool IsConnectionLost { get; set; }

    /// <summary>The error bar wins when both apply; the first-run screens show neither.</summary>
    public bool ShowOfflineNotice => IsConnectionLost && !HasError;

    internal static readonly TimeSpan OfflineNoticeDelay = TimeSpan.FromSeconds(5);
    private CancellationTokenSource? _offlineNoticeCts;

    /// <summary>Starts the delay before the offline bar, once per drop. UI thread only.</summary>
    private void StartOfflineNoticeDelay()
    {
        if (_offlineNoticeCts != null || IsConnectionLost) return;
        var cts = new CancellationTokenSource();
        _offlineNoticeCts = cts;
        _ = Task.Delay(OfflineNoticeDelay, cts.Token).ContinueWith(_ => _dispatcherService.Enqueue(() =>
        {
            if (cts.IsCancellationRequested) return;
            _offlineNoticeCts = null;
            if (_provider.ConnectionState != ConnectionState.Connected && !IsWelcomeVisible && !IsQrLinkVisible && !IsInitialSyncing)
            {
                IsConnectionLost = true;
                _logger?.LogInformation("Chat list: offline bar shown.");
            }
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    /// <summary>Connected again, or a state where the bar doesn't belong. UI thread only.</summary>
    private void ClearOfflineNotice()
    {
        _offlineNoticeCts?.Cancel();
        _offlineNoticeCts = null;
        if (IsConnectionLost)
        {
            IsConnectionLost = false;
            _logger?.LogInformation("Chat list: offline bar hidden, connected again.");
        }
    }

    partial void OnHasErrorChanged(bool value) => OnPropertyChanged(nameof(ShowOfflineNotice));

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    /// <summary>
    /// A7 (UI/UX audit 2026-12-15): never the exception's own text, which is often English library
    /// text with codes (UX-LOC-13); the exception goes to the log only.
    /// </summary>
    private static string ConnectionErrorText => People.Helpers.AppStrings.Get("ConnectionErrorCantReach");

    [ObservableProperty]
    public partial bool IsSyncing { get; set; }

    [ObservableProperty]
    public partial int SyncProgress { get; set; }

    [ObservableProperty]
    public partial bool IsSyncIndeterminate { get; set; } = true;

    partial void OnSyncProgressChanged(int value)
    {
        IsSyncIndeterminate = value <= 0;
    }

    [ObservableProperty]
    public partial string SyncStatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsInitialSyncing { get; set; }

    [ObservableProperty]
    public partial int InitialSyncProgress { get; set; } = 5;

    [ObservableProperty]
    public partial bool IsInitialSyncIndeterminate { get; set; } = false;

    partial void OnInitialSyncProgressChanged(int value)
    {
        IsInitialSyncIndeterminate = false;
    }

    [ObservableProperty]
    public partial string InitialSyncText { get; set; } = "Downloading recent messages";

    private readonly IMessagingProvider _provider;
    private readonly IDispatcherService _dispatcherService;
    private readonly ISettingsService _settingsService;
    private readonly IChatRepository? _chatRepository;
    // Sync screen and chat list timings only, never chat names or content (SEC-LOG-01).
    private readonly ILogger<ChatListViewModel>? _logger;
    private readonly People.Core.Helpers.DeletedMessages? _deletedMessages;
    private readonly System.Diagnostics.Stopwatch _syncBarTimer = new();
    private readonly Dictionary<string, string> _contactNamesByPhoneDigits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _contactNamesById = new(StringComparer.OrdinalIgnoreCase);
    private int _isLoadingChats;
    private volatile bool _needsReloadChats;
    private System.Threading.Timer? _syncWatchdogTimer;
    private DateTimeOffset _initialSyncStartTime = DateTimeOffset.MinValue;
    private DateTimeOffset _chatUpdateFirstPending = DateTimeOffset.MinValue;
    private readonly DateTimeOffset _sessionStartUtc = DateTimeOffset.UtcNow;
    private readonly HashSet<string> _notifiedMessageIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _notifiedMessageOrder = new();
    private const int MaxNotifiedMessageIds = 200;

    public event EventHandler? RequestCloseDetail;

    public ChatListViewModel(
        IMessagingProvider provider, 
        IDispatcherService dispatcherService,
        ISettingsService settingsService,
        IChatRepository? chatRepository = null,
        ILogger<ChatListViewModel>? logger = null,
        People.Core.Helpers.DeletedMessages? deletedMessages = null)
    {
        _deletedMessages = deletedMessages;
        _provider = provider;
        _dispatcherService = dispatcherService;
        _settingsService = settingsService;
        _chatRepository = chatRepository;
        _logger = logger;

        _settingsService.SettingChanged += OnSettingChanged;
        _provider.ConnectionStateChanged += OnConnectionStateChanged;
        _provider.ChatUpdated += OnChatUpdated;
        _provider.MessageReceived += OnMessageReceived;

        if (_provider is IWhatsAppProvider waProvider)
        {
            bool isAuth = waProvider.IsAuthenticated;
            if (!isAuth)
            {
                IsWelcomeVisible = true;
                IsQrLinkVisible = false;
            }
            else
            {
                // Synchronously preload cached chats so Chats is populated BEFORE page render
                PreloadCachedChats();
                _ = Task.Run(RebuildContactsAsync);
            }

            waProvider.QrCodeReceived += OnQrCodeReceived;
            waProvider.SyncProgressChanged += OnSyncProgressChanged;
            waProvider.ChatMarkedRead += OnChatMarkedRead;
            waProvider.ChatPictureUpdated += OnChatPictureUpdated;
            _ = ConnectAndAuthenticateAsync(waProvider);
        }
        else
        {
            PreloadCachedChats();
            _ = Task.Run(RebuildContactsAsync);
            LoadMockData();
        }
    }

    private void PreloadCachedChats()
    {
        try
        {
            if (_provider is IWhatsAppProvider waProvider && waProvider.IsAuthenticated)
            {
                var cached = waProvider.GetCachedChats();
                if (cached.Count > 0)
                {
                    var valid = cached.Where(c => !string.IsNullOrWhiteSpace(c.Id)).ToList();
                    foreach (var c in valid)
                    {
                        c.Title = ResolveChatTitle(c);
                    }
                    var sorted = valid.OrderByDescending(c => c.LastMessageTime).ToList();

                    // Preload viewport batch immediately so ListView renders fully with stacking animation
                    var viewportBatch = sorted.Take(25).ToList();
                    foreach (var c in viewportBatch)
                    {
                        Chats.Add(c);
                    }

                    // Schedule remaining chats so initial launch and window presentation are never stalled
                    if (sorted.Count > 25)
                    {
                        var remaining = sorted.Skip(25).ToList();
                        _dispatcherService.Enqueue(() =>
                        {
                            foreach (var c in remaining)
                            {
                                Chats.Add(c);
                            }
                        });
                    }
                }
            }
        }
        catch { }
    }

    private async Task ConnectAndAuthenticateAsync(IWhatsAppProvider provider)
    {
        bool isAuth = provider.IsAuthenticated;

        if (isAuth)
        {
            // Already authenticated: show chat list directly and actively sync recent messages below Search chats
            _dispatcherService.Enqueue(() =>
            {
                IsWelcomeVisible = false;
                IsQrLinkVisible = false;
                IsConnecting = false;
                HasError = false;
                ErrorMessage = string.Empty;
                IsSyncing = true;
                SyncStatusText = "Downloading recent messages";
                SyncProgress = 5;
                _syncBarTimer.Restart();
                _logger?.LogInformation("Chat list: sync bar shown at launch.");
            });

            _ = LoadChatsAsync();

            try
            {
                await provider.ConnectAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Connecting to WhatsApp at launch failed");
                _dispatcherService.Enqueue(() =>
                {
                    IsSyncing = false;
                    HasError = true;
                    ErrorMessage = ConnectionErrorText;
                });
            }

            await LoadChatsAsync();
            return;
        }

        // First app launch / unauthenticated: Show Welcome screen first
        _dispatcherService.Enqueue(() =>
        {
            IsWelcomeVisible = true;
            IsQrLinkVisible = false;
            IsConnecting = false;
            HasError = false;
            ErrorMessage = string.Empty;
            QrCodeBytes = null;
        });

        // Pre-connect WebSocket in background so it's ready when user taps "Get started"
        try
        {
            await provider.ConnectAsync();
        }
        catch { }
    }

    [RelayCommand]
    public async Task StartLinkingAsync()
    {
        IsWelcomeVisible = false;
        IsQrLinkVisible = true;
        _isFirstQrInSession = true;
        _stalledRefreshSeconds = 0;
        _isRefreshingSession = false;
        RequestSlideToQr?.Invoke(this, EventArgs.Empty);

        if (HasQrCodeBytes)
        {
            StartQrCountdown(FirstQrLifetimeSeconds);
        }

        if (_provider is IWhatsAppProvider waProvider)
        {
            try
            {
                if (_provider.ConnectionState != ConnectionState.Connected)
                {
                    await _provider.ConnectAsync();
                }
                await waProvider.AuthenticateAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Connecting to WhatsApp for sign-in failed");
                _dispatcherService.Enqueue(() =>
                {
                    HasError = true;
                    ErrorMessage = ConnectionErrorText;
                });
            }
        }
    }

    public void PrepareForReauthentication()
    {
        _dispatcherService.Enqueue(() =>
        {
            StopQrCountdown();
            _syncWatchdogTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            _completingInitialSync = 0;
            _isFirstQrInSession = true;
            _stalledRefreshSeconds = 0;
            _isRefreshingSession = false;
            IsWelcomeVisible = true;
            IsQrLinkVisible = false;
            IsConnecting = false;
            HasError = false;
            ClearOfflineNotice();
            ErrorMessage = string.Empty;
            QrCodeBytes = null;
            IsSyncing = false;
            IsInitialSyncing = false;
            InitialSyncProgress = 5;
            InitialSyncText = "Downloading recent messages";
            SyncStatusText = string.Empty;
            Chats.Clear();
            _allMasterChats.Clear();
            lock (_contactsLock) { _allContacts.Clear(); }
            FilteredContacts.Clear();
            lock (_contactNamesById) { _contactNamesById.Clear(); }
            lock (_contactNamesByPhoneDigits) { _contactNamesByPhoneDigits.Clear(); }
            UpdateTrayUnreadBadge();

            var convVm = App.Current.Services.GetService<ConversationViewModel>();
            convVm?.CancelLoading();
            if (convVm != null)
            {
                convVm.CurrentChat = null;
                convVm.Messages.Clear();
            }
        });
    }

    [RelayCommand]
    private async Task RetryConnectAsync()
    {
        if (_provider is IWhatsAppProvider waProvider)
        {
            await waProvider.DisconnectAsync();
            await ConnectAndAuthenticateAsync(waProvider);
        }
    }

    /// <summary>
    /// Testing (demo) mode fakes a signed-in account with sample data. It exists only in Debug
    /// builds (plan-01 §5, SEC-REL-01).
    /// </summary>
#if DEBUG
    public bool IsTestingModeAvailable => true;
#else
    public bool IsTestingModeAvailable => false;
#endif

    [RelayCommand]
    private async Task UseTestingModeAsync()
    {
#if DEBUG
        _settingsService.SetValue("WhatsAppTestingMode", true);
#endif
        await Task.CompletedTask;
    }

    private void OnSettingChanged(object? sender, string key)
    {
        if (key == "WhatsAppTestingMode")
        {
            _dispatcherService.Enqueue(async () =>
            {
                await HandleTestingModeToggledAsync();
            });
        }
        else if (key == "ShowUnreadBadge")
        {
            _dispatcherService.Enqueue(UpdateTrayUnreadBadge);
        }
    }

    private async Task HandleTestingModeToggledAsync()
    {
        bool isTesting = _settingsService.GetValue<bool>("WhatsAppTestingMode", false);
        if (_provider is IWhatsAppProvider waProvider)
        {
            if (isTesting)
            {
                // Testing mode enabled: disconnect live client, clear overlays and load test chats
                try { await waProvider.DisconnectAsync(); } catch { }

                IsWelcomeVisible = false;
                IsQrLinkVisible = false;
                IsInitialSyncing = false;
                IsSyncing = false;
                IsConnecting = false;
                HasError = false;
                ErrorMessage = string.Empty;

                Chats.Clear();
                RequestCloseDetail?.Invoke(this, EventArgs.Empty);

                await LoadChatsAsync();
            }
            else
            {
                // Testing mode disabled: check if real authenticated session exists
                bool isAuth = await Task.Run(() => waProvider.IsAuthenticated);

                Chats.Clear();
                RequestCloseDetail?.Invoke(this, EventArgs.Empty);

                if (isAuth)
                {
                    // Live session exists: reconnect real client and load real chats
                    await ConnectAndAuthenticateAsync(waProvider);
                }
                else
                {
                    // No live session: tear down immediately to unauthenticated Welcome screen
                    IsConnecting = false;
                    HasError = false;
                    ErrorMessage = string.Empty;
                    QrCodeBytes = null;
                    IsSyncing = false;
                    IsInitialSyncing = false;
                    IsWelcomeVisible = true;
                    IsQrLinkVisible = false;

                    try { await waProvider.DisconnectAsync(); } catch { }
                    _ = Task.Run(() => waProvider.ConnectAsync());
                }
            }
        }
    }

    private DateTimeOffset _lastInitialSyncActivity = DateTimeOffset.MinValue;
    private int _completingInitialSync;

    // Avatars are fetched while the sync screen waits for the recent history, so they don't add
    // their own wait at the end (sync screen option 1). 0 = not started, 1 = running or done.
    private int _avatarPrefetchStarted;
    private Task? _initialAvatarPrefetch;
    private const double AvatarPrefetchDelaySeconds = 8;

    // The bridge holds the sync open until the phone's recent history is in, and gives up itself
    // after 60 s without a chunk. This cap is only for a bridge that never answers.
    private const double InitialSyncHardLimitSeconds = 300;

    private void StartSyncWatchdog()
    {
        var now = DateTimeOffset.UtcNow;
        _initialSyncStartTime = now;
        _lastInitialSyncActivity = now;
        _completingInitialSync = 0;
        Volatile.Write(ref _avatarPrefetchStarted, 0);
        _initialAvatarPrefetch = null;
        _syncWatchdogTimer?.Dispose();
        _syncWatchdogTimer = new System.Threading.Timer(OnSyncWatchdogTick, null, 4000, 1500);
    }

    private void ResetSyncWatchdog()
    {
        if (IsInitialSyncing)
        {
            _lastInitialSyncActivity = DateTimeOffset.UtcNow;
        }
    }

    private void OnSyncWatchdogTick(object? state)
    {
        if (!IsInitialSyncing)
        {
            _syncWatchdogTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        if (_provider is IWhatsAppProvider waProvider)
        {
            var (nativeSyncing, _) = waProvider.GetNativeSyncStatus();
            if (nativeSyncing)
            {
                _lastInitialSyncActivity = DateTimeOffset.UtcNow;
            }
        }

        var idleSec = (DateTimeOffset.UtcNow - _lastInitialSyncActivity).TotalSeconds;
        var totalSec = (DateTimeOffset.UtcNow - _initialSyncStartTime).TotalSeconds;

        if (totalSec >= AvatarPrefetchDelaySeconds && Volatile.Read(ref _completingInitialSync) == 0)
        {
            StartInitialAvatarPrefetch();
        }

        // Trust Rust's sync progress monitor; only act as a 25 s idle / 5 min emergency stall guard.
        bool nativeIdleLongEnough = _provider is not IWhatsAppProvider wp || !wp.GetNativeSyncStatus().IsSyncing;
        if ((nativeIdleLongEnough && idleSec >= 25.0 && totalSec >= 30.0) || totalSec >= InitialSyncHardLimitSeconds)
        {
            if (Volatile.Read(ref _completingInitialSync) == 0)
            {
                _logger?.LogInformation(
                    "Sync screen: watchdog finishing the initial sync after {TotalSeconds:F0} s ({IdleSeconds:F0} s idle, bridge syncing: {BridgeSyncing}).",
                    totalSec, idleSec, !nativeIdleLongEnough);
            }
            CompleteInitialSync();
        }
    }

    /// <summary>
    /// Starts fetching avatars for the chats the first history chunk brought, while the sync
    /// screen waits for the rest. Tried again on a later tick if no chats are in yet.
    /// </summary>
    private void StartInitialAvatarPrefetch()
    {
        if (_provider is not IWhatsAppProvider waProvider
            || Interlocked.CompareExchange(ref _avatarPrefetchStarted, 1, 0) != 0)
        {
            return;
        }

        _initialAvatarPrefetch = Task.Run(async () =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var chats = await _provider.GetChatsAsync().ConfigureAwait(false);
                if (chats.Count == 0)
                {
                    Volatile.Write(ref _avatarPrefetchStarted, 0);
                    return;
                }

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                await waProvider.RefreshMissingProfilePicturesAsync(chats, cts.Token).ConfigureAwait(false);
                _logger?.LogInformation(
                    "Sync screen: avatars for {Count} chats fetched during the download in {Ms} ms.",
                    chats.Count, timer.ElapsedMilliseconds);
            }
            catch (OperationCanceledException)
            {
                _logger?.LogInformation("Sync screen: avatar fetch during the download stopped at its 90 s limit.");
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Sync screen: avatar fetch during the download failed.");
            }
        });
    }

    private void CompleteInitialSync()
    {
        if (Interlocked.CompareExchange(ref _completingInitialSync, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            // Each step is timed so a stuck sync screen shows in the log where it stopped.
            var total = System.Diagnostics.Stopwatch.StartNew();
            var step = System.Diagnostics.Stopwatch.StartNew();
            void LogStep(string name)
            {
                _logger?.LogInformation("Sync screen: {Step} took {Ms} ms.", name, step.ElapsedMilliseconds);
                step.Restart();
            }
            // Each step is best effort and gets a time limit. A step that outlives it keeps
            // running in the background while the sync screen moves on, so a slow or stuck bridge
            // call can't hold the screen (the 2026-12-10 retest waited here for over 5 minutes).
            async Task RunStep(string name, Func<Task> work, TimeSpan limit)
            {
                var task = Task.Run(work);
                try
                {
                    await task.WaitAsync(limit);
                }
                catch (TimeoutException)
                {
                    _logger?.LogWarning("Sync screen: {Step} is still running after {Seconds:F0} s; moving on.", name, limit.TotalSeconds);
                    _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                }
                catch (OperationCanceledException)
                {
                    // The step stopped at its own time limit.
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Sync screen: {Step} failed.", name);
                }
                LogStep(name);
            }
            _logger?.LogInformation("Sync screen: finishing the initial sync.");
            try
            {
                _syncWatchdogTimer?.Change(Timeout.Infinite, Timeout.Infinite);

                await _dispatcherService.EnqueueAsync(() =>
                {
                    if (!IsInitialSyncing) return;
                    InitialSyncText = "Downloading recent messages";
                    InitialSyncProgress = Math.Max(InitialSyncProgress, 80);
                });
                LogStep("UI update");

                // 1. Finish contacts (Windows + WhatsApp) before populating chat titles
                await RunStep("contacts", RebuildContactsAsync, TimeSpan.FromSeconds(15));

                await _dispatcherService.EnqueueAsync(() =>
                {
                    if (IsInitialSyncing)
                        InitialSyncProgress = Math.Max(InitialSyncProgress, 84);
                });

                // 2. Populate and sort chats on the UI thread before leaving sync screen
                await RunStep("chat list", () => LoadChatsAsync(triggerAvatarRefresh: false), TimeSpan.FromSeconds(15));

                List<Chat> sortedSnapshot = new();
                await _dispatcherService.EnqueueAsync(() =>
                {
                    if (IsInitialSyncing)
                        InitialSyncProgress = Math.Max(InitialSyncProgress, 88);
                    sortedSnapshot = Chats.ToList();
                });
                LogStep("UI update");

                // 3. Cache initial group and recent chat profile pictures (bounded to 25s). Most were
                // fetched during the download; let a fetch still running finish first, then pick up
                // chats that arrived after it started.
                if (_initialAvatarPrefetch is { IsCompleted: false } prefetch)
                {
                    await RunStep("avatars from the download", () => prefetch, TimeSpan.FromSeconds(10));
                }
                if (_provider is IWhatsAppProvider waPicProvider && sortedSnapshot.Count > 0)
                {
                    await RunStep("profile pictures", async () =>
                    {
                        using var avatarCts = new CancellationTokenSource(25000);
                        await waPicProvider.RefreshMissingProfilePicturesAsync(sortedSnapshot, avatarCts.Token);
                    }, TimeSpan.FromSeconds(27));

                    await _dispatcherService.EnqueueAsync(() =>
                    {
                        if (IsInitialSyncing)
                            InitialSyncProgress = Math.Max(InitialSyncProgress, 93);
                    });

                    // 4. Prewarm synced conversations' messages and reactions in RAM + DB before leaving download screen
                    await RunStep("recent messages", async () =>
                    {
                        using var prewarmCts = new CancellationTokenSource(15000);
                        await waPicProvider.PrewarmTopMemoryCachesAsync(sortedSnapshot, Math.Min(sortedSnapshot.Count, 100), prewarmCts.Token);
                    }, TimeSpan.FromSeconds(16));
                }

                // 5. Final awaited sort & UI refresh after avatars, names, and messages settle
                await RunStep("chat list", () => LoadChatsAsync(triggerAvatarRefresh: false), TimeSpan.FromSeconds(15));

                await _dispatcherService.EnqueueAsync(() =>
                {
                    if (!IsInitialSyncing) return;
                    InitialSyncProgress = 100;
                });
                await Task.Delay(120);

                await _dispatcherService.EnqueueAsync(() =>
                {
                    if (!IsInitialSyncing) return;
                    IsInitialSyncing = false;
                    IsSyncing = false;
                    SyncStatusText = string.Empty;
                    RequestDrillInToMain?.Invoke(this, EventArgs.Empty);
                });
                _logger?.LogInformation("Sync screen: done in {Ms} ms.", total.ElapsedMilliseconds);
                // Sync stage timing (plan-09 A1): from the sync screen showing to the chat list,
                // and the finishing steps alone.
                var chatCount = 0;
                await _dispatcherService.EnqueueAsync(() => { chatCount = Chats.Count; });
                People.Core.Diagnostics.PerfLog.Stage("first-sync",
                    (long)(DateTimeOffset.UtcNow - _initialSyncStartTime).TotalMilliseconds, chatCount);
                People.Core.Diagnostics.PerfLog.Stage("first-sync-finishing", total.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Sync screen: finishing the initial sync failed after {Ms} ms.", total.ElapsedMilliseconds);
                _dispatcherService.Enqueue(() =>
                {
                    IsInitialSyncing = false;
                    IsSyncing = false;
                    SyncStatusText = string.Empty;
                    RequestDrillInToMain?.Invoke(this, EventArgs.Empty);
                });
            }
            finally
            {
                Interlocked.Exchange(ref _completingInitialSync, 0);
            }
        });
    }

    private void OnSyncProgressChanged(object? sender, int progress)
    {
        _dispatcherService.Enqueue(async () =>
        {
            if (IsInitialSyncing)
            {
                ResetSyncWatchdog();
                if (progress >= 100)
                {
                    SyncProgress = 100;
                    InitialSyncProgress = Math.Max(InitialSyncProgress, 80);
                    CompleteInitialSync();
                }
                else if (progress >= 0)
                {
                    int scaled = Math.Clamp((int)Math.Round(5 + progress * 0.75), 5, 80);
                    SyncProgress = scaled;
                    if (scaled > InitialSyncProgress)
                    {
                        InitialSyncProgress = scaled;
                    }
                    InitialSyncText = "Downloading recent messages";
                }
            }
            else if (progress >= 100)
            {
                SyncProgress = 100;
                var reload = System.Diagnostics.Stopwatch.StartNew();
                await LoadChatsAsync();
                IsSyncing = false;
                IsSyncIndeterminate = false;
                SyncProgress = 0;
                SyncStatusText = string.Empty;
                _logger?.LogInformation(
                    "Chat list: sync bar hidden {BarMs} ms after it was shown; the last reload took {ReloadMs} ms.",
                    _syncBarTimer.IsRunning ? _syncBarTimer.ElapsedMilliseconds : -1,
                    reload.ElapsedMilliseconds);
                if (_syncBarTimer.IsRunning)
                {
                    // Launch catch-up timing (plan-09 A1).
                    People.Core.Diagnostics.PerfLog.Stage("launch-catch-up", _syncBarTimer.ElapsedMilliseconds, Chats.Count);
                }
                _syncBarTimer.Reset();
            }
            else if (progress < 0)
            {
                IsSyncing = false;
                IsSyncIndeterminate = false;
                SyncProgress = 0;
                SyncStatusText = string.Empty;
            }
            else if (Chats.Count == 0 && _provider.ConnectionState == ConnectionState.Connected && !IsSyncing)
            {
                IsInitialSyncing = true;
                _logger?.LogInformation("Sync screen: shown (no chats yet, sync progress arrived).");
                StartSyncWatchdog();
                int scaled = Math.Clamp((int)Math.Round(5 + progress * 0.75), 5, 80);
                SyncProgress = scaled;
                InitialSyncProgress = scaled;
                InitialSyncText = "Downloading recent messages";
            }
            else
            {
                IsSyncing = true;
                SyncStatusText = "Downloading recent messages";
                int bounded = Math.Clamp(progress, 5, 99);
                if (bounded > SyncProgress)
                {
                    SyncProgress = bounded;
                }
            }
        });
    }

    private void OnChatUpdated(object? sender, ChatUpdatedEventArgs e)
    {
        if (IsInitialSyncing)
        {
            ResetSyncWatchdog();
            return;
        }

        ScheduleDebouncedLoadChats(IsSyncing ? 1500 : 450);
    }

    private void OnChatMarkedRead(object? sender, string chatId)
    {
        _dispatcherService.Enqueue(() =>
        {
            var existing = Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, chatId));
            if (existing != null)
            {
                existing.UnreadCount = 0;
                existing.RefreshLastMessagePreview();
                UpdateTrayUnreadBadge();
            }
            App.Current.Services.GetService<INotificationService>()?.ClearChatNotifications(chatId);
        });
    }

    private void OnChatPictureUpdated(object? sender, (string ChatId, string? PictureUrl) e)
    {
        if (string.IsNullOrWhiteSpace(e.ChatId)) return;
        _dispatcherService.Enqueue(() =>
        {
            foreach (var c in Chats)
            {
                if (ConversationViewModel.ChatIdsMatch(c.Id, e.ChatId))
                {
                    if (string.IsNullOrWhiteSpace(e.PictureUrl) && !string.IsNullOrEmpty(c.PictureUrl) && System.IO.File.Exists(c.PictureUrl))
                    {
                        continue;
                    }
                    if (!string.Equals(c.PictureUrl, e.PictureUrl, StringComparison.Ordinal))
                    {
                        c.PictureUrl = e.PictureUrl;
                    }
                }
            }
            foreach (var c in _allMasterChats)
            {
                if (ConversationViewModel.ChatIdsMatch(c.Id, e.ChatId))
                {
                    if (string.IsNullOrWhiteSpace(e.PictureUrl) && !string.IsNullOrEmpty(c.PictureUrl) && System.IO.File.Exists(c.PictureUrl))
                    {
                        continue;
                    }
                    if (!string.Equals(c.PictureUrl, e.PictureUrl, StringComparison.Ordinal))
                    {
                        c.PictureUrl = e.PictureUrl;
                    }
                }
            }
        });
    }

    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        if (IsInitialSyncing && Chats.Count == 0)
        {
            ResetSyncWatchdog();
            return;
        }

        _dispatcherService.Enqueue(() =>
        {
            var msg = e.Message;
            if (!msg.IsRevoked && (msg.Content == null || (msg.Content.Type == MessageContentType.Text && string.IsNullOrWhiteSpace(msg.Content.Text))))
            {
                return;
            }

            var chat = FindChatForMessage(msg);

            if (chat != null)
            {
                string? previousLastMsgId = chat.LastMessage?.Id;
                // By ID; content matching only for a preview still under an older "pending_" ID
                // (plan-02 stage 2c: sent messages carry their WhatsApp ID from the start).
                bool matchesExistingLast = chat.LastMessage != null && (
                    chat.LastMessage.Id == msg.Id
                    || (msg.IsOutgoing && chat.LastMessage.IsOutgoing &&
                        chat.LastMessage.Id.StartsWith("pending_", StringComparison.Ordinal) &&
                        Math.Abs((msg.Timestamp - chat.LastMessage.Timestamp).TotalSeconds) <= 120 &&
                        (chat.LastMessage.Content?.Text == msg.Content?.Text ||
                         (chat.LastMessage.Content?.Type != MessageContentType.Text && chat.LastMessage.Content?.Type == msg.Content?.Type))));

                if (matchesExistingLast && chat.LastMessage != null)
                {
                    chat.LastMessage.Id = msg.Id;
                    // Forward only: a late ack still clears "Not sent", and a read message never
                    // turns Failed (MessageStatusRules).
                    chat.LastMessage.Status = People.Core.Helpers.MessageStatusRules.Merge(chat.LastMessage.Status, msg.Status);
                    if (msg.IsRevoked)
                    {
                        chat.LastMessage.IsEdited = false;
                        // Replaced, not changed in place: this can be the open chat's own bubble,
                        // whose photo or video section only goes when Content is set (2026-12-12).
                        chat.LastMessage.Content = new MessageContent
                        {
                            Type = MessageContentType.Text,
                            Text = !string.IsNullOrWhiteSpace(msg.Content?.Text) ? msg.Content!.Text : chat.LastMessage.RevokedDisplayText,
                            IsRevoked = true,
                        };
                    }
                    else if (msg.IsEdited && chat.LastMessage.Content != null && msg.Content != null)
                    {
                        chat.LastMessage.Content.Text = msg.Content.Text;
                        chat.LastMessage.Content.Caption = msg.Content.Caption;
                        chat.LastMessage.IsEdited = true;
                    }
                    chat.RefreshLastMessagePreview();
                }
                else if (chat.LastMessage == null ||
                    (msg.Timestamp.ToUnixTimeSeconds() >= chat.LastMessageTime.ToUnixTimeSeconds() &&
                     !(chat.LastMessage.Id.StartsWith("pending_", StringComparison.Ordinal) &&
                       !msg.IsOutgoing &&
                       msg.Timestamp.ToUnixTimeSeconds() == chat.LastMessageTime.ToUnixTimeSeconds())))
                {
                    chat.LastMessage = msg;
                    chat.LastMessageTime = msg.Timestamp;
                    bool isCurrentChatActive = App.Current.Services.GetService<INotificationService>()?.IsChatActiveInForeground(chat.Id) == true;
                    if (!msg.IsOutgoing && !isCurrentChatActive)
                    {
                        chat.UnreadCount++;
                    }
                    else if (isCurrentChatActive)
                    {
                        chat.UnreadCount = 0;
                    }
                    chat.RefreshLastMessagePreview();
                    SortChatsInPlace();
                    UpdateTrayUnreadBadge();

                    bool isNewIncoming = !msg.IsOutgoing &&
                        !msg.IsRevoked &&
                        !msg.IsSystemNotice &&
                        !msg.IsEdited &&
                        !IsInitialSyncing &&
                        !string.Equals(previousLastMsgId, msg.Id, StringComparison.Ordinal) &&
                        msg.Timestamp >= _sessionStartUtc.AddMinutes(-1);

                    if (isNewIncoming && TryMarkMessageNotified(msg.Id))
                    {
                        var senderTitle = chat.IsGroup
                            ? (!string.IsNullOrWhiteSpace(msg.SenderName) ? msg.SenderName : "New message")
                            : chat.Title;
                        var groupTitle = chat.IsGroup ? chat.Title : null;
                        var preview = FormatNotificationPreview(msg, chat.LastMessagePreview);

                        App.Current.Services.GetService<INotificationService>()?.ShowMessageNotification(
                            chat.Id,
                            chat.PlatformId,
                            senderTitle,
                            preview,
                            groupTitle,
                            chat.PictureUrl,
                            msg.Id);
                    }
                }

                if (_chatRepository != null)
                {
                    _ = _chatRepository.SaveAsync(chat);
                }
            }
            else
            {
                // Chat not in list yet (new contact or unmapped chat) - reload chats promptly
                bool isNewIncoming = !msg.IsOutgoing &&
                    !msg.IsRevoked &&
                    !msg.IsSystemNotice &&
                    !msg.IsEdited &&
                    !IsInitialSyncing &&
                    msg.Timestamp >= _sessionStartUtc.AddMinutes(-1);

                if (isNewIncoming && TryMarkMessageNotified(msg.Id))
                {
                    var senderTitle = !string.IsNullOrWhiteSpace(msg.SenderName) ? msg.SenderName : "New message";
                    var preview = FormatNotificationPreview(msg, null);
                    App.Current.Services.GetService<INotificationService>()?.ShowMessageNotification(
                        msg.ChatId,
                        "WhatsApp",
                        senderTitle,
                        preview,
                        null,
                        null,
                        msg.Id);
                }

                ScheduleDebouncedLoadChats(100);
            }
        });
    }

    private Chat? FindChatForMessage(Message msg)
    {
        if (msg == null) return null;

        // 1. Direct match on ChatId
        var chat = Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, msg.ChatId));
        if (chat != null) return chat;

        // 2. Fast digit matching on phone number
        var msgDigits = ExtractDigits(msg.ChatId);
        if (msgDigits.Length >= 7)
        {
            chat = Chats.FirstOrDefault(c => !c.IsGroup && ExtractDigits(c.Id) == msgDigits);
            if (chat != null) return chat;
        }

        // 3. SenderName match for 1-on-1 chats
        if (!msg.IsGroupChat && !string.IsNullOrEmpty(msg.SenderName) && msg.SenderName != "You")
        {
            chat = Chats.FirstOrDefault(c => !c.IsGroup && string.Equals(c.Title, msg.SenderName, StringComparison.OrdinalIgnoreCase));
            if (chat != null) return chat;
        }

        // 4. SenderId match
        if (!string.IsNullOrEmpty(msg.SenderId) && msg.SenderId != "me")
        {
            chat = Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, msg.SenderId));
            if (chat != null) return chat;
        }

        // 5. Active conversation fallback for outgoing messages
        if (msg.IsOutgoing)
        {
            var convVm = App.Current.Services.GetService<ConversationViewModel>();
            if (convVm?.CurrentChat != null && !convVm.CurrentChat.IsGroup)
            {
                chat = Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, convVm.CurrentChat.Id));
            }
        }

        return chat;
    }

    private static string ExtractDigits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var userPart = text.Split('@')[0].Split(':')[0];
        return new string(userPart.Where(char.IsDigit).ToArray());
    }

    private readonly object _chatUpdateDebounceLock = new();
    private System.Threading.Timer? _chatUpdateDebounceTimer;

    private void ScheduleDebouncedLoadChats(int delayMs = 250)
    {
        lock (_chatUpdateDebounceLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (_chatUpdateFirstPending == DateTimeOffset.MinValue)
            {
                _chatUpdateFirstPending = now;
            }

            // Cap starvation under continuous sync bursts at 500ms from first dirty signal
            var elapsedMs = (int)(now - _chatUpdateFirstPending).TotalMilliseconds;
            int remainingCapMs = Math.Max(0, 500 - elapsedMs);
            int targetDelayMs = Math.Min(delayMs, remainingCapMs);

            if (_chatUpdateDebounceTimer == null)
            {
                _chatUpdateDebounceTimer = new System.Threading.Timer(_ =>
                {
                    lock (_chatUpdateDebounceLock)
                    {
                        _chatUpdateFirstPending = DateTimeOffset.MinValue;
                    }
                    _ = LoadChatsAsync();
                }, null, targetDelayMs, Timeout.Infinite);
            }
            else if (remainingCapMs == 0 || delayMs < 150)
            {
                _chatUpdateDebounceTimer.Change(targetDelayMs, Timeout.Infinite);
            }
        }
    }

    private void OnConnectionStateChanged(object? sender, ConnectionStateChangedEventArgs e)
    {
        if (e.State == ConnectionState.Connected)
        {
            People.Core.Diagnostics.PerfLog.Milestone("connected");
            bool wasInSetup = IsQrLinkVisible || IsWelcomeVisible;
            _dispatcherService.Enqueue(() =>
            {
                IsConnecting = false;
                if (IsQrLinkVisible || IsWelcomeVisible)
                {
                    IsWelcomeVisible = false;
                    IsQrLinkVisible = false;
                    IsInitialSyncing = true;
                    InitialSyncProgress = 5;
                    InitialSyncText = "Downloading recent messages";
                    _logger?.LogInformation("Sync screen: shown after sign-in.");
                    StartSyncWatchdog();
                    RequestDrillInToSync?.Invoke(this, EventArgs.Empty);
                }
                HasError = false;
                ClearOfflineNotice();
            });
            if (!wasInSetup && !IsInitialSyncing)
            {
                _ = LoadChatsAsync();
            }
        }
        else if (e.State == ConnectionState.Error)
        {
            _dispatcherService.Enqueue(() =>
            {
                IsConnecting = false;
                IsSyncing = false;
                IsInitialSyncing = false;
                HasError = true;
                // A7 (UI/UX audit 2026-12-15, UX-LOC-13): the provider already logged the cause;
                // the user gets one plain sentence that says what to do.
                ErrorMessage = ConnectionErrorText;
            });
        }
        else if (e.State == ConnectionState.Disconnected)
        {
            _dispatcherService.Enqueue(() =>
            {
                IsConnecting = false;
                IsSyncing = false;
                IsInitialSyncing = false;
                StartOfflineNoticeDelay();
            });
        }
        else if (e.State == ConnectionState.Connecting)
        {
            // A dropped connection reports Connecting while the bridge retries (REL-SYNC-04).
            _dispatcherService.Enqueue(StartOfflineNoticeDelay);
        }
    }

    private volatile bool _needsAvatarRefreshOnReload;

    public async Task LoadChatsAsync(bool triggerAvatarRefresh = true)
    {
        if (triggerAvatarRefresh) _needsAvatarRefreshOnReload = true;
        if (System.Threading.Interlocked.Exchange(ref _isLoadingChats, 1) != 0)
        {
            _needsReloadChats = true;
            return;
        }

        try
        {
            do
            {
                _needsReloadChats = false;
                bool refreshAvatars = _needsAvatarRefreshOnReload;
                _needsAvatarRefreshOnReload = false;
                await ExecuteLoadChatsAsync(refreshAvatars);
            } while (_needsReloadChats);
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _isLoadingChats, 0);
        }
    }

    private async Task ExecuteLoadChatsAsync(bool triggerAvatarRefresh)
    {
        try
        {
            // 1. Show cached chats immediately from SQLite
            if (Chats.Count == 0 && _chatRepository != null)
            {
                try
                {
                    var cached = await _chatRepository.GetAllAsync(0, 100);
                    var validCached = cached.Where(c => !string.IsNullOrWhiteSpace(c.Id) && (c.LastMessage != null || !string.IsNullOrWhiteSpace(c.Title))).ToList();

                    if (validCached.Count > 0 && Chats.Count == 0)
                    {
                        foreach (var c in validCached)
                        {
                            c.Title = ResolveChatTitle(c);
                        }
                        var sortedCached = validCached.OrderByDescending(c => c.LastMessageTime).ToList();

                        _dispatcherService.Enqueue(() =>
                        {
                            if (Chats.Count == 0)
                            {
                                foreach (var c in sortedCached)
                                {
                                    Chats.Add(c);
                                }
                            }
                        });
                    }
                }
                catch { }
            }

            // Trigger contact rebuild asynchronously in background; never block chat display
            if (_allContacts.Count == 0)
            {
                _ = Task.Run(RebuildContactsAsync);
            }

            var chats = await _provider.GetChatsAsync();
            var validChats = chats.Where(c => !string.IsNullOrWhiteSpace(c.Id) && (c.LastMessage != null || !string.IsNullOrWhiteSpace(c.Title))).ToList();

            // Resolve titles on background thread BEFORE dispatching to UI
            foreach (var incoming in validChats)
            {
                incoming.Title = ResolveChatTitle(incoming);
            }
            var sortedIncoming = validChats.OrderByDescending(c => c.LastMessageTime).ToList();

            await _dispatcherService.EnqueueAsync(() =>
            {
                if (Chats.Count == 0)
                {
                    foreach (var incoming in sortedIncoming)
                    {
                        Chats.Add(incoming);
                    }
                }
                else
                {
                    var newChatIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var c in validChats)
                    {
                        if (!string.IsNullOrEmpty(c.Id))
                        {
                            newChatIds.Add(c.Id);
                            var clean = c.Id.StartsWith("wa_") ? c.Id.Substring(3) : c.Id;
                            newChatIds.Add(clean);
                            newChatIds.Add("wa_" + clean);
                        }
                    }

                    // Remove chats that no longer exist
                    if (validChats.Count > 0)
                    {
                        for (int i = Chats.Count - 1; i >= 0; i--)
                        {
                            var cId = Chats[i].Id;
                            var clean = cId.StartsWith("wa_") ? cId.Substring(3) : cId;
                            bool existsInValid = newChatIds.Contains(cId) || newChatIds.Contains(clean) || newChatIds.Contains("wa_" + clean)
                                || validChats.Any(v => ConversationViewModel.ChatIdsMatch(v.Id, cId));
                            if (!existsInValid)
                            {
                                Chats.RemoveAt(i);
                            }
                        }
                    }

                    // Pre-index existing chats safely for O(1) lookups
                    var existingMap = new Dictionary<string, Chat>(StringComparer.OrdinalIgnoreCase);
                    void IndexChat(Chat c)
                    {
                        if (string.IsNullOrEmpty(c.Id)) return;
                        existingMap[c.Id] = c;
                        var clean = c.Id.StartsWith("wa_") ? c.Id.Substring(3) : c.Id;
                        existingMap[clean] = c;
                        existingMap["wa_" + clean] = c;
                        var noDev = clean.Split(':')[0];
                        if (clean.Contains('@'))
                        {
                            var user = noDev.Split('@')[0];
                            var server = clean.Split('@')[1];
                            existingMap[$"{user}@{server}"] = c;
                            existingMap[$"wa_{user}@{server}"] = c;
                            var digits = new string(user.Where(char.IsDigit).ToArray());
                            if (digits.Length >= 7)
                            {
                                existingMap[digits] = c;
                                existingMap[$"{digits}@s.whatsapp.net"] = c;
                                existingMap[$"wa_{digits}@s.whatsapp.net"] = c;
                            }
                        }
                    }

                    foreach (var c in Chats)
                    {
                        IndexChat(c);
                    }

                    Chat? FindExisting(string id)
                    {
                        if (string.IsNullOrEmpty(id)) return null;
                        if (existingMap.TryGetValue(id, out var found)) return found;
                        var clean = id.StartsWith("wa_") ? id.Substring(3) : id;
                        if (existingMap.TryGetValue(clean, out found)) return found;
                        if (existingMap.TryGetValue("wa_" + clean, out found)) return found;
                        var noDev = clean.Split(':')[0];
                        if (clean.Contains('@'))
                        {
                            var user = noDev.Split('@')[0];
                            var server = clean.Split('@')[1];
                            if (existingMap.TryGetValue($"{user}@{server}", out found)) return found;
                            var digits = new string(user.Where(char.IsDigit).ToArray());
                            if (digits.Length >= 7 && existingMap.TryGetValue(digits, out found)) return found;
                        }
                        return Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, id));
                    }

                    // Update existing or add new
                    foreach (var incoming in validChats)
                    {
                        var existing = FindExisting(incoming.Id);
                        if (existing != null)
                        {
                            if (existing.Title != incoming.Title && incoming.Title != "WhatsApp Contact")
                            {
                                existing.Title = incoming.Title;
                            }
                            long incomingSec = incoming.LastMessageTime.ToUnixTimeSeconds();
                            long existingSec = existing.LastMessageTime.ToUnixTimeSeconds();
                            bool sameLastMsgId = existing.LastMessage != null &&
                                                 incoming.LastMessage != null &&
                                                 existing.LastMessage.Id == incoming.LastMessage.Id;
                            // Deleted for the user, here or on the phone: the chat moves back to the
                            // message before it, or to none (F-SYNC-07).
                            bool previewDeleted = !sameLastMsgId && existing.LastMessage != null &&
                                                  _deletedMessages?.Contains(existing.LastMessage.Id) == true;

                            if (sameLastMsgId && existing.LastMessage != null && incoming.LastMessage != null)
                            {
                                bool refreshed = false;
                                var mergedStatus = People.Core.Helpers.MessageStatusRules.Merge(existing.LastMessage.Status, incoming.LastMessage.Status);
                                if (mergedStatus != existing.LastMessage.Status)
                                {
                                    existing.LastMessage.Status = mergedStatus;
                                    refreshed = true;
                                }
                                if (incoming.LastMessage.IsRevoked && !existing.LastMessage.IsRevoked)
                                {
                                    // Replaced, not flagged: this can be the open chat's own bubble,
                                    // which would keep its photo or video section (2026-12-12).
                                    existing.LastMessage.Content = new MessageContent
                                    {
                                        Type = MessageContentType.Text,
                                        Text = !string.IsNullOrWhiteSpace(incoming.LastMessage.Content?.Text)
                                            ? incoming.LastMessage.Content!.Text
                                            : existing.LastMessage.RevokedDisplayText,
                                        IsRevoked = true,
                                    };
                                    refreshed = true;
                                }
                                if (incoming.LastMessage.IsEdited && !existing.LastMessage.IsEdited)
                                {
                                    existing.LastMessage.IsEdited = true;
                                    refreshed = true;
                                }
                                if (!incoming.LastMessage.IsOutgoing &&
                                    People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.LastMessage.SenderName, incoming.LastMessage.SenderName))
                                {
                                    existing.LastMessage.SenderName = incoming.LastMessage.SenderName;
                                    refreshed = true;
                                }
                                if (incomingSec > existingSec)
                                {
                                    existing.LastMessageTime = incoming.LastMessageTime;
                                }
                                if (refreshed)
                                {
                                    existing.RefreshLastMessagePreview();
                                }
                            }
                            else if (existing.LastMessage == null || previewDeleted ||
                                (incomingSec >= existingSec &&
                                 !(existing.LastMessage.Id.StartsWith("pending_", StringComparison.Ordinal) &&
                                   incoming.LastMessage?.IsOutgoing != true &&
                                   incomingSec == existingSec)))
                            {
                                existing.LastMessageTime = incoming.LastMessageTime;
                                if (incoming.LastMessage != null)
                                {
                                    if (existing.LastMessage != null &&
                                        existing.LastMessage.Id == incoming.LastMessage.Id)
                                    {
                                        incoming.LastMessage.Status = People.Core.Helpers.MessageStatusRules.Merge(existing.LastMessage.Status, incoming.LastMessage.Status);
                                    }
                                    existing.LastMessage = incoming.LastMessage;
                                    existing.RefreshLastMessagePreview();
                                }
                                else if (previewDeleted)
                                {
                                    existing.LastMessage = null;
                                    existing.RefreshLastMessagePreview();
                                }
                            }

                            bool isCurrentChatActive = App.Current.Services.GetService<INotificationService>()?.IsChatActiveInForeground(existing.Id) == true;
                            if (isCurrentChatActive)
                            {
                                existing.UnreadCount = 0;
                            }
                            else if (existing.LastMessage == null || previewDeleted || incomingSec >= existingSec)
                            {
                                existing.UnreadCount = incoming.UnreadCount;
                            }
                            if (!string.IsNullOrEmpty(incoming.PictureUrl) &&
                                (string.IsNullOrEmpty(existing.PictureUrl) ||
                                 !incoming.PictureUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                                 existing.PictureUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) &&
                                existing.PictureUrl != incoming.PictureUrl)
                            {
                                existing.PictureUrl = incoming.PictureUrl;
                            }
                        }
                        else
                        {
                            Chats.Add(incoming);
                            IndexChat(incoming);
                        }
                    }

                    SortChatsInPlace();
                }

                _allMasterChats.Clear();
                _allMasterChats.AddRange(Chats);
                UpdateTrayUnreadBadge();
            });

            if (triggerAvatarRefresh && _provider is IWhatsAppProvider waPicProvider && sortedIncoming.Count > 0)
            {
                _ = Task.Run(() => waPicProvider.RefreshMissingProfilePicturesAsync(sortedIncoming));
            }
        }
        catch (Exception)
        {
            _dispatcherService.Enqueue(() => LoadMockData());
        }
    }

    /// <summary>
    /// Before (with the new order) and after chats change places, so a page can keep its
    /// highlight and focus.
    /// </summary>
    public event EventHandler<IReadOnlyList<Chat>>? ChatsReordering;
    public event EventHandler? ChatsReordered;

    public void SortChatsInPlace()
    {
        var targetOrder = Chats.OrderByDescending(c => c.LastMessageTime).ToList();
        bool isAlreadySorted = true;
        for (int i = 0; i < targetOrder.Count; i++)
        {
            if (!ReferenceEquals(Chats[i], targetOrder[i]))
            {
                isAlreadySorted = false;
                break;
            }
        }
        if (isAlreadySorted) return;

        // Never Chats.Move: the list scrolls along with a moved row and hides new messages (UX-CHAT-46).
        ChatsReordering?.Invoke(this, targetOrder);
        People.Core.Helpers.ListReorder.Apply(Chats, targetOrder);
        ChatsReordered?.Invoke(this, EventArgs.Empty);
    }

    private string ResolveChatTitle(Chat chat)
    {
        if (chat.IsGroup) return chat.Title;

        if (!string.IsNullOrEmpty(chat.Id))
        {
            lock (_contactNamesById)
            {
                if (_contactNamesById.TryGetValue(chat.Id, out var name))
                {
                    return name;
                }
            }
        }

        var candidateDigits = new List<string>();
        if (!string.IsNullOrEmpty(chat.Title) && (chat.Title.StartsWith('+') || chat.Title.All(char.IsDigit)))
        {
            var tDigits = new string(chat.Title.Where(char.IsDigit).ToArray());
            if (tDigits.Length >= 7) candidateDigits.Add(tDigits);
        }

        string? idUserDigits = null;
        if (!string.IsNullOrEmpty(chat.Id) && !chat.Id.EndsWith("@lid", StringComparison.OrdinalIgnoreCase))
        {
            var userPart = chat.Id.Contains('@') ? chat.Id.Split('@')[0] : chat.Id;
            var cleanPart = userPart.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? userPart[3..] : userPart;
            var digitsOnly = cleanPart.Split(':')[0];
            var idDigits = new string(digitsOnly.Where(char.IsDigit).ToArray());
            if (idDigits.Length >= 7)
            {
                candidateDigits.Add(idDigits);
                idUserDigits = idDigits;
            }
        }

        // Resolve @lid -> PN before phone-digit lookup so LID chats match saved address book contacts
        string? phone = null;
        var waProvider = _provider as IWhatsAppProvider;
        if (waProvider != null && !string.IsNullOrEmpty(chat.Id))
        {
            phone = waProvider.GetPhoneNumber(chat.Id);
            if (!string.IsNullOrEmpty(phone))
            {
                var pDigits = new string(phone.Where(char.IsDigit).ToArray());
                if (pDigits.Length >= 7 && !candidateDigits.Contains(pDigits))
                {
                    candidateDigits.Add(pDigits);
                }
            }
        }

        lock (_contactNamesByPhoneDigits)
        {
            foreach (var num in candidateDigits)
            {
                if (_contactNamesByPhoneDigits.TryGetValue(num, out var name))
                {
                    return name;
                }
                if (num.Length > 10 && _contactNamesByPhoneDigits.TryGetValue(num.Substring(num.Length - 10), out var n10))
                {
                    return n10;
                }
            }
        }

        if (People.Core.Helpers.ContactNameHelper.GetNameRank(chat.Title) == People.Core.Helpers.ContactNameHelper.RankSavedName)
        {
            return chat.Title;
        }

        if (string.IsNullOrEmpty(phone) && !string.IsNullOrEmpty(idUserDigits))
        {
            phone = $"+{idUserDigits}";
        }
        if (string.IsNullOrEmpty(phone) && !string.IsNullOrEmpty(chat.Title))
        {
            var titleDigits = new string(chat.Title.Where(char.IsDigit).ToArray());
            if (titleDigits.Length >= 7)
            {
                phone = chat.Title.StartsWith('+') ? chat.Title : $"+{titleDigits}";
            }
        }

        if (!string.IsNullOrEmpty(phone))
        {
            return ConversationViewModel.FormatPhoneNumber(phone);
        }

        return chat.Title;
    }

    public async Task RebuildContactsAsync()
    {
        var contactsMap = new Dictionary<string, Contact>(StringComparer.OrdinalIgnoreCase);

        // 1. Load from IContactRepository
        try
        {
            var repo = App.Current.Services.GetService<People.Core.Interfaces.Repositories.IContactRepository>();
            if (repo != null)
            {
                var dbContacts = await repo.GetAllAsync();
                foreach (var c in dbContacts)
                {
                    if (!string.IsNullOrWhiteSpace(c.Name) || !string.IsNullOrWhiteSpace(c.PhoneNumber))
                    {
                        var key = !string.IsNullOrWhiteSpace(c.PhoneNumber) ? c.PhoneNumber : c.Id;
                        contactsMap[key] = c;
                    }
                }
            }
        }
        catch
        {
            // Ignore if DB not ready
        }

        // The Windows address book is not read: contact names come from WhatsApp's own sync
        // (plan-01 §5, SEC-PRIV-07; Ashish chose to remove the contacts capability on 2026-12-08).

        // 2. Load synced contacts from WhatsApp Provider
        if (_provider is IWhatsAppProvider waProvider)
        {
            try
            {
                var waContacts = await waProvider.GetContactsAsync();
                foreach (var c in waContacts)
                {
                    if (People.Core.Helpers.ContactNameHelper.GetNameRank(c.Name) == People.Core.Helpers.ContactNameHelper.RankSavedName)
                    {
                        var key = !string.IsNullOrWhiteSpace(c.PhoneNumber) ? c.PhoneNumber : c.Id;
                        contactsMap[key] = c;
                    }
                }
            }
            catch { }
        }

        // Note: We deliberately do NOT extract unsaved phone numbers from chats here,
        // so the new chat flyout only contains contacts saved in WhatsApp.

        var byDigits = new Dictionary<string, string>(StringComparer.Ordinal);
        var byId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in contactsMap.Values)
        {
            if (!string.IsNullOrWhiteSpace(c.Name))
            {
                if (!string.IsNullOrWhiteSpace(c.Id))
                {
                    byId[c.Id] = c.Name;
                }
                if (!string.IsNullOrWhiteSpace(c.PhoneNumber))
                {
                    var digits = new string(c.PhoneNumber.Where(char.IsDigit).ToArray());
                    if (digits.Length >= 7)
                    {
                        byDigits[digits] = c.Name;
                        if (digits.Length > 10)
                        {
                            byDigits[digits.Substring(digits.Length - 10)] = c.Name;
                        }
                    }
                }
            }
        }

        lock (_contactNamesById)
        {
            _contactNamesById.Clear();
            foreach (var kvp in byId) _contactNamesById[kvp.Key] = kvp.Value;
        }
        lock (_contactNamesByPhoneDigits)
        {
            _contactNamesByPhoneDigits.Clear();
            foreach (var kvp in byDigits) _contactNamesByPhoneDigits[kvp.Key] = kvp.Value;
        }

        var sorted = contactsMap.Values
            .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id))
            .OrderBy(c => c.Name ?? string.Empty)
            .ToList();

        lock (_contactsLock)
        {
            _allContacts.Clear();
            _allContacts.AddRange(sorted);
        }
        _dispatcherService.Enqueue(() =>
        {
            foreach (var chat in Chats)
            {
                var resolved = ResolveChatTitle(chat);
                if (!string.IsNullOrEmpty(resolved) && chat.Title != resolved)
                {
                    chat.Title = resolved;
                }
            }
            if (FilteredContacts.Count > 0)
            {
                FilterContacts(string.Empty);
            }
            App.Current.Services.GetService<ConversationViewModel>()?.RefreshAfterContactsRebuilt();
        });
    }

    /// <summary>
    /// Looks up a saved contact name from the in-memory address-book/synced maps by JID or phone digits.
    /// Safe to call from any thread.
    /// </summary>
    public string? TryLookupSavedContactName(string? chatId, string? digits = null)
    {
        var cleanId = !string.IsNullOrWhiteSpace(chatId) && chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase)
            ? chatId[3..]
            : chatId;

        if (!string.IsNullOrWhiteSpace(cleanId))
        {
            lock (_contactNamesById)
            {
                if (_contactNamesById.TryGetValue(cleanId, out var found) && !string.IsNullOrWhiteSpace(found))
                    return found;
                if (chatId != cleanId && _contactNamesById.TryGetValue(chatId!, out found) && !string.IsNullOrWhiteSpace(found))
                    return found;

                int colonIdx = cleanId.IndexOf(':');
                int atIdx = cleanId.IndexOf('@');
                if (colonIdx > 0 && atIdx > colonIdx)
                {
                    var normalizedJid = string.Concat(cleanId.AsSpan(0, colonIdx), cleanId.AsSpan(atIdx));
                    if (_contactNamesById.TryGetValue(normalizedJid, out found) && !string.IsNullOrWhiteSpace(found))
                        return found;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(digits) && !string.IsNullOrWhiteSpace(cleanId) &&
            !cleanId.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase))
        {
            if (cleanId.EndsWith("@lid", StringComparison.OrdinalIgnoreCase))
            {
                if (_provider is IWhatsAppProvider waP)
                {
                    var phone = waP.GetPhoneNumber(cleanId);
                    if (!string.IsNullOrWhiteSpace(phone))
                    {
                        var pd = new string(phone.Where(char.IsDigit).ToArray());
                        if (pd.Length >= 7) digits = pd;
                    }
                }
            }
            else
            {
                var userPart = cleanId.Split('@')[0].Split(':')[0];
                var extracted = new string(userPart.Where(char.IsDigit).ToArray());
                if (extracted.Length >= 7) digits = extracted;
            }
        }

        if (!string.IsNullOrWhiteSpace(digits) && digits.Length >= 7)
        {
            lock (_contactNamesByPhoneDigits)
            {
                if (_contactNamesByPhoneDigits.TryGetValue(digits, out var found) && !string.IsNullOrWhiteSpace(found))
                    return found;
                if (digits.Length > 10 &&
                    _contactNamesByPhoneDigits.TryGetValue(digits.Substring(digits.Length - 10), out found) &&
                    !string.IsNullOrWhiteSpace(found))
                    return found;
            }
        }

        return null;
    }

    private readonly List<Chat> _allMasterChats = new();
    private string _currentChatFilter = string.Empty;

    public void FilterChats(string query)
    {
        _currentChatFilter = query?.Trim() ?? string.Empty;
        ApplyChatFilter();
    }

    private void ApplyChatFilter()
    {
        _dispatcherService.Enqueue(() =>
        {
            if (string.IsNullOrWhiteSpace(_currentChatFilter))
            {
                if (_allMasterChats.Count > 0 && (_allMasterChats.Count != Chats.Count || !Chats.SequenceEqual(_allMasterChats)))
                {
                    Chats.Clear();
                    foreach (var c in _allMasterChats)
                    {
                        Chats.Add(c);
                    }
                }
                return;
            }

            if (_allMasterChats.Count == 0 && Chats.Count > 0)
            {
                _allMasterChats.AddRange(Chats);
            }

            var query = _currentChatFilter;
            var matches = _allMasterChats.Where(c =>
                (!string.IsNullOrEmpty(c.Title) && c.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Id) && c.Id.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.LastMessagePreview) && c.LastMessagePreview.Contains(query, StringComparison.OrdinalIgnoreCase))
            ).ToList();

            Chats.Clear();
            foreach (var m in matches)
            {
                Chats.Add(m);
            }
        });
    }

    public void FilterContacts(string query)
    {
        FilteredContacts.Clear();

        var trimmed = query?.Trim() ?? string.Empty;

        // If user typed numbers, offer starting direct chat with that number
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length >= 5)
        {
            var formattedNumber = trimmed.StartsWith("+") ? $"+{digits}" : $"+{digits}";
            FilteredContacts.Add(new Contact
            {
                Id = $"{digits}@s.whatsapp.net",
                Name = $"Message {formattedNumber}",
                PlatformId = "WhatsApp",
                PhoneNumber = formattedNumber
            });
        }

        List<Contact> contactsSnapshot;
        lock (_contactsLock)
        {
            contactsSnapshot = _allContacts.Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id)).ToList();
        }

        foreach (var c in contactsSnapshot)
        {
            if (c == null || string.IsNullOrWhiteSpace(c.Id)) continue;

            var name = c.Name ?? string.Empty;
            var phone = c.PhoneNumber ?? string.Empty;

            bool matches = string.IsNullOrEmpty(trimmed) ||
                name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(phone) && phone.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

            if (matches)
            {
                if (!FilteredContacts.Any(existing => existing != null && existing.Id == c.Id))
                {
                    FilteredContacts.Add(c);
                }
            }
        }
    }

    public Chat GetOrCreateChatForContact(Contact contact)
    {
        var existing = Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, contact.Id));
        if (existing != null)
        {
            return existing;
        }

        var title = contact.Name.StartsWith("Message +") ? contact.PhoneNumber ?? contact.Name : contact.Name;

        var newChat = new Chat
        {
            Id = contact.Id,
            PlatformId = "WhatsApp",
            Title = title,
            IsGroup = false,
            LastMessageTime = DateTimeOffset.UtcNow,
            UnreadCount = 0
        };

        return newChat;
    }

    private void OnQrCodeReceived(object? sender, string qrString)
    {
        _dispatcherService.Enqueue(() =>
        {
            IsConnecting = false;
            HasError = false;
            _isRefreshingSession = false;
            _stalledRefreshSeconds = 0;
            QrCodeBytes = GenerateQrCodeBytes(qrString);
            if (!IsWelcomeVisible)
            {
                IsQrLinkVisible = true;
            }
            int ttl = _isFirstQrInSession ? FirstQrLifetimeSeconds : SubsequentQrLifetimeSeconds;
            _isFirstQrInSession = false;
            StartQrCountdown(ttl);
        });
    }

    private void StartQrCountdown(int ttlSeconds = 20)
    {
        _qrCountdownTimer?.Dispose();
        _qrSecondsRemaining = ttlSeconds;
        _stalledRefreshSeconds = 0;
        UpdateQrCountdownDisplay();

        _qrCountdownTimer = new System.Threading.Timer(_ =>
        {
            _dispatcherService.Enqueue(() =>
            {
                if (!IsQrLinkVisible || !HasQrCodeBytes)
                {
                    StopQrCountdown();
                    return;
                }

                if (_qrSecondsRemaining > 0)
                {
                    _qrSecondsRemaining--;
                    UpdateQrCountdownDisplay();
                }
                else
                {
                    _stalledRefreshSeconds++;
                    UpdateQrCountdownDisplay();

                    // If stuck at "Refreshing" for >= 4 seconds, WhatsApp pairing rotation has exhausted or stalled.
                    // Automatically request a fresh QR session to resume rotation seamlessly.
                    if (_stalledRefreshSeconds >= 4)
                    {
                        if (!_isRefreshingSession)
                        {
                            _isRefreshingSession = true;
                            _isFirstQrInSession = true;
                            _ = RefreshQrSessionAsync();
                        }
                        else if (_stalledRefreshSeconds >= 15)
                        {
                            _isRefreshingSession = false;
                            _stalledRefreshSeconds = 0;
                        }
                    }
                }
            });
        }, null, 1000, 1000);
    }

    private void UpdateQrCountdownDisplay()
    {
        if (_qrSecondsRemaining > 0)
        {
            QrRefreshCountdownText = $"Refreshes in {_qrSecondsRemaining}s";
        }
        else
        {
            QrRefreshCountdownText = "Refreshing";
        }
    }

    private void StopQrCountdown()
    {
        _qrCountdownTimer?.Dispose();
        _qrCountdownTimer = null;
        _stalledRefreshSeconds = 0;
        _isRefreshingSession = false;
        QrRefreshCountdownText = string.Empty;
    }

    private async Task RefreshQrSessionAsync()
    {
        if (_provider is IWhatsAppProvider waProvider)
        {
            try
            {
                await waProvider.DisconnectAsync();
                await waProvider.ConnectAsync();
                await waProvider.AuthenticateAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Reconnecting to WhatsApp failed");
                _dispatcherService.Enqueue(() =>
                {
                    _isRefreshingSession = false;
                    HasError = true;
                    ErrorMessage = ConnectionErrorText;
                });
            }
        }
    }

    private byte[] GenerateQrCodeBytes(string text)
    {
        using var qrGenerator = new QRCoder.QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.Q);
        using var qrCode = new QRCoder.PngByteQRCode(qrData);
        return qrCode.GetGraphic(5);
    }

    public Chat? FindChatById(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return null;
        return Chats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, chatId))
            ?? _allMasterChats.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, chatId));
    }

    public void MarkChatReadLocally(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return;
        var chat = FindChatById(chatId);
        if (chat != null && chat.UnreadCount > 0)
        {
            chat.UnreadCount = 0;
            chat.RefreshLastMessagePreview();
            UpdateTrayUnreadBadge();
            if (_chatRepository != null)
            {
                _ = _chatRepository.SaveAsync(chat);
            }
        }
    }

    public void UpdateTrayUnreadBadge()
    {
        var trayService = App.Current.Services.GetService<ITrayIconService>();
        if (trayService == null) return;

        bool showBadge = _settingsService.GetValue<bool>("ShowUnreadBadge", true);
        if (!showBadge)
        {
            trayService.SetBadgeCount(0);
            return;
        }

        int totalUnread = _allMasterChats.Count > 0
            ? _allMasterChats.Sum(c => Math.Max(0, c.UnreadCount))
            : Chats.Sum(c => Math.Max(0, c.UnreadCount));
        trayService.SetBadgeCount(totalUnread);
    }

    private bool TryMarkMessageNotified(string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return true;
        if (!_notifiedMessageIds.Add(messageId)) return false;

        _notifiedMessageOrder.Enqueue(messageId);
        while (_notifiedMessageOrder.Count > MaxNotifiedMessageIds)
        {
            var oldest = _notifiedMessageOrder.Dequeue();
            _notifiedMessageIds.Remove(oldest);
        }
        return true;
    }

    private static string FormatNotificationPreview(Message msg, string? fallbackPreview)
    {
        if (!string.IsNullOrWhiteSpace(msg.Content?.Text))
        {
            return msg.Content.Text;
        }

        return msg.Content?.Type switch
        {
            MessageContentType.Image => !string.IsNullOrWhiteSpace(msg.Content.Caption) ? $"Photo: {msg.Content.Caption}" : "Photo",
            MessageContentType.Video => !string.IsNullOrWhiteSpace(msg.Content.Caption) ? $"Video: {msg.Content.Caption}" : "Video",
            MessageContentType.Audio => "Voice message",
            MessageContentType.Document => !string.IsNullOrWhiteSpace(msg.Content.FileName) ? $"Document: {msg.Content.FileName}" : "Document",
            MessageContentType.Location => "Location",
            _ => !string.IsNullOrWhiteSpace(fallbackPreview) ? fallbackPreview : "New message"
        };
    }

    private void LoadMockData()
    {
        foreach (var chat in People.Providers.WhatsApp.WhatsAppTestData.GetTestingChats())
        {
            Chats.Add(chat);
        }
        _allMasterChats.Clear();
        _allMasterChats.AddRange(Chats);
        _ = RebuildContactsAsync();
    }
}
