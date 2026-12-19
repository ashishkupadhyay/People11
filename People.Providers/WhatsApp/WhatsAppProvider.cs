using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Interfaces;
using People.Core.Interfaces.Repositories;
using People.Core.Models;
using People.Interop;

namespace People.Providers.WhatsApp;

public class WhatsAppProvider : IWhatsAppProvider
{
    public string PlatformId => "WhatsApp";
    public string DisplayName => "WhatsApp";
    public ConnectionState ConnectionState { get; private set; } = ConnectionState.Disconnected;

    public bool IsAuthenticated
    {
        get
        {
            if (IsTestingMode) return true;
            try
            {
                var dbPath = GetSessionDbPath();
                if (!File.Exists(dbPath)) return false;
                return WhatsAppNative.wa_is_authenticated(dbPath) == 1;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsClientReady
    {
        get
        {
            if (IsTestingMode) return true;
            try
            {
                return HasClient && WhatsAppNative.wa_is_client_ready(_client) == 1;
            }
            catch
            {
                return false;
            }
        }
    }

    public event EventHandler<ConnectionStateChangedEventArgs>? ConnectionStateChanged;
    public event EventHandler<MessageReceivedEventArgs>? MessageReceived;
    public event EventHandler<ChatUpdatedEventArgs>? ChatUpdated;
    public event EventHandler<string>? QrCodeReceived;
    public event EventHandler<int>? SyncProgressChanged;
    public event EventHandler<string>? ChatMarkedRead;
    public event EventHandler<(string ChatId, string MessageId)>? MessageDeleted;
    public event EventHandler<(string MessageId, long BytesReceived, long TotalBytes)>? MediaDownloadProgress;
    public event EventHandler<MediaUploadProgress>? MediaUploadProgressChanged;
    public event EventHandler<string>? HistoryMessagesUpdated;
    public event EventHandler<(string ChatId, string? PictureUrl)>? ChatPictureUpdated;

    // Native client. Swapped for an invalid placeholder on disconnect and disposed off the UI thread;
    // in-flight calls keep the native client alive until they return (plan-01 §3, ARCH-FFI-03).
    private WhatsAppClientHandle _client = WhatsAppClientHandle.CreateInvalid();
    private bool HasClient => _client.IsUsable;
    private readonly ILogger<WhatsAppProvider>? _logger;
    private readonly ISettingsService? _settingsService;
    private readonly IChatRepository? _chatRepository;
    private readonly IMessageRepository? _messageRepository;
    private readonly IContactRepository? _contactRepository;
    // Shared with the repositories and the view models (F-SYNC-07).
    private readonly People.Core.Helpers.DeletedMessages _deletedMessages;

    // Static instance pointer for unmanaged C callbacks
    private static WhatsAppProvider? _activeInstance;

    // Set when the bridge DLL is missing or built for another ABI (ARCH-FFI-13); blocks connecting.
    private string? _bridgeLoadError;

    // Receives the bridge's event batches; kept alive for the process (the bridge holds a handle to it).
    private WhatsAppEventPump? _eventPump;

    private static readonly System.Net.Http.HttpClient _avatarHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(12)
    };
    private static readonly string _avatarCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "People",
        "Avatars",
        "whatsapp");

    // In-memory testing messages cache so sent messages persist during session
    private readonly List<Message> _testingMessages = new();

    // Outbox queue for offline message persistence and background dispatching. Texts only, in
    // order; media wait in _mediaOutbox.
    private readonly ConcurrentQueue<Message> _outboxQueue = new();
    // Media messages waiting to be sent again (ADR-P11), by ID. Apart from the text queue so their
    // uploads run side by side, as direct sends do, and a long upload never holds back a text
    // (plan-02 stage 2b retest 2, 2026-12-12: the second of two retried videos waited for the first).
    private readonly ConcurrentDictionary<string, Message> _mediaOutbox = new(StringComparer.Ordinal);
    // Failed attempts to send each message on the current connection; a reconnect clears them.
    private readonly ConcurrentDictionary<string, int> _outboxRetryCounts = new();
    // When the outbox may try a message again after a failed attempt (OutboxRetryDelay), so one
    // that keeps failing while the app looks connected isn't written every 1.5 s. A reconnect
    // clears it, so a waiting message goes at once.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _outboxNotBefore = new(StringComparer.Ordinal);
    // When the user last chose Retry on a message in this session: the outbox's two hours count
    // from then, not from when it was first sent.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _outboxRetriedAt = new(StringComparer.Ordinal);
    // IDs of the user's messages deleted in this session (DropFromOutbox). The queue can't drop an
    // item in the middle, so the outbox skips these when it reaches them, and nothing queues or
    // stores one of them again. Only the user's Retry clears an entry.
    private readonly ConcurrentDictionary<string, byte> _outboxDropped = new(StringComparer.Ordinal);
    // IDs of media sends whose upload is running right now (direct or from the outbox). The
    // outbox and the pending-message loader skip them, so one file is never uploaded twice at once.
    private readonly ConcurrentDictionary<string, byte> _mediaSendsInFlight = new();
    // The upload of each of the user's media messages being sent, as its bubble shows it (plan-02
    // stage 2b, UX-CHAT-32). The provider is the one owner of this state; an event for a message
    // not in here (one that already went, failed or was deleted) is late and ignored.
    private readonly ConcurrentDictionary<string, MediaUploadProgress> _mediaUploads = new(StringComparer.Ordinal);
    // Media messages whose file the server already has in this session: a later try only writes
    // the message (the bridge keeps it), so their bubbles don't show the ring again.
    private readonly ConcurrentDictionary<string, byte> _mediaUploaded = new(StringComparer.Ordinal);
    // Upload attempts the bridge reported as started and not yet ended. A byte count outside an
    // open attempt is a late one from the attempt before and is ignored.
    private readonly ConcurrentDictionary<string, byte> _openUploadAttempts = new(StringComparer.Ordinal);
    // Media messages the user cancelled. Whatever their send returns, they show "Not sent" and
    // the outbox drops them; only the user's Retry clears an entry.
    private readonly ConcurrentDictionary<string, byte> _cancelledUploads = new(StringComparer.Ordinal);
    // Part 2e: received photos and videos whose HD copy arrived this session. A download picks the
    // HD file for them even before the database save that marks them HD has landed.
    private readonly ConcurrentDictionary<string, byte> _hdMessageIds = new(StringComparer.Ordinal);
    // One text send at a time per chat (canonical ID). The composer no longer waits for a send
    // to finish, so without this a text typed while the previous one is still being written could
    // overtake it (REL-SEND-03).
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _chatSendGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<Message>> _memoryMessageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<TaskCompletionSource<bool>>> _pdoWaiters = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pdoAttemptedChats = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<string?>> _inflightPictureLookups = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<string?>> _inflightAvatarDownloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string?> _localAvatarPathCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastAvatarAttempt = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _outboxLock = new(1, 1);
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private readonly SemaphoreSlim _avatarBatchGate = new(1, 1);
    private readonly System.Threading.Channels.Channel<Message> _messageSaveChannel =
        System.Threading.Channels.Channel.CreateUnbounded<Message>(
            new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _providerLifetimeCts = new();
    private volatile int _chatsNotifyDirty;
    private int _chatsNotifyRunning;
    private System.Threading.Timer? _outboxTimer;
    private System.Threading.Timer? _watchdogTimer;
    private readonly Task _messageSaveLoop;
    // Stored messages to remove because they were deleted on another device. Their own loop, so
    // the thousands a first sync can bring go in a few batches.
    private readonly System.Threading.Channels.Channel<string> _messageDeleteChannel =
        System.Threading.Channels.Channel.CreateUnbounded<string>(
            new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
    private readonly Task _messageDeleteLoop;
    // Set once when the app is quitting: from then on nothing connects or sends (ShutdownAsync).
    private volatile bool _shuttingDown;
    private readonly Lock _shutdownLock = new();
    private Task? _shutdownTask;
    private DateTimeOffset _lastReconnectAttempt = DateTimeOffset.MinValue;

    public WhatsAppProvider(
        ILogger<WhatsAppProvider>? logger = null, 
        ISettingsService? settingsService = null,
        IChatRepository? chatRepository = null,
        IMessageRepository? messageRepository = null,
        IContactRepository? contactRepository = null,
        People.Core.Helpers.DeletedMessages? deletedMessages = null)
    {
        _deletedMessages = deletedMessages ?? new();
        _logger = logger;
        _settingsService = settingsService;
        _chatRepository = chatRepository;
        _messageRepository = messageRepository;
        _contactRepository = contactRepository;
        _activeInstance = this;
        // Keep the chat index's pictures current, so a chat list built from it later shows them.
        ChatPictureUpdated += (_, e) => UpdateIndexedPicture(e.ChatId, e.PictureUrl);

        try
        {
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        }
        catch { }

        _outboxTimer =new System.Threading.Timer(OnOutboxTimerTick, null, 1500, 1500);
        _watchdogTimer = new System.Threading.Timer(OnWatchdogTimerTick, null, 15000, 15000);
        _messageSaveLoop = Task.Run(() => RunMessagePersistenceLoopAsync(_providerLifetimeCts.Token));
        _messageDeleteLoop = Task.Run(() => RunMessageDeletionLoopAsync(_providerLifetimeCts.Token));

        InitializeClientAndCache();
    }

    private void InitializeClientAndCache()
    {
        if (IsTestingMode) return;

        // ARCH-FFI-13: refuse to drive a bridge built for another ABI. ConnectAsync reports this.
        _bridgeLoadError = WhatsAppNative.CheckAbiVersion();
        if (_bridgeLoadError != null)
        {
            _logger?.LogError("WhatsApp bridge check failed: {Reason}", _bridgeLoadError);
            return;
        }

        try
        {
            unsafe
            {
                WhatsAppNative.wa_register_log_callback(&OnNativeLog);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to register the bridge log callback.");
        }
        try
        {
            BridgeRequests.EnsureRegistered();
        }
        catch (Exception ex)
        {
            _bridgeLoadError = "The WhatsApp bridge could not be initialised.";
            _logger?.LogError(ex, "Failed to register the bridge completion callback.");
            return;
        }
        try
        {
            // One event stream for everything the bridge reports (plan-02 stage 2a).
            _eventPump = new WhatsAppEventPump(ApplyBridgeEvent, _logger, _providerLifetimeCts.Token);
            BridgeEvents.Register(_eventPump);
        }
        catch (Exception ex)
        {
            _bridgeLoadError = "The WhatsApp bridge could not be initialised.";
            _logger?.LogError(ex, "Failed to register the bridge event callback.");
            return;
        }
        try
        {
            var dbPath = GetSessionDbPath();
            if (File.Exists(dbPath) || File.Exists(dbPath + ".cache.json"))
            {
                // Synchronously load memory cache from disk (~40ms); do NOT create tokio runtime here
                WhatsAppNative.wa_load_cache(dbPath);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to initialize native cache on startup.");
        }
        _ = LoadPendingOutboxMessagesAsync();
    }

    // Testing mode fakes IsAuthenticated and serves sample data, so it must not exist in a
    // Release build (plan-01 §5, SEC-REL-01, security review S11).
#if DEBUG
    private bool IsTestingMode => _settingsService?.GetValue<bool>("WhatsAppTestingMode", false) ?? false;
#else
    private static bool IsTestingMode => false;
#endif

    public static string GetSessionDbPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(localAppData, "People");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "whatsapp_session.db");
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_shuttingDown) return;

        if (ConnectionState == ConnectionState.Connected && HasClient)
        {
            return;
        }

        if (IsTestingMode)
        {
            _logger?.LogInformation("WhatsApp is operating in Testing/Demo Mode.");
            await Task.Delay(50, ct);
            ConnectionState = ConnectionState.Connected;
            OnConnectionStateChanged(ConnectionState);
            return;
        }

        if (_bridgeLoadError != null)
        {
            ConnectionState = ConnectionState.Error;
            OnConnectionStateChanged(ConnectionState.Error, _bridgeLoadError);
            return;
        }

        try
        {
            if (!HasClient)
            {
                await Task.Run(() =>
                {
                    _client = WhatsAppNative.wa_create_client();
                }, ct);

                if (HasClient)
                {
                    _logger?.LogInformation("Successfully created WhatsApp client backend.");
                    var dbPath = GetSessionDbPath();
                    // Events arrive through the event stream registered at startup (plan-02 stage 2a).
                    await Task.Run(() => WhatsAppNative.wa_load_cache(dbPath), ct);
                }
            }

            if (HasClient)
            {
                if (IsAuthenticated)
                {
                    _logger?.LogInformation("WhatsApp is authenticated. Connecting backend socket...");
                    ConnectionState = ConnectionState.Connecting;
                    OnConnectionStateChanged(ConnectionState);
                    _lastReconnectAttempt = DateTimeOffset.UtcNow;
                    _ = LoadPendingOutboxMessagesAsync();

                    // Run authentication in background to connect socket & sync
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await AuthenticateAsync(ct);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogError(ex, "Background WhatsApp reconnect failed.");
                            ConnectionState = ConnectionState.Error;
                            OnConnectionStateChanged(ConnectionState.Error, ex.Message);
                        }
                    }, ct);
                }
                else
                {
                    ConnectionState = ConnectionState.Connecting;
                    OnConnectionStateChanged(ConnectionState);
                }
            }
            else
            {
                _logger?.LogError("Failed to create WhatsApp native client. Pointer is zero.");
                LogDiagnostic("Failed to create WhatsApp native client. Pointer is zero.");
                ConnectionState = ConnectionState.Error;
                OnConnectionStateChanged(ConnectionState, "Failed to create WhatsApp native client.");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Exception connecting to WhatsApp backend.");
            ConnectionState = ConnectionState.Error;
            OnConnectionStateChanged(ConnectionState, ex.Message);
        }
    }

    public async Task AuthenticateAsync(CancellationToken ct = default)
    {
        if (IsTestingMode)
        {
            _logger?.LogInformation("Bypassing authentication in Testing Mode.");
            return;
        }

        if (_shuttingDown) return;

        if (!HasClient)
        {
            _logger?.LogWarning("Attempted to authenticate without client pointer.");
            throw new InvalidOperationException("Client backend is not connected.");
        }

        await _authLock.WaitAsync(ct);
        try
        {
            if (_shuttingDown) return;
            var dbPath = GetSessionDbPath();
            _logger?.LogInformation("Authenticating WhatsApp with SQLite DB at '{DbPath}'", dbPath);

            await Task.Run(() => WhatsAppNative.wa_authenticate_qr(_client, dbPath), ct);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Exception during WhatsApp authentication.");
            throw;
        }
        finally
        {
            _authLock.Release();
        }
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        _logger?.LogInformation("Signing out of WhatsApp: stopping backend and clearing session.");
        _memoryMessageCache.Clear();
        ResetChatIndex();
        _pdoAttemptedChats.Clear();
        _localAvatarPathCache.Clear();
        _lastAvatarAttempt.Clear();
        _inflightPictureLookups.Clear();
        _inflightAvatarDownloads.Clear();
        lock (_mediaUploadLock)
        {
            // The bridge stops every upload at sign-out; the rings go with the account's data.
            _mediaUploads.Clear();
            _mediaUploaded.Clear();
            _openUploadAttempts.Clear();
            _cancelledUploads.Clear();
        }
        // Waiting messages belong to this account: none may go out from the next one.
        _outboxQueue.Clear();
        _mediaOutbox.Clear();
        _knownDownloadFailures.Clear();
        _deletedMessages.Clear();

        await DisconnectAsync();

        try
        {
            var dbPath = GetSessionDbPath();
            await Task.Run(() => WhatsAppNative.wa_clear_session(dbPath), ct);

            for (int i = 0; i < 15; i++)
            {
                bool anyLeft = File.Exists(dbPath)
                    || File.Exists(dbPath + "-shm")
                    || File.Exists(dbPath + "-wal");
                if (!anyLeft && !File.Exists(dbPath + ".cache.json"))
                    break;

                try
                {
                    if (File.Exists(dbPath)) File.Delete(dbPath);
                    if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm");
                    if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal");
                    var cachePath = dbPath + ".cache.json";
                    if (File.Exists(cachePath)) File.Delete(cachePath);
                    var tmpCachePath = dbPath + ".cache.json.tmp";
                    if (File.Exists(tmpCachePath)) File.Delete(tmpCachePath);
                }
                catch
                {
                    await Task.Delay(50, ct);
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to clean some WhatsApp session files.");
        }
    }

    public async Task ReauthenticateAsync(CancellationToken ct = default)
    {
        await SignOutAsync(ct);

        ConnectionState = ConnectionState.Connecting;
        OnConnectionStateChanged(ConnectionState);

        await ConnectAsync(ct);
        await AuthenticateAsync(ct);
    }

    // -----------------------------------------------------------------------------------------
    // Bridge events (plan-02 stage 2a). The bridge sends every event through one batched
    // stream; WhatsAppEventPump decodes each batch on a background task and calls
    // ApplyBridgeEvent once per event, in order. Nothing below runs on a bridge thread.
    // Event fields are checked before use (SEC-FFI-02).
    // -----------------------------------------------------------------------------------------

    /// <summary>The events that still matter once the app is quitting: the ones that store something.</summary>
    internal static bool IsSavedWhileShuttingDown(BridgeEvent ev) =>
        ev is MessageBridgeEvent or ChatsChangedBridgeEvent or ChatReadBridgeEvent or MessageDeletedBridgeEvent;

    /// <summary>Longest chat or message ID accepted from an event. Real ones are well under 100 characters.</summary>
    private const int MaxBridgeIdLength = 512;

    private static bool IsPlausibleBridgeId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= MaxBridgeIdLength && !id.AsSpan().ContainsAnyInRange('\0', '\u001f');

    internal void ApplyBridgeEvent(BridgeEvent ev)
    {
        // Quitting: the last messages and chat changes are still saved, but the disconnect the
        // app asked for isn't news (it would show as a lost connection or a sign-out).
        if (_shuttingDown && !IsSavedWhileShuttingDown(ev)) return;

        switch (ev)
        {
            case MessageBridgeEvent m when m.Message.ValueKind == JsonValueKind.Object:
                OnNativeMessageReceivedCore(m.Message);
                break;
            case ChatsChangedBridgeEvent c:
                ApplyChatsChanged(c);
                break;
            case SyncProgressBridgeEvent s when s.Percent is >= -1 and <= 100:
                OnNativeSyncProgressCore(s.Percent);
                break;
            case ChatReadBridgeEvent r when IsPlausibleBridgeId(r.ChatId):
                OnNativeChatReadCore(r.ChatId!);
                break;
            case MessageDeletedBridgeEvent del when IsPlausibleBridgeId(del.ChatId) && IsPlausibleBridgeId(del.MessageId):
                ApplyMessageDeleted(del.ChatId!, del.MessageId!);
                break;
            case HistoryChunkBridgeEvent h when IsPlausibleBridgeId(h.ChatId):
                OnNativeHistoryChunkReceivedCore(h.ChatId!);
                break;
            case ConnectionStateBridgeEvent cs when cs.State is >= -1 and <= 1:
                OnNativeConnectionStateChangedCore(cs.State);
                break;
            case PictureUpdatedBridgeEvent p when IsPlausibleBridgeId(p.ChatId) && (p.Url?.Length ?? 0) <= 4096:
                OnNativePictureUpdatedCore(p.ChatId!, p.Url ?? string.Empty);
                break;
            case DownloadProgressBridgeEvent d when IsPlausibleBridgeId(d.MessageId) && d.Written >= 0 && d.Total >= 0:
                MediaDownloadProgress?.Invoke(this, (d.MessageId!, d.Written, d.Total));
                break;
            case UploadProgressBridgeEvent u when IsPlausibleBridgeId(u.MessageId) && u.Done >= 0 && u.Total >= 0
                && u.Phase is "preparing" or "uploading" or "uploaded" or "stopped":
                ApplyUploadProgress(u.MessageId!, u.Phase, u.Done, u.Total);
                break;
            case QrBridgeEvent q when !string.IsNullOrEmpty(q.Code) && q.Code.Length <= 4096:
                OnNativeQrReceivedCore(q.Code);
                break;
            case AuthenticatedBridgeEvent:
                OnNativeAuthSuccessCore();
                break;
            case ErrorBridgeEvent e:
                OnNativeErrorCore(e.Message);
                break;
            default:
                // An unknown event type, or one whose fields failed the checks above.
                _logger?.LogDebug("Ignored a {EventType} bridge event.", ev.GetType().Name);
                break;
        }
    }

    private static void OnNativeErrorCore(string? err)
    {
        if (_activeInstance == null) return;
        if (err != null && err.Length > 2048) err = err[..2048];
        _activeInstance._logger?.LogError("WhatsApp backend error: {Error}", err);
        LogDiagnostic($"WhatsApp backend error: {err}");
        _activeInstance.ConnectionState = ConnectionState.Error;
        _activeInstance.OnConnectionStateChanged(ConnectionState.Error, err);
    }

    private static void OnNativeQrReceivedCore(string qr)
    {
        if (_activeInstance == null) return;
        _activeInstance._logger?.LogInformation("Received QR string from WhatsApp backend.");
        _activeInstance.QrCodeReceived?.Invoke(_activeInstance, qr);
    }

    private static void OnNativeAuthSuccessCore()
    {
        if (_activeInstance == null) return;
        _activeInstance._logger?.LogInformation("WhatsApp authenticated successfully.");
        _activeInstance.ConnectionState = ConnectionState.Connected;
        _activeInstance.OnConnectionStateChanged(ConnectionState.Connected);
        _activeInstance.ResetOutboxRetries();
        _ = _activeInstance.LoadPendingOutboxMessagesAsync();
        _ = _activeInstance.ProcessOutboxQueueAsync();
        _activeInstance.ChatUpdated?.Invoke(_activeInstance, new ChatUpdatedEventArgs());
    }

    private static void OnNativeSyncProgressCore(int progress)
    {
        if (_activeInstance == null) return;
        if (progress >= 100)
        {
            _activeInstance._latestSyncedChats = null;
        }
        _activeInstance._logger?.LogInformation("WhatsApp sync progress: {Progress}%", progress);
        _activeInstance.SyncProgressChanged?.Invoke(_activeInstance, progress);
    }

    private static void OnNativeHistoryChunkReceivedCore(string rawChatId)
    {
        if (_activeInstance == null) return;
        _activeInstance._latestSyncedChats = null;

        var instance = _activeInstance;
        var cleanId = rawChatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? rawChatId[3..] : rawChatId;
        var bareUser = cleanId.Split('@')[0].Split(':')[0];

        // Wake any awaiting GetOlderMessagesAsync calls for this chat (match canonical ID or bare user across LID/PN aliases)
        bool wokePdoWaiter = false;
        foreach (var kvp in instance._pdoWaiters)
        {
            var waiterBare = kvp.Key.Split('@')[0].Split(':')[0];
            if (string.Equals(kvp.Key, cleanId, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(bareUser) && bareUser.Length >= 5 && string.Equals(waiterBare, bareUser, StringComparison.OrdinalIgnoreCase)))
            {
                lock (kvp.Value)
                {
                    foreach (var tcs in kvp.Value)
                    {
                        if (tcs.TrySetResult(true))
                        {
                            wokePdoWaiter = true;
                        }
                    }
                }
            }
        }

        if (wokePdoWaiter)
        {
            return;
        }

        var cleanKey = instance.CanonicalizeCacheKey(cleanId);
        var (nativeSyncing, _) = instance.GetNativeSyncStatus();
        if (nativeSyncing && !instance._memoryMessageCache.ContainsKey(cleanKey))
        {
            instance.HistoryMessagesUpdated?.Invoke(instance, cleanId);
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (instance.HasClient)
                {
                    var latest = instance.ReadMessagesFromNative(instance._client, cleanId, 0, 60);
                    if (latest.Count > 0)
                    {
                        instance.UpsertMemoryCacheMessages(cleanId, latest);
                        if (instance._messageRepository != null)
                        {
                            foreach (var m in latest)
                            {
                                instance._messageSaveChannel.Writer.TryWrite(CloneMessage(m));
                            }
                        }
                    }
                }
                instance.HistoryMessagesUpdated?.Invoke(instance, cleanId);
            }
            catch { }
        });
    }

    private static void OnNativeConnectionStateChangedCore(int state)
    {
        if (_activeInstance == null) return;
        var instance = _activeInstance;
        if (state == 1)
        {
            instance._lastAvatarAttempt.Clear();
            if (instance.ConnectionState != ConnectionState.Connected)
            {
                instance.ConnectionState = ConnectionState.Connected;
                instance.OnConnectionStateChanged(ConnectionState.Connected);
            }
        }
        else if (state == 0)
        {
            if (instance.ConnectionState == ConnectionState.Connected)
            {
                instance.ConnectionState = ConnectionState.Connecting;
                instance.OnConnectionStateChanged(ConnectionState.Connecting);
            }
            // Messages queued while the dead connection still looked alive: keep reconnect waits short.
            if (!instance.OutboxIsEmpty)
            {
                instance.RequestReconnect(ReconnectReason.MessageWaiting);
            }
        }
        else if (state < 0)
        {
            instance.ConnectionState = ConnectionState.Error;
            instance.OnConnectionStateChanged(ConnectionState.Error, "WhatsApp connection interrupted or logged out.");
        }
    }

    private static void OnNativeChatReadCore(string rawChatId)
    {
        if (_activeInstance == null) return;

        var cleanId = rawChatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? rawChatId[3..] : rawChatId;
        _activeInstance._logger?.LogInformation("WhatsApp chat read notification received from backend for {ChatId}", cleanId);

        _ = Task.Run(async () =>
        {
            try
            {
                if (_activeInstance._chatRepository != null)
                {
                    var chat = await _activeInstance._chatRepository.GetByIdAsync(cleanId)
                        ?? await _activeInstance._chatRepository.GetByIdAsync("wa_" + cleanId);
                    if (chat != null && chat.UnreadCount > 0)
                    {
                        chat.UnreadCount = 0;
                        await _activeInstance._chatRepository.SaveAsync(chat);
                    }
                }
            }
            catch (Exception ex)
            {
                _activeInstance._logger?.LogWarning(ex, "Failed to clear unread count in SQLite for {ChatId}", cleanId);
            }
        });

        _activeInstance.ChatMarkedRead?.Invoke(_activeInstance, cleanId);
    }

    /// <summary>
    /// The user deleted a message for themselves on another device, or this is the echo of a delete
    /// made here (F-SYNC-07). Idempotent: a message that isn't here any more changes nothing.
    /// </summary>
    private void ApplyMessageDeleted(string chatId, string messageId)
    {
        // First, so no copy on its way is stored or shown from here on.
        _deletedMessages.Add(messageId);
        // Sent here and deleted on the phone before its ack came back: it must not go out again.
        DropFromOutbox(messageId);
        if (_mediaUploads.ContainsKey(messageId)) EndMediaUpload(messageId, forget: true);
        RemoveFromMemoryCache(chatId, messageId);
        _messageDeleteChannel.Writer.TryWrite(messageId);
        MessageDeleted?.Invoke(this, (chatId, messageId));
    }

    private void RemoveFromMemoryCache(string chatId, string messageId)
    {
        if (!_memoryMessageCache.TryGetValue(CanonicalizeCacheKey(chatId), out var cached)) return;
        lock (cached)
        {
            cached.RemoveAll(m => string.Equals(m.Id, messageId, StringComparison.Ordinal));
        }
    }

    /// <summary>Removes messages deleted on another device from the database, in batches.</summary>
    private async Task RunMessageDeletionLoopAsync(CancellationToken ct)
    {
        var reader = _messageDeleteChannel.Reader;
        var batch = new List<string>();
        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                batch.Clear();
                while (batch.Count < 400 && reader.TryRead(out var id)) batch.Add(id);
                if (_messageRepository == null) continue;
                try
                {
                    var removed = await _messageRepository.DeleteManyAsync(batch).ConfigureAwait(false);
                    // Counts only (SEC-LOG-01).
                    _logger?.LogInformation("Deleted for me: {Received} received, {Removed} were stored here.", batch.Count, removed);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to remove {Count} deleted messages from SQLite", batch.Count);
                }
                // The chat list reads its previews again.
                if (!_shuttingDown) ChatUpdated?.Invoke(this, new ChatUpdatedEventArgs());
            }
        }
        catch (OperationCanceledException) { }
    }

    private readonly SemaphoreSlim _chatsSyncSemaphore = new(1, 1);
    private IReadOnlyList<Chat>? _latestSyncedChats;
    private DateTimeOffset _latestSyncedAtUtc;

    // The chat list as the bridge last described it, kept current by chatsChanged events
    // (plan-02 stage 2a). While it is live, GetChatsAsync serves it without asking the bridge
    // for the whole list again. Entries are replaced, never changed in place, because the chat
    // list page holds on to the Chat objects it was given.
    private readonly Lock _chatIndexLock = new();
    private readonly Dictionary<string, Chat> _chatIndex = new(StringComparer.OrdinalIgnoreCase);
    private bool _chatIndexLive;
    private IReadOnlyList<Chat>? _chatIndexSnapshot;
    private HashSet<string>? _fullListSeen;
    private readonly SemaphoreSlim _chatSaveGate = new(1, 1);

    /// <summary>
    /// Applies a chatsChanged event: merges the changed chats, saves only those, and tells the UI
    /// once the last part of the change has arrived.
    /// </summary>
    private void ApplyChatsChanged(ChatsChangedBridgeEvent change)
    {
        var changed = new List<Chat>(change.Chats?.Count ?? 0);
        bool live;
        var fullListDone = false;
        lock (_chatIndexLock)
        {
            if (change.Full)
            {
                // The parts of a full list are merged like any change (so the old entries still
                // lend their avatar paths); chats missing from every part are dropped after the last.
                _fullListSeen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _chatIndexLive = true;
            }

            live = _chatIndexLive;
            if (live)
            {
                foreach (var dto in change.Chats ?? [])
                {
                    if (!IsPlausibleBridgeId(dto?.Id)) continue;
                    _chatIndex.TryGetValue(dto!.Id!, out var previous);
                    var chat = ConvertNativeChat(dto, previous);
                    if (chat == null)
                    {
                        _chatIndex.Remove(dto.Id!);
                        continue;
                    }
                    _chatIndex[chat.Id] = chat;
                    _fullListSeen?.Add(chat.Id);
                    changed.Add(chat);
                }
                foreach (var id in change.Removed ?? [])
                {
                    if (IsPlausibleBridgeId(id)) _chatIndex.Remove(id);
                }
                if (change.Full && !change.More && _fullListSeen != null)
                {
                    var seen = _fullListSeen;
                    foreach (var stale in _chatIndex.Keys.Where(k => !seen.Contains(k)).ToList())
                    {
                        _chatIndex.Remove(stale);
                    }
                    _fullListSeen = null;
                    fullListDone = true;
                }
                _chatIndexSnapshot = null;
            }
        }

        if (!live)
        {
            // No full list yet (it arrives with the first change of each connection): fall back
            // to reading the whole list, as before.
            ScheduleChatsUpdatedCoalesced();
            return;
        }

        _latestSyncedChats = null;
        var toSave = changed.FindAll(c => !PreviewWasDeletedHere(c));
        if (toSave.Count > 0 && _chatRepository != null)
        {
            _ = Task.Run(async () =>
            {
                await _chatSaveGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    try
                    {
                        await _chatRepository.SaveManyAsync(toSave).ConfigureAwait(false);
                    }
                    catch (Exception first) when (first is not OperationCanceledException)
                    {
                        // Another save (the message save loop, or the chat list page) inserted one
                        // of these chats or their last messages first. The bridge only sends a chat
                        // again when it changes, so try once more now that those rows exist.
                        await _chatRepository.SaveManyAsync(toSave).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { _logger?.LogWarning(ex, "Failed to save {Count} changed chats.", toSave.Count); }
                finally { _chatSaveGate.Release(); }
            });
        }
        if (!change.More)
        {
            ChatUpdated?.Invoke(this, new ChatUpdatedEventArgs());
        }
        if (fullListDone)
        {
            FillMissingPicturesFromRepository();
        }
    }

    /// <summary>
    /// After a full list, chats the bridge has no avatar for take the one saved in people.db, as
    /// the old whole-list read did. Entries are replaced, and the UI hears about each one.
    /// </summary>
    private void FillMissingPicturesFromRepository()
    {
        var repo = _chatRepository;
        if (repo == null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                List<Chat> missing;
                lock (_chatIndexLock)
                {
                    missing = _chatIndex.Values.Where(c => string.IsNullOrEmpty(c.PictureUrl)).ToList();
                }
                if (missing.Count == 0) return;

                var picMap = await repo.GetPictureUrlsByPlatformAsync(PlatformId).ConfigureAwait(false);
                if (picMap.Count == 0) return;

                var found = new List<(Chat Old, string Url)>();
                foreach (var chat in missing)
                {
                    if (TryResolvePictureFromMap(picMap, chat.Id, out var pic) && !string.IsNullOrWhiteSpace(pic))
                    {
                        found.Add((chat, TryFindExistingLocalAvatar(chat.Id, pic) ?? pic));
                    }
                }
                if (found.Count == 0) return;

                var filled = new List<(string Key, string Url)>(found.Count);
                lock (_chatIndexLock)
                {
                    foreach (var (old, url) in found)
                    {
                        // Skip a chat that changed meanwhile; its new version decided its own picture.
                        if (!_chatIndex.TryGetValue(old.Id, out var current) || !ReferenceEquals(current, old)) continue;
                        _chatIndex[old.Id] = new Chat
                        {
                            Id = old.Id,
                            PlatformId = old.PlatformId,
                            Title = old.Title,
                            IsGroup = old.IsGroup,
                            UnreadCount = old.UnreadCount,
                            LastMessageTime = old.LastMessageTime,
                            LastMessage = old.LastMessage,
                            PictureUrl = url,
                        };
                        filled.Add((old.Id, url));
                    }
                    if (filled.Count > 0) _chatIndexSnapshot = null;
                }
                foreach (var (id, url) in filled)
                {
                    ChatPictureUpdated?.Invoke(this, (CanonicalizeCacheKey(id), url));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to fill chat pictures from the local database.");
            }
        }, _providerLifetimeCts.Token);
    }

    /// <summary>
    /// Copies of index entries for a caller. Callers change the chats they get (titles, unread
    /// counts, pictures, sometimes from a background thread) and the chat list page shows them,
    /// so the index must never hand out its own objects: that's how the old whole-list read
    /// worked, and sharing them broke avatar updates in the 2026-12-10 retest.
    /// </summary>
    private static List<Chat> CopyChats(IReadOnlyList<Chat> chats)
    {
        var copies = new List<Chat>(chats.Count);
        foreach (var c in chats)
        {
            copies.Add(CopyChat(c));
        }
        return copies;
    }

    internal static Chat CopyChat(Chat c) => new()
    {
        Id = c.Id,
        PlatformId = c.PlatformId,
        Title = c.Title,
        IsGroup = c.IsGroup,
        UnreadCount = c.UnreadCount,
        PictureUrl = c.PictureUrl,
        LastMessageTime = c.LastMessageTime,
        LastMessage = c.LastMessage != null ? CloneMessage(c.LastMessage) : null,
    };

    /// <summary>Replaces an index entry with a copy that has the new picture (entries are never changed in place).</summary>
    private void UpdateIndexedPicture(string chatId, string? pictureUrl)
    {
        if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(pictureUrl)) return;
        lock (_chatIndexLock)
        {
            if (!_chatIndexLive) return;
            var key = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
            if (!_chatIndex.TryGetValue(key, out var current) || string.Equals(current.PictureUrl, pictureUrl, StringComparison.Ordinal)) return;
            var updated = CopyChat(current);
            updated.PictureUrl = pictureUrl;
            _chatIndex[current.Id] = updated;
            _chatIndexSnapshot = null;
        }
    }

    /// <summary>The live chat list, newest first, or null when the index isn't live.</summary>
    private IReadOnlyList<Chat>? GetLiveChatList()
    {
        lock (_chatIndexLock)
        {
            if (!_chatIndexLive) return null;
            return _chatIndexSnapshot ??= _chatIndex.Values
                .OrderByDescending(c => c.LastMessageTime)
                .ToList();
        }
    }

    private void ResetChatIndex()
    {
        lock (_chatIndexLock)
        {
            _chatIndex.Clear();
            _chatIndexSnapshot = null;
            _fullListSeen = null;
            _chatIndexLive = false;
        }
    }

    private async Task<IReadOnlyList<Chat>> FetchAndPersistNativeChatsAsync(bool persistToDb, CancellationToken ct = default)
    {
        if (!HasClient) return Array.Empty<Chat>();

        await _chatsSyncSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var chats = await FetchChatsFromNativeAsync(ct).ConfigureAwait(false);
            if (chats.Count > 0 && _chatRepository != null)
            {
                try
                {
                    var picMap = await _chatRepository.GetPictureUrlsByPlatformAsync(PlatformId).ConfigureAwait(false);
                    foreach (var rc in chats)
                    {
                        if (string.IsNullOrEmpty(rc.PictureUrl) &&
                            TryResolvePictureFromMap(picMap, rc.Id, out var cachedPic))
                        {
                            rc.PictureUrl = TryFindExistingLocalAvatar(rc.Id, cachedPic) ?? cachedPic;
                        }
                        else
                        {
                            var localPic = TryFindExistingLocalAvatar(rc.Id, rc.PictureUrl);
                            if (!string.IsNullOrEmpty(localPic))
                            {
                                rc.PictureUrl = localPic;
                            }
                        }
                    }
                }
                catch { }

                _latestSyncedChats = chats;
                _latestSyncedAtUtc = DateTimeOffset.UtcNow;

                var toSave = chats.Where(c => !PreviewWasDeletedHere(c)).ToList();
                if (persistToDb)
                {
                    try { await _chatRepository.SaveManyAsync(toSave).ConfigureAwait(false); } catch { }
                }
                else
                {
                    var snapshot = toSave;
                    _ = Task.Run(async () =>
                    {
                        try { await _chatRepository.SaveManyAsync(snapshot).ConfigureAwait(false); } catch { }
                    }, CancellationToken.None);
                }
            }
            return chats;
        }
        finally
        {
            _chatsSyncSemaphore.Release();
        }
    }

    private static void ScheduleChatsUpdatedCoalesced()
    {
        var instance = _activeInstance;
        if (instance == null) return;

        Interlocked.Exchange(ref instance._chatsNotifyDirty, 1);
        if (Interlocked.CompareExchange(ref instance._chatsNotifyRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(80).ConfigureAwait(false);
                while (true)
                {
                    Interlocked.Exchange(ref instance._chatsNotifyDirty, 0);

                    if (instance._chatRepository != null && instance.HasClient)
                    {
                        await instance.FetchAndPersistNativeChatsAsync(persistToDb: true).ConfigureAwait(false);
                    }

                    instance.ChatUpdated?.Invoke(instance, new ChatUpdatedEventArgs());

                    await Task.Delay(250).ConfigureAwait(false);
                    if (Interlocked.CompareExchange(ref instance._chatsNotifyDirty, 0, 0) == 0)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                instance._logger?.LogError(ex, "Failed to persist updated chats to SQLite repository.");
            }
            finally
            {
                Interlocked.Exchange(ref instance._chatsNotifyRunning, 0);
                if (Interlocked.CompareExchange(ref instance._chatsNotifyDirty, 0, 0) != 0)
                {
                    ScheduleChatsUpdatedCoalesced();
                }
            }
        });
    }

    private static string? GetOptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static long? GetOptionalInt64(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val) ? val : null;

    private static int? GetOptionalInt32(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val) ? val : null;

    private static bool GetOptionalBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static void OnNativeMessageReceivedCore(JsonElement root)
    {
        if (_activeInstance == null) return;
        {
            try
            {
                var reactionsList = new List<MessageReaction>();
                if (root.TryGetProperty("reactionDetails", out var rdProp) && rdProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var elem in rdProp.EnumerateArray())
                    {
                        var mr = elem.Deserialize(WhatsAppBridgeJsonContext.Default.MessageReaction);
                        if (mr != null && !string.IsNullOrEmpty(mr.Emoji))
                            reactionsList.Add(mr);
                    }
                }
                else if (root.TryGetProperty("reactions", out var rProp) && rProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var elem in rProp.EnumerateArray())
                    {
                        if (elem.ValueKind == JsonValueKind.String)
                        {
                            var str = elem.GetString();
                            if (!string.IsNullOrEmpty(str))
                                reactionsList.Add(new MessageReaction { Emoji = str, SenderId = "peer", SenderName = null, IsFromMe = false });
                        }
                        else if (elem.ValueKind == JsonValueKind.Object)
                        {
                            var mr = elem.Deserialize(WhatsAppBridgeJsonContext.Default.MessageReaction);
                            if (mr != null && !string.IsNullOrEmpty(mr.Emoji))
                                reactionsList.Add(mr);
                        }
                    }
                }

                string text = GetOptionalString(root, "text") ?? string.Empty;
                string mediaType = GetOptionalString(root, "mediaType") ?? "text";
                string? mediaUrl = GetOptionalString(root, "mediaUrl");
                string? fileName = GetOptionalString(root, "fileName");
                long? fileSize = GetOptionalInt64(root, "fileSize");
                string? mimeType = GetOptionalString(root, "mimeType");
                string? thumbB64 = GetOptionalString(root, "thumbnailBase64");
                string? caption = GetOptionalString(root, "caption");
                int? duration = GetOptionalInt32(root, "durationSeconds");

                var contentType = ParseContentType(mediaType);
                if (contentType == MessageContentType.Text && !string.IsNullOrEmpty(text))
                {
                    if (text == "📷 Photo" || text.StartsWith("📷 Photo:"))
                    {
                        contentType = MessageContentType.Image;
                        caption ??= (text.Length > 9 && text.StartsWith("📷 Photo: ")) ? text[10..].Trim() : null;
                        text = string.Empty;
                    }
                    else if (text == "🎥 Video" || text.StartsWith("🎥 Video:"))
                    {
                        contentType = MessageContentType.Video;
                        caption ??= (text.Length > 9 && text.StartsWith("🎥 Video: ")) ? text[10..].Trim() : null;
                        text = string.Empty;
                    }
                    else if (text.StartsWith("📄 "))
                    {
                        contentType = MessageContentType.Document;
                        fileName ??= text.Length > 2 ? text[2..].Trim() : "Document";
                        text = string.Empty;
                    }
                }

                bool isOutgoingMsg = GetOptionalBool(root, "isOutgoing");
                bool isRevoked = GetOptionalBool(root, "isRevoked")
                    || mediaType == "revoked"
                    || text == "You deleted this message"
                    || text == "This message was deleted";

                if (isRevoked)
                {
                    contentType = MessageContentType.Text;
                    text = isOutgoingMsg ? "You deleted this message" : "This message was deleted";
                    caption = null;
                    mediaUrl = null;
                    fileName = null;
                    fileSize = null;
                    mimeType = null;
                    thumbB64 = null;
                    duration = null;
                }

                // Filter out empty protocol / stub messages (unless it's an alert/notice with text or real media or revoked)
                if (!isRevoked && contentType == MessageContentType.Text && string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                var localDownloaded = !string.IsNullOrEmpty(mediaUrl) && File.Exists(mediaUrl);

                // Part 2e (UX-CHAT-35): the bridge sends the photo or video again, marked HD, when
                // its HD copy arrives; from then on a download fetches the HD file.
                bool isHd = !isRevoked && GetOptionalBool(root, "isHd")
                    && contentType is MessageContentType.Image or MessageContentType.Video;
                if (isHd && GetOptionalString(root, "id") is { Length: > 0 } hdId)
                {
                    _activeInstance._hdMessageIds.TryAdd(hdId, 0);
                }

                var rawChatId = GetOptionalString(root, "chatId") ?? string.Empty;
                var canonChatId = rawChatId;
                try
                {
                    var ptr = WhatsAppNative.wa_canonicalize_chat_id(rawChatId);
                    if (ptr != IntPtr.Zero)
                    {
                        try { canonChatId = Marshal.PtrToStringUTF8(ptr) ?? rawChatId; }
                        finally { WhatsAppNative.wa_free_string(ptr); }
                    }
                }
                catch { }

                var msg = new Message
                {
                    Id = GetOptionalString(root, "id") ?? Guid.NewGuid().ToString(),
                    ChatId = canonChatId,
                    SenderId = GetOptionalString(root, "senderId") ?? string.Empty,
                    SenderName = GetOptionalString(root, "senderName"),
                    PlatformId = "WhatsApp",
                    Content = new MessageContent
                    {
                        Text = (contentType == MessageContentType.Text) ? text : string.Empty,
                        Type = contentType,
                        MediaUrl = mediaUrl,
                        LocalFilePath = localDownloaded ? mediaUrl : null,
                        FileName = fileName,
                        FileSize = fileSize,
                        MimeType = mimeType,
                        ThumbnailUrl = thumbB64,
                        Caption = caption,
                        DurationSeconds = duration,
                        IsHd = isHd
                    },
                    Timestamp = GetOptionalInt64(root, "timestamp") is long tsSec ? DateTimeOffset.FromUnixTimeSeconds(tsSec) : DateTimeOffset.UtcNow,
                    // SEC-FFI-02: a status outside the enum would pass every merge check unpredictably.
                    Status = GetOptionalInt32(root, "status") is int stVal && People.Core.Helpers.MessageStatusRules.IsKnown(stVal)
                        ? (MessageStatus)stVal
                        : (isOutgoingMsg ? MessageStatus.Sent : MessageStatus.Delivered),
                    IsOutgoing = isOutgoingMsg,
                    IsEdited = GetOptionalBool(root, "isEdited"),
                    IsRevoked = isRevoked,
                    QuotedText = GetOptionalString(root, "quotedText"),
                    QuotedSender = GetOptionalString(root, "quotedSender"),
                    QuotedMessageId = GetOptionalString(root, "quotedMessageId"),
                    QuotedParticipant = GetOptionalString(root, "quotedParticipant"),
                    Reactions = reactionsList
                };

                // A late ack for a message the user deleted while it was sending must not bring it
                // back. A revoke still goes through, so "You deleted this message" is kept.
                // One deleted for the user, here or on the phone, never comes back at all.
                if (_activeInstance._deletedMessages.Contains(msg.Id) ||
                    (msg.IsOutgoing && !msg.IsRevoked && _activeInstance.WasDeletedWhileSending(msg.Id)))
                {
                    return;
                }

                _activeInstance.EnrichLocalMessagesFromNative(new[] { msg });

                var shouldAutoDownload = contentType switch
                {
                    MessageContentType.Image => _activeInstance._settingsService?.GetValue<bool>("WhatsAppAutoDownloadPhotos", true) ?? true,
                    MessageContentType.Video => _activeInstance._settingsService?.GetValue<bool>("WhatsAppAutoDownloadVideos", false) ?? false,
                    MessageContentType.Document => _activeInstance._settingsService?.GetValue<bool>("WhatsAppAutoDownloadDocuments", true) ?? true,
                    _ => false
                };

                if (shouldAutoDownload && !localDownloaded && (contentType == MessageContentType.Image || contentType == MessageContentType.Video || contentType == MessageContentType.Document))
                {
                    var dlChatId = msg.ChatId;
                    var dlMsgId = msg.Id;
                    var dlFileName = msg.Content.FileName;
                    var dlSnapshot = CloneMessage(msg);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var downloadedPath = (await _activeInstance.DownloadMediaAsync(dlChatId, dlMsgId, dlFileName)).Path;
                            if (!string.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath) &&
                                !_activeInstance._deletedMessages.Contains(dlMsgId))
                            {
                                dlSnapshot.Content.LocalFilePath = downloadedPath;
                                _activeInstance._messageSaveChannel.Writer.TryWrite(CloneMessage(dlSnapshot));
                                var canonDlKey = _activeInstance.CanonicalizeCacheKey(dlChatId);
                                if (_activeInstance._memoryMessageCache.ContainsKey(canonDlKey))
                                {
                                    _activeInstance.UpsertMemoryCacheMessages(canonDlKey, new[] { dlSnapshot });
                                }
                                _activeInstance.MessageReceived?.Invoke(_activeInstance, new MessageReceivedEventArgs(CloneMessage(dlSnapshot)));
                            }
                        }
                        catch { }
                    });
                }

                // Batch-persist to SQLite cleanly without lock contention during multi-day catch-up sync
                _activeInstance._messageSaveChannel.Writer.TryWrite(CloneMessage(msg));

                var cleanChat = _activeInstance.CanonicalizeCacheKey(msg.ChatId);
                if (!string.IsNullOrEmpty(cleanChat) && _activeInstance._memoryMessageCache.ContainsKey(cleanChat))
                {
                    _activeInstance.UpsertMemoryCacheMessages(cleanChat, new[] { msg });
                }
                if (!msg.IsOutgoing &&
                    !string.IsNullOrWhiteSpace(msg.SenderId) &&
                    !msg.SenderId.Equals("peer", StringComparison.OrdinalIgnoreCase) &&
                    People.Core.Helpers.ContactNameHelper.GetNameRank(msg.SenderName) >= People.Core.Helpers.ContactNameHelper.RankPushName)
                {
                    _activeInstance.PropagateSenderNameToCachedMessages(msg.SenderId, msg.SenderName!);
                }

                _activeInstance.MessageReceived?.Invoke(_activeInstance, new MessageReceivedEventArgs(CloneMessage(msg)));
            }
            catch (Exception ex)
            {
                _activeInstance._logger?.LogError(ex, "Failed to parse incoming native message JSON.");
            }
        }
    }

    public async Task DisconnectAsync()
    {
        // Unpublish the client first so new calls see "no client", then dispose. Disposing only
        // drops this reference: wa_destroy_client runs once the last in-flight native call returns.
        var client = Interlocked.Exchange(ref _client, WhatsAppClientHandle.CreateInvalid());
        if (!client.IsInvalid)
        {
            await Task.Run(client.Dispose);
        }

        ConnectionState = ConnectionState.Disconnected;
        OnConnectionStateChanged(ConnectionState);
    }

    // Limits for closing on quit. Each is far above what its step normally takes; they only keep
    // a dead network or a stuck disk from holding the process. The bridge's own steps add up to 7 s.
    private static readonly TimeSpan BridgeQuitLimit = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan PendingWorkLimit = TimeSpan.FromSeconds(3);

    public Task ShutdownAsync()
    {
        lock (_shutdownLock)
        {
            return _shutdownTask ??= Task.Run(ShutdownCoreAsync);
        }
    }

    /// <summary>
    /// Closes WhatsApp before the app exits (Ashish, 2026-12-18). The order matters: the bridge
    /// stops receiving and hands over its last events, the pump applies them, and only then does
    /// the save queue close. A message still being sent keeps its clock in the store and goes out
    /// on the next start (ADR-P11).
    /// </summary>
    private async Task ShutdownCoreAsync()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _shuttingDown = true;
        StopTimersAndNetworkEvents();

        var bridge = BridgeStatus.NoClient;
        await RunShutdownStepAsync("bridge", BridgeQuitLimit, async () =>
        {
            if (HasClient)
            {
                bridge = (await WhatsAppCommands.PrepareQuitAsync(_client).ConfigureAwait(false)).Status;
            }
        }).ConfigureAwait(false);
        await RunShutdownStepAsync("client", PendingWorkLimit, DisconnectAsync).ConfigureAwait(false);
        await RunShutdownStepAsync("events", PendingWorkLimit, () => _eventPump?.CompleteAsync() ?? Task.CompletedTask).ConfigureAwait(false);
        _messageSaveChannel.Writer.TryComplete();
        _messageDeleteChannel.Writer.TryComplete();
        await RunShutdownStepAsync("saves", PendingWorkLimit, () => Task.WhenAll(_messageSaveLoop, _messageDeleteLoop)).ConfigureAwait(false);

        _logger?.LogInformation(
            "WhatsApp closed in {Ms:F0} ms (bridge: {Status}).",
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            bridge);
    }

    /// <summary>One step of closing: a failure or a timeout is logged, and the next step still runs.</summary>
    private async Task RunShutdownStepAsync(string step, TimeSpan limit, Func<Task> run)
    {
        try
        {
            await run().WaitAsync(limit).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Closing WhatsApp: the {Step} step didn't finish ({ErrorKind}).", step, ex.GetType().Name);
        }
    }

    private void StopTimersAndNetworkEvents()
    {
        try
        {
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
        catch { }
        _outboxTimer?.Dispose();
        _watchdogTimer?.Dispose();
    }

    public async Task<IReadOnlyList<Chat>> GetChatsAsync(int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        if (IsTestingMode)
        {
            return GetTestingChats();
        }

        // 1. If native bridge is initialized, return recent coalesced snapshot or fetch once without duplicate DB writes
        if (HasClient)
        {
            // The live list kept current by chatsChanged events (plan-02 stage 2a) needs no
            // round trip to the bridge.
            var live = offset == 0 ? GetLiveChatList() : null;
            if (live != null && live.Count > 0)
            {
                PrewarmTopMemoryCaches(live);
                var copies = CopyChats(live);
                await KeepStoredPreviewDeletionsAsync(copies).ConfigureAwait(false);
                return copies;
            }

            IReadOnlyList<Chat> remoteChats;
            var cachedSnap = _latestSyncedChats;
            if (offset == 0 && cachedSnap != null && cachedSnap.Count > 0 &&
                (DateTimeOffset.UtcNow - _latestSyncedAtUtc).TotalMilliseconds < 1500)
            {
                remoteChats = cachedSnap;
            }
            else
            {
                remoteChats = await FetchAndPersistNativeChatsAsync(persistToDb: false, ct).ConfigureAwait(false);
            }

            if (remoteChats.Count > 0)
            {
                PrewarmTopMemoryCaches(remoteChats);
                await KeepStoredPreviewDeletionsAsync(remoteChats).ConfigureAwait(false);
                return remoteChats;
            }
        }

        // 2. Fallback to SQLite if native client is not ready
        if (_chatRepository != null)
        {
            try
            {
                var localChats = await _chatRepository.GetByPlatformAsync(PlatformId, offset, limit);
                if (localChats.Count > 0)
                {
                    foreach (var lc in localChats)
                    {
                        var localPic = TryFindExistingLocalAvatar(lc.Id, lc.PictureUrl);
                        if (!string.IsNullOrEmpty(localPic))
                        {
                            lc.PictureUrl = localPic;
                        }
                    }
                    return localChats;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to read chats from SQLite repository.");
            }
        }

        return Array.Empty<Chat>();
    }

    private bool TryResolvePictureFromMap(Dictionary<string, string> picMap, string chatId, out string? pictureUrl)
    {
        pictureUrl = null;
        if (picMap == null || picMap.Count == 0 || string.IsNullOrWhiteSpace(chatId))
            return false;

        if (picMap.TryGetValue(chatId, out var direct) && !string.IsNullOrWhiteSpace(direct))
        {
            pictureUrl = direct;
            return true;
        }

        var clean = CanonicalizeCacheKey(chatId);
        if (!string.IsNullOrEmpty(clean))
        {
            if (picMap.TryGetValue(clean, out var byClean) && !string.IsNullOrWhiteSpace(byClean))
            {
                pictureUrl = byClean;
                return true;
            }
            if (picMap.TryGetValue("wa_" + clean, out var byPrefixed) && !string.IsNullOrWhiteSpace(byPrefixed))
            {
                pictureUrl = byPrefixed;
                return true;
            }
        }
        return false;
    }

    private int _prewarmedOnce;

    private void PrewarmTopMemoryCaches(IReadOnlyList<Chat> chats)
    {
        if (chats.Count == 0 || !HasClient) return;
        if (GetNativeSyncStatus().IsSyncing) return;
        if (Interlocked.CompareExchange(ref _prewarmedOnce, 1, 0) != 0) return;
        _ = PrewarmTopMemoryCachesAsync(chats, 8, _providerLifetimeCts.Token);
    }

    public Task PrewarmTopMemoryCachesAsync(IReadOnlyList<Chat> chats, int count = 10, CancellationToken ct = default)
    {
        if (chats.Count == 0 || !HasClient || count <= 0) return Task.CompletedTask;

        var topChats = chats
            .OrderByDescending(c => c.LastMessageTime)
            .Take(count)
            .Select(c => c.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToList();
        if (topChats.Count == 0) return Task.CompletedTask;

        return Task.Run(() =>
        {
            try
            {
                foreach (var cid in topChats)
                {
                    if (!HasClient || ct.IsCancellationRequested || _providerLifetimeCts.IsCancellationRequested) break;
                    var clean = CanonicalizeCacheKey(cid);
                    if (string.IsNullOrEmpty(clean)) continue;
                    var msgs = ReadMessagesFromNative(_client, cid, 0, 30);
                    if (msgs.Count > 0)
                    {
                        UpsertMemoryCacheMessages(clean, msgs);
                        if (_messageRepository != null)
                        {
                            foreach (var m in msgs)
                            {
                                _messageSaveChannel.Writer.TryWrite(CloneMessage(m));
                            }
                        }
                    }
                }
            }
            catch { }
        }, ct);
    }

    public string? GetContactName(string chatId)
    {
        if (IsTestingMode || string.IsNullOrEmpty(chatId)) return null;
        try
        {
            var ptr = WhatsAppNative.wa_get_contact_name(chatId);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                WhatsAppNative.wa_free_string(ptr);
            }
        }
        catch
        {
            return null;
        }
    }

    public string? GetPushName(string chatId)
    {
        if (IsTestingMode || string.IsNullOrEmpty(chatId)) return null;
        try
        {
            var ptr = WhatsAppNative.wa_get_push_name(chatId);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                WhatsAppNative.wa_free_string(ptr);
            }
        }
        catch
        {
            return null;
        }
    }

    public string? GetPhoneNumber(string chatId)
    {
        if (IsTestingMode || string.IsNullOrEmpty(chatId)) return null;
        try
        {
            var ptr = WhatsAppNative.wa_get_phone_number(chatId);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                WhatsAppNative.wa_free_string(ptr);
            }
        }
        catch
        {
            return null;
        }
    }

    public void SubscribePresence(string chatId)
    {
        if (IsTestingMode || !HasClient || string.IsNullOrEmpty(chatId)) return;
        try
        {
            WhatsAppNative.wa_subscribe_presence(_client, chatId);
        }
        catch
        {
        }
    }

    public IReadOnlyList<Chat> GetCachedChats()
    {
        if (IsTestingMode) return GetTestingChats();
        var live = GetLiveChatList();
        return live != null ? CopyChats(live) : ReadChatsFromNative(_client);
    }

    public IReadOnlyList<Message> GetMemoryCachedMessages(string chatId, int limit = 30)
    {
        if (IsTestingMode || chatId.StartsWith("sample_wa_"))
        {
            return GetCachedMessages(chatId, limit);
        }

        if (string.IsNullOrEmpty(chatId))
        {
            return Array.Empty<Message>();
        }

        var cleanChatId = CanonicalizeCacheKey(chatId);
        if (_memoryMessageCache.TryGetValue(cleanChatId, out var memList) && memList.Count > 0)
        {
            lock (memList)
            {
                return memList.TakeLast(limit).Select(CloneMessage).ToList();
            }
        }

        return Array.Empty<Message>();
    }

    public IReadOnlyList<Message> GetCachedMessages(string chatId, int limit = 30)
    {
        if (IsTestingMode || chatId.StartsWith("sample_wa_"))
        {
            var testMsgs = _testingMessages.FindAll(m => m.ChatId == chatId);
            if (testMsgs.Count > 0)
            {
                var initialMsgs = WhatsAppTestData.GetTestingMessages(chatId);
                var combined = new List<Message>(initialMsgs);
                foreach (var extra in testMsgs)
                {
                    if (!combined.Any(m => m.Id == extra.Id))
                        combined.Add(extra);
                }
                return combined.OrderBy(m => m.Timestamp).ToList();
            }
            return WhatsAppTestData.GetTestingMessages(chatId);
        }

        if (string.IsNullOrEmpty(chatId))
        {
            return Array.Empty<Message>();
        }

        var cleanChatId = CanonicalizeCacheKey(chatId);
        if (_memoryMessageCache.TryGetValue(cleanChatId, out var memList) && memList.Count > 0)
        {
            lock (memList)
            {
                return memList.TakeLast(limit).Select(CloneMessage).ToList();
            }
        }

        var resultList = new List<Message>(ReadMessagesFromNative(_client, chatId, 0, limit));

        // Merge pending outbox messages
        var bareUser = cleanChatId.Split('@')[0].Split(':')[0];
        foreach (var p in PendingOutboxMessages())
        {
            var c = CanonicalizeCacheKey(p.ChatId);
            var cBare = c.Split('@')[0].Split(':')[0];
            if (string.Equals(c, cleanChatId, StringComparison.OrdinalIgnoreCase) ||
                (bareUser.Length >= 5 && string.Equals(cBare, bareUser, StringComparison.OrdinalIgnoreCase)))
            {
                if (!resultList.Any(r => r.Id == p.Id) &&
                    !resultList.Any(r => r.IsOutgoing && r.Status != MessageStatus.Sending && r.Content?.Text == p.Content?.Text && Math.Abs((r.Timestamp - p.Timestamp).TotalSeconds) <= 120))
                {
                    resultList.Add(CloneMessage(p));
                }
            }
        }

        var finalResult = resultList.OrderBy(m => m.Timestamp).ToList();
        if (finalResult.Count > 0)
        {
            UpsertMemoryCacheMessages(cleanChatId, finalResult);
        }
        return finalResult.Select(CloneMessage).ToList();
    }

    private async Task<IReadOnlyList<Chat>> FetchChatsFromNativeAsync(CancellationToken ct = default)
    {
        return await Task.Run(() => ReadChatsFromNative(_client), ct);
    }

    private IReadOnlyList<Chat> ReadChatsFromNative(WhatsAppClientHandle clientPtr)
    {
        var ptr = WhatsAppNative.wa_get_chats(clientPtr);
        if (ptr == IntPtr.Zero) return Array.Empty<Chat>();

        try
        {
            var json = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrEmpty(json)) return Array.Empty<Chat>();

            var dtos = JsonSerializer.Deserialize(json, WhatsAppBridgeJsonContext.Default.ListNativeChatDto) ?? new List<NativeChatDto>();

            var chats = new List<Chat>(dtos.Count);
            foreach (var dto in dtos)
            {
                var chat = ConvertNativeChat(dto, previous: null);
                if (chat != null)
                {
                    chats.Add(chat);
                }
            }

            return chats;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to deserialize chats from native bridge.");
            return Array.Empty<Chat>();
        }
        finally
        {
            WhatsAppNative.wa_free_string(ptr);
        }
    }

    /// <summary>
    /// Turns a bridge chat into a <see cref="Chat"/>, or null for an empty stub. When the bridge has
    /// no avatar for it, the previous version of the chat lends its avatar path.
    /// </summary>
    private Chat? ConvertNativeChat(NativeChatDto dto, Chat? previous)
    {
        // Filter out phantom empty chat stubs (must have an ID and either a message, title, or timestamp)
        if (string.IsNullOrWhiteSpace(dto.Id) || (dto.LastMessage == null && string.IsNullOrWhiteSpace(dto.Title) && dto.LastMessageTimestamp <= 0))
        {
            return null;
        }
        var rawId = dto.Id;
        var localPic = TryFindExistingLocalAvatar(rawId, dto.PictureUrl);
        var picture = !string.IsNullOrEmpty(localPic) ? localPic : dto.PictureUrl;
        if (string.IsNullOrEmpty(picture))
        {
            picture = previous?.PictureUrl;
        }
        var chat = new Chat
        {
            Id = rawId,
            PlatformId = "WhatsApp",
            Title = dto.Title ?? string.Empty,
            IsGroup = dto.IsGroup,
            UnreadCount = dto.UnreadCount,
            PictureUrl = picture,
            LastMessageTime = dto.LastMessageTimestamp > 0
                ? DateTimeOffset.FromUnixTimeSeconds(dto.LastMessageTimestamp)
                : DateTimeOffset.MinValue
        };

        if (dto.LastMessage != null)
        {
            chat.LastMessage = ConvertDtoToMessage(dto.LastMessage, chat.Id);
        }

        return chat;
    }

    private IReadOnlyList<Chat> GetTestingChats()
    {
        return WhatsAppTestData.GetTestingChats();
    }

    /// <summary>
    /// A deletion is final. The bridge's cache can still hold a message as it was before the user
    /// deleted it for everyone (its update can miss, or the app can close before the cache is
    /// written), and a video then came back playable on the next start until the chat was opened
    /// again (Ashish, 2026-12-12). A copy the store has as deleted is shown as deleted.
    /// </summary>
    /// <summary>
    /// The same for chat previews: the bridge kept its own copy of a chat's last message, and a
    /// message deleted for everyone came back as "You: 🎥 Video" in the chat list after a restart
    /// (Ashish, 2026-12-12). The bridge now updates that copy too; this covers a cache written
    /// before that fix, or one the app closed before saving.
    /// </summary>
    private async Task KeepStoredPreviewDeletionsAsync(IReadOnlyList<Chat> chats)
    {
        var previews = new List<Message>();
        foreach (var c in chats)
        {
            if (c.LastMessage is { IsRevoked: false } lm && !string.IsNullOrEmpty(lm.Id)) previews.Add(lm);
        }
        if (previews.Count == 0) return;
        await KeepStoredDeletionsAsync(previews).ConfigureAwait(false);
        foreach (var c in chats)
        {
            if (c.LastMessage is { IsRevoked: true }) c.RefreshLastMessagePreview();
        }
    }

    private async Task KeepStoredDeletionsAsync(List<Message> fromBridge)
    {
        if (_messageRepository == null) return;
        IReadOnlySet<string> revoked;
        try
        {
            revoked = await _messageRepository.GetRevokedIdsAsync(
                fromBridge.Where(m => !m.IsRevoked).Select(m => m.Id));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Reading deleted messages failed");
            return;
        }
        if (revoked.Count == 0) return;
        foreach (var m in fromBridge)
        {
            if (m.IsRevoked || !revoked.Contains(m.Id)) continue;
            m.Content = new MessageContent
            {
                Type = MessageContentType.Text,
                Text = m.IsOutgoing ? "You deleted this message" : "This message was deleted",
                IsRevoked = true,
            };
            m.QuotedText = null;
            m.QuotedSender = null;
            m.QuotedMessageId = null;
            m.QuotedParticipant = null;
            m.Reactions = new List<MessageReaction>();
            m.IsEdited = false;
        }
        _logger?.LogInformation("Kept {Count} deleted message(s) deleted over the bridge's older copy.", revoked.Count);
    }

    public async Task<IReadOnlyList<Message>> GetMessagesAsync(string chatId, int offset = 0, int limit = 100, CancellationToken ct = default)
    {
        if (IsTestingMode || chatId.StartsWith("sample_wa_"))
        {
            var msgs = _testingMessages.FindAll(m => m.ChatId == chatId);
            if (msgs.Count > 0)
            {
                var initialMsgs = WhatsAppTestData.GetTestingMessages(chatId);
                var combined = new List<Message>(initialMsgs);
                foreach (var extra in msgs)
                {
                    if (!combined.Any(m => m.Id == extra.Id))
                        combined.Add(extra);
                }
                return combined.OrderBy(m => m.Timestamp).ToList();
            }

            return WhatsAppTestData.GetTestingMessages(chatId);
        }

        var resultList = new List<Message>();

        // 1. Fetch from native bridge first if ready
        if (HasClient)
        {
            // A copy the bridge still had when the user deleted the message must not be shown or
            // stored again.
            var bridgeMsgs = (await FetchMessagesFromNativeAsync(chatId, 0, limit, ct))
                .Where(m => !_deletedMessages.Contains(m.Id) && !(m.IsOutgoing && !m.IsRevoked && WasDeletedWhileSending(m.Id)))
                .ToList();
            if (bridgeMsgs.Count > 0)
            {
                await KeepStoredDeletionsAsync(bridgeMsgs);
                resultList.AddRange(bridgeMsgs);
                if (_messageRepository != null)
                {
                    _ = Task.Run(async () =>
                    {
                        try { await _messageRepository.SaveManyAsync(bridgeMsgs); } catch { }
                    }, ct);
                }
            }
        }

        // 2. Fallback to SQLite if native bridge had no messages (e.g. offline, not connected, or empty)
        if (resultList.Count == 0 && _messageRepository != null)
        {
            try
            {
                var localMsgs = await _messageRepository.GetByChatIdAsync(chatId, offset, limit);
                EnrichLocalMessagesFromNative(localMsgs);
                resultList.AddRange(localMsgs);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to load messages from SQLite for {ChatId}", chatId);
            }
        }

        // 2b. If local history only has a single preview message (< 15 msgs) and client is connected, trigger background PDO backfill (with per-chat cooldown)
        if (resultList.Count < 15 && HasClient && HasInternetAccess())
        {
            var cleanKey = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
            var now = DateTimeOffset.UtcNow;
            bool shouldTrigger = !_pdoAttemptedChats.TryGetValue(cleanKey, out var lastAttempt) || (now - lastAttempt).TotalSeconds >= 120;
            if (shouldTrigger)
            {
                _pdoAttemptedChats[cleanKey] = now;
                var oldestExisting = resultList.OrderBy(m => m.Timestamp).FirstOrDefault();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await GetOlderMessagesAsync(
                            chatId,
                            30,
                            oldestExisting?.Timestamp ?? DateTimeOffset.UtcNow,
                            oldestExisting?.Id,
                            oldestExisting?.IsOutgoing ?? false,
                            CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Background on-demand fetch for chat {ChatId} failed", chatId);
                    }
                });
            }
        }

        // 3. The user's own messages WhatsApp hasn't confirmed. The store has every one of them
        // (committed before sending, REL-SEND-01): one sent offline is only there, and one that
        // failed may still say "sending" in the bridge's copy, but must show "Not sent" with Retry
        // (REL-SEND-02, UX-CHAT-29). Then anything queued that the store lacks.
        await MergeUnconfirmedOutgoingAsync(chatId, resultList, limit);

        var cleanChatId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
        var bareUser = cleanChatId.Split('@')[0].Split(':')[0];

        var pendingMessages = new List<Message>();
        foreach (var p in PendingOutboxMessages())
        {
            if (_outboxDropped.ContainsKey(p.Id)) continue;
            var c = p.ChatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? p.ChatId[3..] : p.ChatId;
            var cBare = c.Split('@')[0].Split(':')[0];
            if (string.Equals(c, cleanChatId, StringComparison.OrdinalIgnoreCase) ||
                (bareUser.Length >= 5 && string.Equals(cBare, bareUser, StringComparison.OrdinalIgnoreCase)))
            {
                if (!pendingMessages.Any(m => m.Id == p.Id))
                {
                    pendingMessages.Add(p);
                }
            }
        }

        foreach (var p in pendingMessages)
        {
            if (!resultList.Any(r => r.Id == p.Id) && !IsLegacyPendingAlreadySent(p, resultList))
            {
                resultList.Add(CloneMessage(p));
            }
        }

        var orderedResult = resultList.OrderBy(m => m.Timestamp).ToList();
        if (orderedResult.Count > 0)
        {
            return UpsertMemoryCacheMessages(cleanChatId, orderedResult);
        }
        return orderedResult;
    }

    /// <summary>
    /// Adds the chat's unconfirmed messages from the store to <paramref name="resultList"/>, and
    /// moves the status of those already in it forward to the store's (a failure the bridge's copy
    /// doesn't know about). Never moves a status back (MessageStatusRules).
    /// </summary>
    private async Task MergeUnconfirmedOutgoingAsync(string chatId, List<Message> resultList, int limit)
    {
        if (_messageRepository == null) return;

        IReadOnlyList<Message> unconfirmed;
        try
        {
            unconfirmed = await _messageRepository.GetUnconfirmedOutgoingMessagesAsync(PlatformId, chatId);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't read the unsent messages of a chat");
            return;
        }
        if (unconfirmed.Count == 0) return;

        // A full page begins at its oldest message; an unsent message older than that belongs to
        // an older page and would otherwise show above a gap.
        var oldestShown = resultList.Count >= limit && resultList.Count > 0
            ? resultList.Min(m => m.Timestamp)
            : DateTimeOffset.MinValue;

        var added = new List<Message>();
        foreach (var stored in unconfirmed)
        {
            if (_outboxDropped.ContainsKey(stored.Id)) continue;

            var shown = resultList.Find(r => string.Equals(r.Id, stored.Id, StringComparison.Ordinal));
            if (shown != null)
            {
                shown.Status = People.Core.Helpers.MessageStatusRules.Merge(shown.Status, stored.Status);
                continue;
            }

            if (stored.Timestamp < oldestShown || IsLegacyPendingAlreadySent(stored, resultList)) continue;
            added.Add(stored);
        }

        if (added.Count > 0)
        {
            EnrichLocalMessagesFromNative(added);
            resultList.AddRange(added);
        }
    }

    /// <summary>
    /// True for a message queued by an older version under a "pending_" ID whose sent copy is
    /// already in <paramref name="shown"/> under its WhatsApp ID (same text, within two minutes).
    /// Messages with WhatsApp IDs are matched by ID only, so two identical messages both show.
    /// </summary>
    private static bool IsLegacyPendingAlreadySent(Message pending, IEnumerable<Message> shown) =>
        !WhatsAppNative.IsValidOutgoingMessageId(pending.Id) &&
        shown.Any(r => r.IsOutgoing &&
                       r.Status != MessageStatus.Sending &&
                       r.Content?.Text == pending.Content?.Text &&
                       Math.Abs((r.Timestamp - pending.Timestamp).TotalSeconds) <= 120);

    private IReadOnlyList<Message> UpsertMemoryCacheMessages(string chatId, IEnumerable<Message> incoming)
    {
        var clean = CanonicalizeCacheKey(chatId);
        // Every page a chat shows comes through here, so one deleted for the user stops here.
        var incomingList = incoming.Where(m => !_deletedMessages.Contains(m.Id)).ToList();
        if (string.IsNullOrEmpty(clean) || incomingList.Count == 0) return incomingList;

        var merged = new List<Message>(incomingList.Count);
        var list = _memoryMessageCache.GetOrAdd(clean, _ => new List<Message>());
        lock (list)
        {
            foreach (var m in incomingList)
            {
                // Again under the lock RemoveFromMemoryCache takes: deleted since the check above.
                if (_deletedMessages.Contains(m.Id)) continue;
                var existing = list.FirstOrDefault(x => x.Id == m.Id);
                if (existing != null)
                {
                    // A sent message keeps the PC's time until a copy WhatsApp confirmed brings
                    // WhatsApp's (REL-TIME-01); read before the status merge below.
                    if (existing.IsOutgoing &&
                        People.Core.Helpers.MessageStatusRules.ShouldTakeTimestamp(isOutgoing: true, m.Status) &&
                        m.Timestamp != default && m.Timestamp != existing.Timestamp)
                    {
                        existing.Timestamp = m.Timestamp;
                    }
                    // Forward only; a read message never turns Failed and nothing returns to Sending.
                    existing.Status = People.Core.Helpers.MessageStatusRules.Merge(existing.Status, m.Status);
                    if (m.IsEdited)
                    {
                        existing.IsEdited = true;
                    }
                    if (!m.IsOutgoing && People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.SenderName, m.SenderName))
                    {
                        existing.SenderName = m.SenderName;
                    }
                    if (!m.IsOutgoing && !string.Equals(existing.SenderPhoneNumber, m.SenderPhoneNumber, StringComparison.Ordinal))
                    {
                        existing.SenderPhoneNumber =
                            People.Core.Helpers.ContactNameHelper.GetNameRank(existing.SenderName) == People.Core.Helpers.ContactNameHelper.RankPushName
                                ? (!string.IsNullOrEmpty(m.SenderPhoneNumber) ? m.SenderPhoneNumber : existing.SenderPhoneNumber)
                                : null;
                    }
                    if (string.IsNullOrEmpty(existing.SenderPictureUrl) && !string.IsNullOrEmpty(m.SenderPictureUrl))
                    {
                        existing.SenderPictureUrl = m.SenderPictureUrl;
                    }
                    if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.QuotedSender, m.QuotedSender))
                    {
                        existing.QuotedSender = m.QuotedSender;
                    }
                    if (!string.Equals(existing.QuotedSenderPhoneNumber, m.QuotedSenderPhoneNumber, StringComparison.Ordinal))
                    {
                        existing.QuotedSenderPhoneNumber =
                            People.Core.Helpers.ContactNameHelper.GetNameRank(existing.QuotedSender) == People.Core.Helpers.ContactNameHelper.RankPushName
                                ? (!string.IsNullOrEmpty(m.QuotedSenderPhoneNumber) ? m.QuotedSenderPhoneNumber : existing.QuotedSenderPhoneNumber)
                                : null;
                    }
                    if (!string.IsNullOrEmpty(m.QuotedMessageId) && string.IsNullOrEmpty(existing.QuotedMessageId))
                    {
                        existing.QuotedMessageId = m.QuotedMessageId;
                    }
                    if (!string.IsNullOrEmpty(m.QuotedParticipant) && string.IsNullOrEmpty(existing.QuotedParticipant))
                    {
                        existing.QuotedParticipant = m.QuotedParticipant;
                    }
                    // A deletion is final: a stale copy from before it (the bridge's cache after a
                    // restart) never brings back what it replaced (2026-12-12: a video deleted for
                    // everyone came back playable on the next start).
                    if (m.Content != null && !(existing.IsRevoked && !m.IsRevoked) && (existing.Content == null ||
                        existing.Content.IsRevoked != m.Content.IsRevoked ||
                        existing.Content.Text != m.Content.Text ||
                        (existing.Content.Type == MessageContentType.Text && m.Content.Type != MessageContentType.Text) ||
                        (string.IsNullOrEmpty(existing.Content.ThumbnailUrl) && !string.IsNullOrEmpty(m.Content.ThumbnailUrl))))
                    {
                        var prevLocal = existing.Content?.LocalFilePath;
                        var prevThumb = existing.Content?.ThumbnailUrl;
                        existing.Content = CloneContent(m.Content);
                        if (!existing.IsRevoked)
                        {
                            if (string.IsNullOrEmpty(existing.Content.LocalFilePath) && !string.IsNullOrEmpty(prevLocal))
                                existing.Content.LocalFilePath = prevLocal;
                            if (string.IsNullOrEmpty(existing.Content.ThumbnailUrl) && !string.IsNullOrEmpty(prevThumb))
                                existing.Content.ThumbnailUrl = prevThumb;
                        }
                    }
                    if (m.Reactions != null && (m.Reactions.Count > 0 || (existing.Reactions?.Count > 0 && m.Status != MessageStatus.Sending)))
                    {
                        existing.Reactions = m.Reactions.Select(r => new MessageReaction
                        {
                            Emoji = r.Emoji,
                            SenderId = r.SenderId,
                            SenderName = r.SenderName,
                            IsFromMe = r.IsFromMe,
                            Timestamp = r.Timestamp
                        }).ToList();
                    }
                    merged.Add(CloneMessage(existing));
                }
                else
                {
                    var clone = CloneMessage(m);
                    clone.ChatId = clean;
                    list.Add(clone);
                    merged.Add(CloneMessage(clone));
                }
            }
            list.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            if (list.Count > 500)
            {
                list.RemoveRange(0, list.Count - 500);
            }
        }
        return merged;
    }

    private sealed record NativeGroupParticipantSnapshot(string? DisplayName, string? PhoneNumber, string? CachedPicture, bool IsSaved);

    private NativeGroupParticipantSnapshot ResolveNativeGroupParticipant(
        string participantId,
        string? existingName,
        bool includePicture)
    {
        var cleanId = participantId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? participantId[3..] : participantId;
        var isLid = cleanId.EndsWith("@lid", StringComparison.OrdinalIgnoreCase);
        var bareUser = cleanId.Split('@')[0].Split(':')[0];
        var digits = new string(bareUser.Where(char.IsDigit).ToArray());

        string? savedName = GetContactName(participantId);
        if (People.Core.Helpers.ContactNameHelper.IsPlaceholderOrPhone(savedName) && !isLid && digits.Length >= 5)
        {
            savedName = GetContactName(digits);
        }
        if (People.Core.Helpers.ContactNameHelper.GetNameRank(savedName) != People.Core.Helpers.ContactNameHelper.RankSavedName)
        {
            savedName = null;
        }

        string? cachedPic = includePicture ? TryGetCachedProfilePicture(participantId) : null;
        if (!string.IsNullOrWhiteSpace(savedName))
        {
            return new NativeGroupParticipantSnapshot(savedName.Trim(), null, cachedPic, true);
        }

        string? formattedPhone = null;
        if (!isLid && digits.Length >= 5)
        {
            formattedPhone = People.Core.Helpers.PhoneNumberHelper.FormatPhoneNumber($"+{digits}");
        }
        else
        {
            var rawPhone = GetPhoneNumber(participantId);
            if (!string.IsNullOrWhiteSpace(rawPhone))
            {
                formattedPhone = People.Core.Helpers.PhoneNumberHelper.FormatPhoneNumber(rawPhone);
            }
        }

        string? pushName = GetPushName(participantId);
        if (string.IsNullOrWhiteSpace(pushName) && !isLid && digits.Length >= 5)
        {
            pushName = GetPushName(digits) ?? GetPushName($"{digits}@s.whatsapp.net");
        }
        if (string.IsNullOrWhiteSpace(pushName) && People.Core.Helpers.ContactNameHelper.IsValidPushNameCandidate(existingName))
        {
            pushName = People.Core.Helpers.ContactNameHelper.StripPushPrefix(existingName);
        }

        if (People.Core.Helpers.ContactNameHelper.IsValidPushNameCandidate(pushName))
        {
            return new NativeGroupParticipantSnapshot(
                People.Core.Helpers.ContactNameHelper.FormatPushName(pushName!),
                formattedPhone,
                cachedPic,
                false);
        }

        if (!string.IsNullOrWhiteSpace(formattedPhone))
        {
            return new NativeGroupParticipantSnapshot(formattedPhone, null, cachedPic, false);
        }

        var fallback = People.Core.Helpers.ContactNameHelper.IsPlaceholderName(existingName) ? null : existingName;
        return new NativeGroupParticipantSnapshot(fallback, null, cachedPic, false);
    }

    private void PropagateSenderNameToCachedMessages(string senderId, string senderName)
    {
        var targetKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(senderId);
        if (string.IsNullOrEmpty(targetKey)) return;

        foreach (var kvp in _memoryMessageCache)
        {
            var list = kvp.Value;
            lock (list)
            {
                foreach (var cached in list)
                {
                    bool changed = false;
                    if (!cached.IsOutgoing &&
                        !string.IsNullOrEmpty(cached.SenderId) &&
                        string.Equals(People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(cached.SenderId), targetKey, StringComparison.OrdinalIgnoreCase) &&
                        People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(cached.SenderName, senderName))
                    {
                        cached.SenderName = senderName;
                        changed = true;
                    }
                    if (!string.IsNullOrEmpty(cached.QuotedParticipant) &&
                        string.Equals(People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(cached.QuotedParticipant), targetKey, StringComparison.OrdinalIgnoreCase) &&
                        People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(cached.QuotedSender, senderName))
                    {
                        cached.QuotedSender = senderName;
                        changed = true;
                    }
                    if (changed && _messageRepository != null)
                    {
                        _messageSaveChannel.Writer.TryWrite(CloneMessage(cached));
                    }
                }
            }
        }
    }

    private void EnrichLocalMessagesFromNative(IReadOnlyList<Message> messages)
    {
        if (messages.Count == 0) return;
        Dictionary<string, NativeGroupParticipantSnapshot>? groupCache = null;

        foreach (var m in messages)
        {
            bool isGroup = m.IsGroupChat ||
                (!string.IsNullOrEmpty(m.ChatId) && m.ChatId.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase));

            if (isGroup)
            {
                groupCache ??= new Dictionary<string, NativeGroupParticipantSnapshot>(StringComparer.OrdinalIgnoreCase);

                if (!m.IsOutgoing && !m.IsSystemNotice &&
                    !string.IsNullOrWhiteSpace(m.SenderId) &&
                    !m.SenderId.Equals("peer", StringComparison.OrdinalIgnoreCase))
                {
                    var senderKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(m.SenderId);
                    if (!groupCache.TryGetValue(senderKey, out var snap))
                    {
                        snap = ResolveNativeGroupParticipant(m.SenderId, m.SenderName, includePicture: true);
                        groupCache[senderKey] = snap;
                    }
                    else if (string.IsNullOrWhiteSpace(snap.DisplayName) &&
                             People.Core.Helpers.ContactNameHelper.IsValidPushNameCandidate(m.SenderName))
                    {
                        snap = snap with { DisplayName = People.Core.Helpers.ContactNameHelper.FormatPushName(m.SenderName!) };
                        groupCache[senderKey] = snap;
                    }

                    if (!string.IsNullOrWhiteSpace(snap.DisplayName) &&
                        (snap.IsSaved ||
                         People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(m.SenderName, snap.DisplayName) ||
                         (People.Core.Helpers.ContactNameHelper.IsPlaceholderOrPhone(m.SenderName) &&
                          !string.Equals(m.SenderName, snap.DisplayName, StringComparison.Ordinal))))
                    {
                        m.SenderName = snap.DisplayName;
                    }
                    else if (string.IsNullOrWhiteSpace(snap.DisplayName) &&
                             People.Core.Helpers.ContactNameHelper.IsPlaceholderOrPhone(m.SenderName))
                    {
                        m.SenderName = null;
                    }

                    m.SenderPhoneNumber =
                        People.Core.Helpers.ContactNameHelper.GetNameRank(m.SenderName) == People.Core.Helpers.ContactNameHelper.RankPushName
                            ? snap.PhoneNumber
                            : null;
                    if (!string.IsNullOrWhiteSpace(snap.CachedPicture) && string.IsNullOrWhiteSpace(m.SenderPictureUrl))
                    {
                        m.SenderPictureUrl = snap.CachedPicture;
                    }
                }

                if (!string.IsNullOrWhiteSpace(m.QuotedText) &&
                    !string.IsNullOrWhiteSpace(m.QuotedParticipant) &&
                    !m.QuotedParticipant.Equals("me", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(m.QuotedSender, "You", StringComparison.OrdinalIgnoreCase))
                {
                    var qKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(m.QuotedParticipant);
                    if (!groupCache.TryGetValue(qKey, out var qSnap))
                    {
                        qSnap = ResolveNativeGroupParticipant(m.QuotedParticipant, m.QuotedSender, includePicture: false);
                        groupCache[qKey] = qSnap;
                    }

                    if (!string.IsNullOrWhiteSpace(qSnap.DisplayName) &&
                        (qSnap.IsSaved ||
                         People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(m.QuotedSender, qSnap.DisplayName) ||
                         ((string.IsNullOrWhiteSpace(m.QuotedSender) || People.Core.Helpers.ContactNameHelper.IsPlaceholderOrPhone(m.QuotedSender)) &&
                          !string.Equals(m.QuotedSender, qSnap.DisplayName, StringComparison.Ordinal))))
                    {
                        m.QuotedSender = qSnap.DisplayName;
                    }
                    else if (string.IsNullOrWhiteSpace(qSnap.DisplayName) &&
                             People.Core.Helpers.ContactNameHelper.IsPlaceholderOrPhone(m.QuotedSender))
                    {
                        m.QuotedSender = null;
                    }
                    m.QuotedSenderPhoneNumber =
                        People.Core.Helpers.ContactNameHelper.GetNameRank(m.QuotedSender) == People.Core.Helpers.ContactNameHelper.RankPushName
                            ? qSnap.PhoneNumber
                            : null;
                }
                continue;
            }

            if (m.IsOutgoing) continue;
            if (!string.IsNullOrWhiteSpace(m.SenderId) &&
                m.SenderId != "peer" &&
                People.Core.Helpers.ContactNameHelper.GetNameRank(m.SenderName) < People.Core.Helpers.ContactNameHelper.RankPushName)
            {
                var resolved = ResolveBestNativeName(m.SenderId);
                if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(m.SenderName, resolved))
                {
                    m.SenderName = resolved;
                }
            }
            if (!string.IsNullOrWhiteSpace(m.QuotedParticipant) &&
                m.QuotedParticipant != "me" &&
                People.Core.Helpers.ContactNameHelper.GetNameRank(m.QuotedSender) < People.Core.Helpers.ContactNameHelper.RankPushName)
            {
                var resolved = ResolveBestNativeName(m.QuotedParticipant);
                if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(m.QuotedSender, resolved))
                {
                    m.QuotedSender = resolved;
                }
            }
        }
    }

    private string? ResolveBestNativeName(string id)
    {
        var saved = GetContactName(id);
        if (People.Core.Helpers.ContactNameHelper.GetNameRank(saved) == People.Core.Helpers.ContactNameHelper.RankSavedName)
            return saved!.Trim();
        var push = GetPushName(id);
        if (People.Core.Helpers.ContactNameHelper.IsValidPushNameCandidate(push))
            return People.Core.Helpers.ContactNameHelper.FormatPushName(push!);
        var phone = GetPhoneNumber(id);
        return !string.IsNullOrWhiteSpace(phone) ? phone : null;
    }

    private async Task<IReadOnlyList<Message>> FetchMessagesFromNativeAsync(string chatId, long beforeTs, int limit, CancellationToken ct = default)
    {
        if (!HasClient) return Array.Empty<Message>();
        return await Task.Run(() => ReadMessagesFromNative(_client, chatId, beforeTs, limit), ct);
    }

    private async Task<IReadOnlyList<Message>> FetchMessagesFromNativeBeforeAsync(string chatId, long beforeTs, string? excludeId, int limit, CancellationToken ct = default)
    {
        if (!HasClient) return Array.Empty<Message>();
        return await Task.Run(() => ReadMessagesFromNativeBefore(_client, chatId, beforeTs, excludeId, limit), ct);
    }

    internal static Message? ConvertDtoToMessage(NativeMessageDto dto, string fallbackChatId)
    {
        bool isRevoked = dto.IsRevoked
            || dto.MediaType == "revoked"
            || dto.Text == "You deleted this message"
            || dto.Text == "This message was deleted";

        var contentType = isRevoked ? MessageContentType.Text : ParseContentType(dto.MediaType);
        if (!isRevoked && contentType == MessageContentType.Text && !string.IsNullOrEmpty(dto.Text))
        {
            if (dto.Text == "📷 Photo" || dto.Text.StartsWith("📷 Photo:"))
            {
                contentType = MessageContentType.Image;
                dto.Caption ??= (dto.Text.Length > 9 && dto.Text.StartsWith("📷 Photo: ")) ? dto.Text[10..].Trim() : null;
                dto.Text = string.Empty;
            }
            else if (dto.Text == "🎥 Video" || dto.Text.StartsWith("🎥 Video:"))
            {
                contentType = MessageContentType.Video;
                dto.Caption ??= (dto.Text.Length > 9 && dto.Text.StartsWith("🎥 Video: ")) ? dto.Text[10..].Trim() : null;
                dto.Text = string.Empty;
            }
            else if (dto.Text.StartsWith("📄 "))
            {
                contentType = MessageContentType.Document;
                dto.FileName ??= dto.Text.Length > 2 ? dto.Text[2..].Trim() : "Document";
                dto.Text = string.Empty;
            }
        }

        // Filter empty protocol messages (unless revoked)
        if (!isRevoked && contentType == MessageContentType.Text && string.IsNullOrWhiteSpace(dto.Text))
        {
            return null;
        }

        var localFilePath = dto.MediaUrl;
        var isDownloaded = !string.IsNullOrEmpty(localFilePath) && File.Exists(localFilePath);

        var msgText = isRevoked
            ? (dto.IsOutgoing ? "You deleted this message" : "This message was deleted")
            : ((contentType == MessageContentType.Text) ? (dto.Text ?? string.Empty) : string.Empty);

        return new Message
        {
            Id = dto.Id ?? Guid.NewGuid().ToString(),
            ChatId = dto.ChatId ?? fallbackChatId,
            PlatformId = "WhatsApp",
            SenderId = dto.SenderId ?? string.Empty,
            SenderName = dto.SenderName,
            IsOutgoing = dto.IsOutgoing,
            Content = new MessageContent
            {
                Text = msgText,
                Type = contentType,
                IsRevoked = isRevoked,
                MediaUrl = isRevoked ? null : dto.MediaUrl,
                LocalFilePath = isRevoked ? null : (isDownloaded ? localFilePath : null),
                FileName = isRevoked ? null : dto.FileName,
                FileSize = isRevoked ? null : dto.FileSize,
                MimeType = isRevoked ? null : dto.MimeType,
                ThumbnailUrl = isRevoked ? null : dto.ThumbnailBase64,
                Caption = isRevoked ? null : dto.Caption,
                DurationSeconds = isRevoked ? null : dto.DurationSeconds,
                IsHd = !isRevoked && dto.IsHd && contentType is MessageContentType.Image or MessageContentType.Video
            },
            Timestamp = dto.Timestamp > 0
                ? DateTimeOffset.FromUnixTimeSeconds(dto.Timestamp)
                : DateTimeOffset.UnixEpoch,
            // SEC-FFI-02: only a status the app knows.
            Status = People.Core.Helpers.MessageStatusRules.IsKnown(dto.Status)
                ? (MessageStatus)dto.Status
                : (dto.IsOutgoing ? MessageStatus.Sent : MessageStatus.Delivered),
            IsEdited = !isRevoked && dto.IsEdited,
            QuotedText = isRevoked ? null : dto.QuotedText,
            QuotedSender = isRevoked ? null : dto.QuotedSender,
            QuotedMessageId = isRevoked ? null : dto.QuotedMessageId,
            QuotedParticipant = isRevoked ? null : dto.QuotedParticipant,
            Reactions = isRevoked ? new() : (dto.ReactionDetails?.ToList() ?? dto.Reactions?.Select(e => new MessageReaction { Emoji = e, SenderId = "peer", SenderName = null, IsFromMe = false }).ToList() ?? new())
        };
    }

    private IReadOnlyList<Message> ReadMessagesFromNative(WhatsAppClientHandle clientPtr, string chatId, long beforeTs, int limit)
        => ReadMessagesFromNativeBefore(clientPtr, chatId, beforeTs, null, limit);

    private IReadOnlyList<Message> ReadMessagesFromNativeBefore(WhatsAppClientHandle clientPtr, string chatId, long beforeTs, string? excludeId, int limit)
    {
        if (string.IsNullOrEmpty(chatId)) return Array.Empty<Message>();

        var ptr = string.IsNullOrEmpty(excludeId)
            ? WhatsAppNative.wa_get_messages_paginated(clientPtr, chatId, beforeTs, limit)
            : WhatsAppNative.wa_get_messages_paginated_before(clientPtr, chatId, beforeTs, excludeId, limit);
        if (ptr == IntPtr.Zero) return Array.Empty<Message>();

        try
        {
            var json = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrEmpty(json)) return Array.Empty<Message>();

            var dtos = JsonSerializer.Deserialize(json, WhatsAppBridgeJsonContext.Default.ListNativeMessageDto) ?? new List<NativeMessageDto>();

            var messages = new List<Message>(dtos.Count);
            foreach (var dto in dtos)
            {
                var msg = ConvertDtoToMessage(dto, chatId);
                if (msg != null)
                {
                    messages.Add(msg);
                }
            }

            EnrichLocalMessagesFromNative(messages);
            return messages;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to deserialize messages from native bridge.");
            return Array.Empty<Message>();
        }
        finally
        {
            WhatsAppNative.wa_free_string(ptr);
        }
    }

    public async Task<IReadOnlyList<Message>> GetOlderMessagesAsync(
        string chatId, 
        int count = 25, 
        DateTimeOffset? beforeTimestamp = null, 
        string? anchorMessageId = null, 
        bool anchorFromMe = false, 
        CancellationToken ct = default)
    {
        if (IsTestingMode)
        {
            return Array.Empty<Message>();
        }

        if (string.IsNullOrEmpty(chatId))
        {
            return Array.Empty<Message>();
        }

        // 1. FIRST check SQLite! Do we already have older messages stored locally in SQLite?
        if (_messageRepository != null && beforeTimestamp.HasValue)
        {
            try
            {
                var localOlder = await _messageRepository.GetOlderMessagesBeforeAsync(chatId, beforeTimestamp.Value, count, anchorMessageId);
                if (localOlder.Count > 0)
                {
                    _logger?.LogInformation("Loaded {Count} older messages from local SQLite storage.", localOlder.Count);
                    EnrichLocalMessagesFromNative(localOlder);
                    return UpsertMemoryCacheMessages(chatId, localOlder);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to load older messages from SQLite for {ChatId}", chatId);
            }
        }

        if (!HasClient)
        {
            return Array.Empty<Message>();
        }

        // 2. Check if native bridge in-memory cache has messages before beforeTimestamp / anchorMessageId
        long beforeUnix = beforeTimestamp?.ToUnixTimeSeconds() ?? 0;
        var nativeCached = await FetchMessagesFromNativeBeforeAsync(chatId, beforeUnix, anchorMessageId, count, ct);
        if (nativeCached.Count > 0)
        {
            var merged = UpsertMemoryCacheMessages(chatId, nativeCached);
            if (_messageRepository != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await _messageRepository.SaveManyAsync(nativeCached); } catch { }
                }, ct);
            }
            return merged;
        }

        // 3. Local storage & bridge cache exhausted -> request on-demand PDO from phone
        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;

        string? anchorId = anchorMessageId;
        bool fromMe = anchorFromMe;
        long anchorTsMs = (beforeTimestamp?.ToUnixTimeMilliseconds()) ?? (beforeUnix * 1000);

        if (string.IsNullOrEmpty(anchorId) && _messageRepository != null)
        {
            try
            {
                var oldestSqlite = await _messageRepository.GetOlderMessagesBeforeAsync(chatId, beforeTimestamp ?? DateTimeOffset.UtcNow, 1);
                if (oldestSqlite.Count > 0)
                {
                    anchorId = oldestSqlite[0].Id;
                    fromMe = oldestSqlite[0].IsOutgoing;
                    anchorTsMs = oldestSqlite[0].Timestamp.ToUnixTimeMilliseconds();
                }
            }
            catch { }
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiterList = _pdoWaiters.GetOrAdd(cleanId, _ => new List<TaskCompletionSource<bool>>());
        lock (waiterList)
        {
            waiterList.Add(tcs);
        }

        try
        {
            // Fire PDO on-demand request to the phone with exact anchor message ID and timestamp
            await Task.Run(() =>
            {
                WhatsAppNative.wa_fetch_older_messages(_client, cleanId, count, anchorId, fromMe, anchorTsMs);
            }, ct);

            // Event-driven wait for HISTORY_CHUNK_CALLBACK (returns immediately when chunk arrives, up to 4s ceiling)
            try
            {
                await tcs.Task.WaitAsync(TimeSpan.FromSeconds(4), ct);
            }
            catch (TimeoutException) { }
        }
        finally
        {
            lock (waiterList)
            {
                waiterList.Remove(tcs);
            }
        }

        // Fetch newly arrived messages from bridge, save to SQLite, cache in RAM, and return
        var newlyFetched = await FetchMessagesFromNativeBeforeAsync(chatId, beforeUnix, anchorMessageId, count, ct);
        if (newlyFetched.Count > 0)
        {
            var merged = UpsertMemoryCacheMessages(chatId, newlyFetched);
            if (_messageRepository != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await _messageRepository.SaveManyAsync(newlyFetched); } catch { }
                }, ct);
            }
            return merged;
        }
        return newlyFetched;
    }

    public static bool HasInternetAccess()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable())
                return false;

            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            foreach (var ni in interfaces)
            {
                if (ni.OperationalStatus == OperationalStatus.Up &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                {
                    var props = ni.GetIPProperties();
                    if (props != null && props.GatewayAddresses != null &&
                        props.GatewayAddresses.Any(g => g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.None)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        // A new address often means the network came back; WhatsApp's backoff can't know that.
        RequestReconnect(ReconnectReason.NetworkChanged);
    }

    /// <summary>
    /// Asks the bridge to reconnect now rather than wait out WhatsApp's reconnect backoff, which
    /// grows to minutes while offline (plan-02 stage 2c retest, 2026-12-11). Does nothing while
    /// connected; the bridge spaces its attempts and holds off after the server asks it to.
    /// </summary>
    private void RequestReconnect(ReconnectReason reason)
    {
        if (_shuttingDown || IsTestingMode || !HasClient || IsClientReady)
            return;
        try
        {
            var status = WhatsAppNative.wa_reconnect_now(_client, (int)reason);
            if (status != 0)
            {
                _logger?.LogWarning("wa_reconnect_now returned {Status}", status);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "wa_reconnect_now failed");
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
        {
            RequestReconnect(ReconnectReason.NetworkChanged);
            _logger?.LogInformation("Network connectivity available. Fast-draining outbox queue.");
            _ = Task.Run(async () =>
            {
                // Rapidly poll up to 30 times (every 250ms = 7.5s) until IsClientReady is true, then drain immediately
                for (int i = 0; i < 30; i++)
                {
                    if (!OutboxIsEmpty && HasInternetAccess() && HasClient && IsClientReady && ConnectionState == ConnectionState.Connected)
                    {
                        await ProcessOutboxQueueAsync();
                        break;
                    }
                    await Task.Delay(250);
                }
            });
        }
    }

    private void OnOutboxTimerTick(object? state)
    {
        if (!OutboxIsEmpty && HasInternetAccess() && ConnectionState == ConnectionState.Connected)
        {
            _ = ProcessOutboxQueueAsync();
        }
    }

    private async void OnWatchdogTimerTick(object? state)
    {
        if (_shuttingDown) return;
        if (IsTestingMode) return;
        if (!IsAuthenticated) return;
        if (!HasClient) return;
        if (!HasInternetAccess()) return;

        bool isReady = IsClientReady;
        if (!isReady)
        {
            // Never abort an active native runner mid-handshake or mid-offline-drain
            if (WhatsAppNative.wa_is_runner_alive(_client) == 1)
            {
                return;
            }

            if (ConnectionState == ConnectionState.Connecting)
            {
                if ((DateTimeOffset.UtcNow - _lastReconnectAttempt).TotalSeconds < 45)
                {
                    return;
                }
            }
            else if (ConnectionState == ConnectionState.Connected)
            {
                _logger?.LogWarning("Watchdog detected WhatsApp connection dropped and runner exited. Reconnecting.");
                ConnectionState = ConnectionState.Connecting;
                OnConnectionStateChanged(ConnectionState);
            }

            if ((DateTimeOffset.UtcNow - _lastReconnectAttempt).TotalSeconds < 30)
            {
                return;
            }

            if (await _authLock.WaitAsync(0))
            {
                try
                {
                    if (_shuttingDown) return;
                    _lastReconnectAttempt = DateTimeOffset.UtcNow;
                    _logger?.LogInformation("Watchdog auto-reconnecting to WhatsApp backend socket...");
                    var dbPath = GetSessionDbPath();
                    await Task.Run(() => WhatsAppNative.wa_authenticate_qr(_client, dbPath));
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Watchdog auto-reconnect failed.");
                }
                finally
                {
                    _authLock.Release();
                }
            }
        }
        else
        {
            if (ConnectionState != ConnectionState.Connected)
            {
                ConnectionState = ConnectionState.Connected;
                OnConnectionStateChanged(ConnectionState);
                ResetOutboxRetries();
                _ = LoadPendingOutboxMessagesAsync();
                _ = ProcessOutboxQueueAsync();
            }
        }
    }

    public async Task LoadPendingOutboxMessagesAsync()
    {
        if (_messageRepository == null) return;
        try
        {
            bool queuedAny = false;
            var pending = await _messageRepository.GetPendingOutgoingMessagesAsync(PlatformId);
            foreach (var msg in pending)
            {
                if (msg.Status != MessageStatus.Sending)
                    continue;

                // A direct media send still uploading is saved as Sending too; don't queue it again.
                if (_mediaSendsInFlight.ContainsKey(msg.Id))
                    continue;

                // Already queued: the outbox applies the same limit when it reaches it.
                if (_mediaOutbox.ContainsKey(msg.Id) || _outboxQueue.Any(m => m.Id == msg.Id))
                    continue;

                // Not sent for two hours: shows "Not sent" with Retry (UX-CHAT-29) instead of
                // going out long after it was written.
                if (HasWaitedTooLong(msg))
                {
                    await MarkOutgoingFailedAsync(msg);
                    continue;
                }

                // Cancelled by the user while the store still said Sending: not sent.
                if (_cancelledUploads.ContainsKey(msg.Id))
                    continue;

                // Includes messages written before the connection dropped and never acked: the
                // bridge sends them again under the same ID, or repeats the confirmation if the ack
                // came in meanwhile (plan-02 stage 2c, REL-SEND-03).
                if (msg.Content.Type == MessageContentType.Text)
                {
                    _outboxQueue.Enqueue(msg);
                }
                else
                {
                    _mediaOutbox[msg.Id] = msg;
                }
                TrackMediaUpload(msg);
                queuedAny = true;
                _logger?.LogInformation("Loaded pending outbox message {Id}", msg.Id);
            }

            if (queuedAny)
            {
                _ = ProcessOutboxQueueAsync();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load pending messages from repository.");
        }
    }

    private void EnqueueOutbox(Message msg)
    {
        if (msg.Status == MessageStatus.Sent || msg.Status == MessageStatus.Delivered || msg.Status == MessageStatus.Read)
        {
            return;
        }
        if (WasDeletedWhileSending(msg.Id) || _cancelledUploads.ContainsKey(msg.Id))
        {
            return;
        }
        if (msg.Content.Type != MessageContentType.Text)
        {
            _mediaOutbox[msg.Id] = CloneMessage(msg);
        }
        else if (!_outboxQueue.Any(m => m.Id == msg.Id))
        {
            _outboxQueue.Enqueue(CloneMessage(msg));
        }
        TrackMediaUpload(msg);
        // Queued because the connection is down: try to get it back now.
        RequestReconnect(ReconnectReason.MessageWaiting);
        _ = ProcessOutboxQueueAsync();
    }

    /// <summary>
    /// True when the outbox still holds a text for this chat (canonical ID) that wasn't deleted. A
    /// new text then queues behind it instead of overtaking it. A media message being sent again
    /// doesn't hold texts back, as a direct media send never did (plan-02 stage 2b retest 2).
    /// </summary>
    private bool HasQueuedMessageForChat(string canonicalChatId)
    {
        foreach (var queuedMsg in _outboxQueue)
        {
            if (!_outboxDropped.ContainsKey(queuedMsg.Id) &&
                string.Equals(CanonicalizeCacheKey(queuedMsg.ChatId), canonicalChatId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Stops a queued message from being sent: the user deleted it (plan-02 stage 2c). A send
    /// already being written can't be called back.
    /// </summary>
    private void DropFromOutbox(string messageId)
    {
        // Recorded even when it isn't queued yet: a direct send that times out after the delete
        // queues it then, and the 2c retest sent such a message after a restart (2026-12-11).
        // Only the user's Retry clears it.
        _outboxDropped.TryAdd(messageId, 0);
    }

    /// <summary>True when the user deleted this message while it was being sent.</summary>
    private bool WasDeletedWhileSending(string messageId) => _outboxDropped.ContainsKey(messageId);

    /// <summary>
    /// How long the outbox keeps trying a message before it shows it as not sent with Retry
    /// (UX-CHAT-29). Until then the message keeps the clock and goes when it can, as in WhatsApp
    /// (Ashish's choice after the third 2c retest, 2026-12-11).
    /// </summary>
    internal static readonly TimeSpan OutboxGiveUpAfter = TimeSpan.FromHours(2);

    /// <summary>
    /// Failed attempts in a row, on a connection that stays up, after which the outbox shows a
    /// message as not sent: something other than the network is wrong, and a stuck message would
    /// hold back everything queued behind it. With <see cref="OutboxRetryDelay"/> that is about
    /// ten minutes of tries. A reconnect starts the count again.
    /// </summary>
    internal const int OutboxMaxFailuresPerConnection = 15;

    /// <summary>
    /// The wait before the outbox tries a message again after its <paramref name="failedAttempts"/>
    /// failed attempts on this connection: 2 s, doubling up to a minute.
    /// </summary>
    internal static TimeSpan OutboxRetryDelay(int failedAttempts) =>
        TimeSpan.FromSeconds(Math.Min(60, 2 << (Math.Clamp(failedAttempts, 1, 6) - 1)));

    /// <summary>
    /// True when a message sent at <paramref name="sentAt"/>, and last retried by the user at
    /// <paramref name="retriedAt"/> if at all, has waited longer than <see cref="OutboxGiveUpAfter"/>.
    /// </summary>
    internal static bool HasWaitedTooLong(DateTimeOffset sentAt, DateTimeOffset? retriedAt, DateTimeOffset now)
    {
        var since = retriedAt is { } r && r > sentAt ? r : sentAt;
        return now - since > OutboxGiveUpAfter;
    }

    private bool HasWaitedTooLong(Message msg) =>
        HasWaitedTooLong(
            msg.Timestamp,
            _outboxRetriedAt.TryGetValue(msg.Id, out var retriedAt) ? retriedAt : null,
            DateTimeOffset.UtcNow);

    /// <summary>
    /// Counts a failed attempt to send <paramref name="messageId"/> on this connection and sets when
    /// the outbox may try it again. Returns the count.
    /// </summary>
    private int NoteFailedSendAttempt(string messageId)
    {
        int attempts = _outboxRetryCounts.AddOrUpdate(messageId, 1, (_, count) => count + 1);
        _outboxNotBefore[messageId] = DateTimeOffset.UtcNow + OutboxRetryDelay(attempts);
        return attempts;
    }

    /// <summary>
    /// The connection is back: every waiting message is tried at once, and failures from before the
    /// reconnect no longer count, since the dead connection caused them.
    /// </summary>
    private void ResetOutboxRetries()
    {
        _outboxRetryCounts.Clear();
        _outboxNotBefore.Clear();
    }

    /// <summary>
    /// True when the chat's preview is one of the user's messages they deleted for themselves in this
    /// session. Such a chat isn't saved: <c>ChatRepository.SaveManyAsync</c> stores a missing last
    /// message as a new row, which would bring the message back, and send it after a restart if it
    /// was still sending (2c retest 2, 2026-12-11). The bridge sends the corrected preview right after.
    /// </summary>
    private bool PreviewWasDeletedHere(Chat chat) =>
        chat.LastMessage is { } last &&
        (_deletedMessages.Contains(last.Id) || (last is { IsOutgoing: true, IsRevoked: false } && WasDeletedWhileSending(last.Id)));

    /// <summary>
    /// Marks the user's message Failed in the store, the chat's cache and the open chat, where it
    /// shows "Not sent" with Retry (UX-CHAT-29, REL-SEND-02). Every layer merges the status, so a
    /// message WhatsApp confirmed in the meantime stays confirmed.
    /// </summary>
    private async Task MarkOutgoingFailedAsync(Message msg)
    {
        // A media message's ring gives way to Retry (UX-CHAT-29, UX-CHAT-32).
        EndMediaUpload(msg.Id, forget: true);
        // Deleted while its send was still running: saving it now would store it again, and it
        // would come back as "Not sent" on the next start (2b retest 3, 2026-12-12).
        if (WasDeletedWhileSending(msg.Id)) return;
        var failed = CloneMessage(msg);
        failed.Status = MessageStatus.Failed;
        if (_messageRepository != null)
        {
            try { await _messageRepository.SaveAsync(CloneMessage(failed)); }
            catch (Exception ex) { _logger?.LogWarning(ex, "Failed to save failed message {Id}", failed.Id); }
        }

        var canonChatId = CanonicalizeCacheKey(failed.ChatId);
        if (!string.IsNullOrEmpty(canonChatId) && _memoryMessageCache.ContainsKey(canonChatId))
        {
            UpsertMemoryCacheMessages(canonChatId, new[] { failed });
        }
        MessageReceived?.Invoke(this, new MessageReceivedEventArgs(failed));
    }

    /// <summary>
    /// Gives a message queued by an older version (a "pending_" ID, which WhatsApp can't use) its
    /// WhatsApp ID before its next attempt, so every attempt from now on uses that ID
    /// (REL-SEND-01). The row moves to the new ID, the chat's last message follows it, and the open
    /// chat re-keys its bubble from the event.
    /// </summary>
    private async Task AssignWhatsAppIdAsync(Message msg)
    {
        var oldId = msg.Id;
        var newId = CreateMessageId();
        msg.Id = newId;
        if (_outboxRetryCounts.TryRemove(oldId, out var count))
        {
            _outboxRetryCounts[newId] = count;
        }

        var canonChatId = CanonicalizeCacheKey(msg.ChatId);
        if (!string.IsNullOrEmpty(canonChatId) && _memoryMessageCache.TryGetValue(canonChatId, out var cachedList))
        {
            lock (cachedList)
            {
                cachedList.RemoveAll(m => m.Id == oldId);
            }
            UpsertMemoryCacheMessages(canonChatId, new[] { msg });
        }

        if (_messageRepository != null)
        {
            try
            {
                // The new row and the chat's pointer first, then the old row: Chat.LastMessageId
                // is a foreign key.
                await _messageRepository.SaveAsync(CloneMessage(msg));
                if (_chatRepository != null)
                {
                    var chat = await _chatRepository.GetByIdAsync(canonChatId)
                        ?? await _chatRepository.GetByIdAsync(msg.ChatId);
                    if (chat?.LastMessage?.Id == oldId)
                    {
                        chat.LastMessage = CloneMessage(msg);
                        await _chatRepository.SaveAsync(chat);
                    }
                }
                await _messageRepository.DeleteAsync(oldId);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't store queued message {OldId} under its WhatsApp ID {NewId}", oldId, newId);
            }
        }

        MessageReceived?.Invoke(this, new MessageReceivedEventArgs(CloneMessage(msg)));
    }

    /// <summary>True when no text or media message is waiting to be sent again.</summary>
    private bool OutboxIsEmpty => _outboxQueue.IsEmpty && _mediaOutbox.IsEmpty;

    /// <summary>Every waiting message, texts first, for merging into a chat's messages.</summary>
    private IEnumerable<Message> PendingOutboxMessages() => _outboxQueue.Concat(_mediaOutbox.Values);

    /// <summary>Takes a media message out of the outbox, with its retry bookkeeping.</summary>
    private bool RemoveFromMediaOutbox(string messageId)
    {
        bool removed = _mediaOutbox.TryRemove(messageId, out _);
        _outboxRetryCounts.TryRemove(messageId, out _);
        _outboxNotBefore.TryRemove(messageId, out _);
        return removed;
    }

    /// <summary>
    /// Starts every waiting media message that may go now, each in its own task, so retried and
    /// queued uploads run side by side as direct sends do (the bridge runs up to three large
    /// uploads at once). The limits are the text queue's: two hours, 15 failed tries in a row on
    /// one connection, and the growing wait after a failure (ADR-P11).
    /// </summary>
    private async Task ProcessMediaOutboxAsync()
    {
        if (_shuttingDown || _mediaOutbox.IsEmpty) return;
        if (!HasInternetAccess() || !HasClient || !IsClientReady || ConnectionState != ConnectionState.Connected)
        {
            return;
        }

        foreach (var (id, msg) in _mediaOutbox)
        {
            // Its upload is running (from here or a direct send): one upload per message.
            if (_mediaSendsInFlight.ContainsKey(id)) continue;

            // Deleted or cancelled while it waited (Cancel already showed it as not sent), or
            // already confirmed: nothing to send.
            if (_outboxDropped.ContainsKey(id) || _cancelledUploads.ContainsKey(id) ||
                msg.Status == MessageStatus.Sent || msg.Status == MessageStatus.Delivered || msg.Status == MessageStatus.Read)
            {
                RemoveFromMediaOutbox(id);
                continue;
            }

            if (HasWaitedTooLong(msg))
            {
                if (RemoveFromMediaOutbox(id))
                {
                    _logger?.LogWarning("Outbox message {Id} couldn't be sent for two hours; it shows as not sent.", id);
                    await MarkOutgoingFailedAsync(msg);
                }
                continue;
            }

            int retries = _outboxRetryCounts.GetOrAdd(id, 0);
            if (retries >= OutboxMaxFailuresPerConnection)
            {
                if (RemoveFromMediaOutbox(id))
                {
                    _logger?.LogWarning("Outbox message {Id} failed {Count} times in a row on one connection; it shows as not sent.", id, retries);
                    await MarkOutgoingFailedAsync(msg);
                }
                continue;
            }

            // It failed a moment ago: it waits; the others don't.
            if (_outboxNotBefore.TryGetValue(id, out var notBefore) && DateTimeOffset.UtcNow < notBefore) continue;

            // Claimed before its task starts, so a second pass or a direct send can't start it too.
            if (!_mediaSendsInFlight.TryAdd(id, 0)) continue;
            int attempt = retries + 1;
            _ = Task.Run(() => SendQueuedMediaAsync(msg, attempt));
        }
    }

    /// <summary>
    /// One attempt to send a waiting media message, claimed in <see cref="_mediaSendsInFlight"/> by
    /// <see cref="ProcessMediaOutboxAsync"/>. Written: it leaves the outbox. Cancelled, refused, or
    /// its file is gone: "Not sent" with Retry (UX-CHAT-29). Otherwise it waits and goes again.
    /// </summary>
    private async Task SendQueuedMediaAsync(Message msg, int attempt)
    {
        var claimedId = msg.Id;
        bool written = false;
        bool failedForGood = false;
        try
        {
            if (!WhatsAppNative.IsValidOutgoingMessageId(msg.Id))
            {
                // A row queued by an older version: it moves to a WhatsApp ID first (REL-SEND-01).
                _mediaOutbox.TryRemove(claimedId, out _);
                await AssignWhatsAppIdAsync(msg);
                _mediaSendsInFlight.TryAdd(msg.Id, 0);
                _mediaOutbox[msg.Id] = msg;
            }

            _logger?.LogInformation("Dispatching queued message {Id} (attempt {Attempt})", msg.Id, attempt);
            TrackMediaUpload(msg);
            BridgeResult? sendResult = null;
            bool fileMissing = false;
            if (_cancelledUploads.ContainsKey(msg.Id))
            {
                // Cancelled since it was claimed: not sent (MediaSendFailedForGood).
            }
            else if (!string.IsNullOrEmpty(msg.Content.LocalFilePath) && File.Exists(msg.Content.LocalFilePath))
            {
                sendResult = await WhatsAppCommands.SendMediaAsync(
                    _client,
                    msg.ChatId,
                    msg.Content.LocalFilePath,
                    ToBridgeMediaType(msg.Content.Type),
                    msg.Content.Caption ?? msg.Content.Text,
                    msg.Content.FileName,
                    msg.Id,
                    MediaSendDetails.From(msg.Content));
                if (sendResult is { IsSuccess: true })
                {
                    written = true;
                }
                else if (sendResult is { } r)
                {
                    _logger?.LogInformation("Outbox send for message {Id} returned {Status}.", msg.Id, r.Status);
                }
            }
            else
            {
                fileMissing = true;
                _logger?.LogWarning("Outbox media message {Id}: its file is gone; it shows as not sent.", msg.Id);
            }
            failedForGood = MediaSendFailedForGood(msg.Id, sendResult, fileMissing);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error executing send in outbox queue for message {Id}", msg.Id);
            failedForGood = _cancelledUploads.ContainsKey(msg.Id);
        }
        finally
        {
            // Settled before the claim goes, so the next pass can't start it again in between.
            if (written || failedForGood)
            {
                // Written: it stays "sending" until WhatsApp's ack (plan-02 stage 2c).
                RemoveFromMediaOutbox(msg.Id);
            }
            else
            {
                int attempts = NoteFailedSendAttempt(msg.Id);
                _logger?.LogInformation(
                    "Outbox send did not succeed for message {Id} on attempt {Attempt}; next try in {Delay} s or after a reconnect.",
                    msg.Id, attempts, (int)OutboxRetryDelay(attempts).TotalSeconds);
            }
            _mediaSendsInFlight.TryRemove(msg.Id, out _);
            _mediaSendsInFlight.TryRemove(claimedId, out _);
        }

        // Cancelled, refused, or its file is gone: no later try helps, so it shows "Not sent" with
        // Retry. A lost connection or a stall keeps the clock instead (ADR-P11).
        if (failedForGood) await MarkOutgoingFailedAsync(msg);
    }

    public async Task ProcessOutboxQueueAsync()
    {
        await ProcessMediaOutboxAsync();
        if (_shuttingDown || _outboxQueue.IsEmpty) return;
        if (!HasInternetAccess() || !HasClient || !IsClientReady || ConnectionState != ConnectionState.Connected)
        {
            return;
        }

        if (!await _outboxLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            while (!_shuttingDown && _outboxQueue.TryPeek(out var msg))
            {
                if (!HasInternetAccess() || !HasClient || !IsClientReady || ConnectionState != ConnectionState.Connected)
                {
                    break;
                }

                // Deleted or cancelled while it waited (Cancel already showed it as not sent), or
                // already confirmed: nothing to send.
                if (_outboxDropped.ContainsKey(msg.Id) || _cancelledUploads.ContainsKey(msg.Id) ||
                    msg.Status == MessageStatus.Sent || msg.Status == MessageStatus.Delivered || msg.Status == MessageStatus.Read)
                {
                    RemoveOutboxHead(msg.Id);
                    continue;
                }

                // A message that can't go keeps the clock and goes later (Ashish, 2026-12-11). It
                // shows "Not sent" with Retry only after two hours, after failing time after time on
                // a connection that stays up, or when WhatsApp rejects it (the bridge's nack).
                if (HasWaitedTooLong(msg))
                {
                    _logger?.LogWarning("Outbox message {Id} couldn't be sent for two hours; it shows as not sent.", msg.Id);
                    RemoveOutboxHead(msg.Id);
                    await MarkOutgoingFailedAsync(msg);
                    continue;
                }

                int retries = _outboxRetryCounts.GetOrAdd(msg.Id, 0);
                if (retries >= OutboxMaxFailuresPerConnection)
                {
                    _logger?.LogWarning("Outbox message {Id} failed {Count} times in a row on one connection; it shows as not sent.", msg.Id, retries);
                    RemoveOutboxHead(msg.Id);
                    await MarkOutgoingFailedAsync(msg);
                    continue;
                }

                // It failed a moment ago: wait, and keep everything queued behind it in order.
                if (_outboxNotBefore.TryGetValue(msg.Id, out var notBefore) && DateTimeOffset.UtcNow < notBefore)
                {
                    break;
                }

                if (msg.Content.Type != MessageContentType.Text)
                {
                    // Media wait in their own outbox (ProcessMediaOutboxAsync).
                    var media = msg;
                    RemoveOutboxHead(media.Id);
                    _mediaOutbox[media.Id] = media;
                    continue;
                }

                if (!WhatsAppNative.IsValidOutgoingMessageId(msg.Id))
                {
                    await AssignWhatsAppIdAsync(msg);
                }

                _logger?.LogInformation("Dispatching queued message {Id} (attempt {Attempt})", msg.Id, retries + 1);

                bool written = false;
                try
                {
                    var quotedId = msg.Content.QuotedMessageId ?? msg.QuotedMessageId;
                    if (!string.IsNullOrEmpty(quotedId) && quotedId.StartsWith("pending_"))
                    {
                        quotedId = null;
                    }
                    var sendResult = await WhatsAppCommands.SendMessageAsync(
                        _client,
                        msg.ChatId,
                        msg.Content.Text,
                        quotedId,
                        msg.Content.QuotedText ?? msg.QuotedText,
                        msg.Content.QuotedParticipant ?? msg.QuotedParticipant ?? msg.Content.QuotedSender ?? msg.QuotedSender,
                        msg.Id);
                    if (sendResult.IsSuccess)
                    {
                        written = true;
                    }
                    else
                    {
                        _logger?.LogInformation("Outbox send for message {Id} returned {Status}.", msg.Id, sendResult.Status);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Error executing send in outbox queue for message {Id}", msg.Id);
                }

                if (written)
                {
                    // Written to WhatsApp under its own ID. It stays "sending" until the server's
                    // ack arrives as a message event: Sent with WhatsApp's time, or Failed on a
                    // rejection. With no ack it stays "sending", and the reconnect after a dead
                    // connection loads it again from the store (plan-02 stage 2c).
                    RemoveOutboxHead(msg.Id);
                    continue;
                }

                int attempts = NoteFailedSendAttempt(msg.Id);
                _logger?.LogInformation(
                    "Outbox send did not succeed for message {Id} on attempt {Attempt}; next try in {Delay} s or after a reconnect.",
                    msg.Id, attempts, (int)OutboxRetryDelay(attempts).TotalSeconds);
                break;
            }
        }
        finally
        {
            _outboxLock.Release();
        }
    }

    /// <summary>Removes the queue's head, which the caller peeked, and its bookkeeping.</summary>
    private void RemoveOutboxHead(string messageId)
    {
        _outboxQueue.TryDequeue(out _);
        _outboxRetryCounts.TryRemove(messageId, out _);
        _outboxNotBefore.TryRemove(messageId, out _);
        // A deleted message stays marked (DropFromOutbox), so a late path can't queue it again.
        // _outboxRetriedAt stays too: a written message whose ack never comes is queued again
        // after the reconnect, and its two hours still count from the Retry.
    }

    /// <summary>
    /// True when a later try can still send a media message that failed with
    /// <paramref name="status"/>, so it keeps the clock and the outbox tries again (ADR-P11): no
    /// connection or client yet, already uploading, no data for 30 s (<see cref="BridgeStatus.Timeout"/>),
    /// a lost connection (<see cref="BridgeStatus.Network"/>), or stopped by quit or a delete
    /// (<see cref="BridgeStatus.Cancelled"/>; the user's Cancel is tracked apart). A large upload
    /// resumes where the server stopped. False when the media server refused the file, or the
    /// file is unreadable, too large or invalid: "Not sent" with Retry (UX-CHAT-29).
    /// </summary>
    internal static bool MayRetryMediaSend(BridgeStatus status) =>
        status is BridgeStatus.NotConnected or BridgeStatus.NoClient or BridgeStatus.Busy
            or BridgeStatus.Timeout or BridgeStatus.Network or BridgeStatus.Cancelled;

    // -----------------------------------------------------------------------------------------
    // Media upload state (plan-02 stage 2b, UX-CHAT-32, ADR-P11). The bubble of a media message
    // being sent shows a ring with Cancel: indeterminate while it waits or the bridge prepares
    // the file, then the share of bytes sent, never 100 % before the server has the file. All
    // changes happen under one lock, so a late event can't bring back a ring that has ended.
    // -----------------------------------------------------------------------------------------

    private readonly object _mediaUploadLock = new();

    public MediaUploadProgress GetMediaUploadProgress(string messageId) =>
        !string.IsNullOrEmpty(messageId) && _mediaUploads.TryGetValue(messageId, out var upload)
            ? upload
            : new MediaUploadProgress(messageId ?? string.Empty, MediaUploadState.None, 0, 0);

    /// <summary>Records and announces an upload's new state. Call under <see cref="_mediaUploadLock"/>.</summary>
    private void PublishMediaUpload(MediaUploadProgress upload)
    {
        _mediaUploads[upload.MessageId] = upload;
        // Handlers only queue work for the UI thread, so raising under the lock keeps the order.
        MediaUploadProgressChanged?.Invoke(this, upload);
    }

    /// <summary>
    /// Shows the ring on a media message about to be sent or waiting to go. Not for one whose file
    /// the server already has in this session (a later try only writes the message), nor one the
    /// user cancelled.
    /// </summary>
    private void TrackMediaUpload(Message msg)
    {
        if (!msg.IsOutgoing || msg.Status != MessageStatus.Sending || msg.Content.Type == MessageContentType.Text) return;
        lock (_mediaUploadLock)
        {
            if (_mediaUploads.ContainsKey(msg.Id) || _mediaUploaded.ContainsKey(msg.Id) || _cancelledUploads.ContainsKey(msg.Id)) return;
            PublishMediaUpload(new MediaUploadProgress(msg.Id, MediaUploadState.Waiting, 0, 0));
        }
    }

    /// <summary>Applies an upload progress event from the bridge.</summary>
    private void ApplyUploadProgress(string messageId, string phase, long done, long total)
    {
        lock (_mediaUploadLock)
        {
            // Not tracked: the message already went, failed or was deleted.
            if (!_mediaUploads.TryGetValue(messageId, out var current)) return;
            switch (phase)
            {
                case "preparing":
                    _openUploadAttempts.TryAdd(messageId, 0);
                    _mediaUploaded.TryRemove(messageId, out _);
                    PublishMediaUpload(new MediaUploadProgress(messageId, MediaUploadState.Preparing, 0, 0));
                    break;
                case "uploading" when _openUploadAttempts.ContainsKey(messageId):
                    PublishMediaUpload(new MediaUploadProgress(messageId, MediaUploadState.Uploading, Math.Min(done, total), total));
                    break;
                case "uploaded":
                    // The server has the file. The message is being written; the bubble keeps its
                    // clock until WhatsApp's ack, and a later try writes it without uploading.
                    _openUploadAttempts.TryRemove(messageId, out _);
                    _mediaUploaded.TryAdd(messageId, 0);
                    PublishMediaUpload(new MediaUploadProgress(messageId, MediaUploadState.Uploaded, 0, 0));
                    break;
                case "stopped":
                    // Goes again by itself (ADR-P11) unless the send's result says otherwise, which
                    // ends the ring (EndMediaUpload).
                    _openUploadAttempts.TryRemove(messageId, out _);
                    if (current.IsActive)
                    {
                        PublishMediaUpload(new MediaUploadProgress(messageId, MediaUploadState.Waiting, 0, 0));
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Ends the ring: the message was written (<paramref name="forget"/> false: the server keeps
    /// the file for a resend), failed for good, was cancelled or deleted.
    /// </summary>
    private void EndMediaUpload(string messageId, bool forget)
    {
        lock (_mediaUploadLock)
        {
            _openUploadAttempts.TryRemove(messageId, out _);
            if (forget) _mediaUploaded.TryRemove(messageId, out _);
            if (_mediaUploads.TryRemove(messageId, out var current) && current.IsActive)
            {
                // A written message ends as Uploaded even when its send's result came before the
                // bridge's "uploaded" event, so the bubble can tell Narrator it finished (UX-CHAT-32).
                var end = forget ? MediaUploadState.None : MediaUploadState.Uploaded;
                MediaUploadProgressChanged?.Invoke(this, new MediaUploadProgress(messageId, end, 0, 0));
            }
        }
    }

    /// <summary>
    /// The bridge's answer to stopping <paramref name="messageId"/>'s upload, or
    /// <see cref="BridgeStatus.NotFound"/> without a bridge.
    /// </summary>
    private BridgeStatus CancelBridgeUpload(string messageId)
    {
        if (IsTestingMode || _bridgeLoadError != null) return BridgeStatus.NotFound;
        try
        {
            return WhatsAppNative.CancelUpload(messageId);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return BridgeStatus.NotFound;
        }
    }

    /// <summary>The longest Cancel waits for a send the app started but the bridge hasn't begun uploading.</summary>
    private static readonly TimeSpan CancelWaitForUploadStart = TimeSpan.FromSeconds(30);

    public async Task<bool> CancelMediaUploadAsync(string messageId)
    {
        if (string.IsNullOrEmpty(messageId) || !GetMediaUploadProgress(messageId).IsActive) return false;

        // From here the outbox drops it and any send result shows it as not sent.
        _cancelledUploads.TryAdd(messageId, 0);
        var waitUntil = DateTimeOffset.UtcNow + CancelWaitForUploadStart;
        while (true)
        {
            // Off the UI thread: the bridge also deletes the encrypted file kept for a retry.
            var status = await Task.Run(() => CancelBridgeUpload(messageId));
            if (status == BridgeStatus.Ok)
            {
                // Its send returns Cancelled and shows "Not sent" (the send paths below).
                _logger?.LogInformation("Cancelled the upload of message {Id}", messageId);
                return true;
            }
            if (status == BridgeStatus.Busy)
            {
                // The server has the file and the message is being written: it goes.
                _cancelledUploads.TryRemove(messageId, out _);
                _logger?.LogInformation("Cancel for message {Id} came after its upload finished; it is being sent.", messageId);
                return false;
            }
            // Nothing uploading. A send the app started may not have reached the upload yet (the
            // bridge checks the file and the limits first); its result shows "Not sent" when it ends.
            if (!_mediaSendsInFlight.ContainsKey(messageId) || DateTimeOffset.UtcNow >= waitUntil) break;
            await Task.Delay(100);
        }

        if (_mediaSendsInFlight.ContainsKey(messageId))
        {
            _logger?.LogInformation("Cancel for message {Id}: its send hasn't reached the upload yet; it shows as not sent when it ends.", messageId);
            return true;
        }

        // Waiting in the outbox: it leaves it now (media) or when the queue reaches it.
        _mediaOutbox.TryRemove(messageId, out var msg);
        msg ??= _outboxQueue.FirstOrDefault(m => m.Id == messageId);
        if (msg == null && _messageRepository != null)
        {
            try { msg = await _messageRepository.GetByIdAsync(messageId); }
            catch (Exception ex) { _logger?.LogWarning(ex, "Couldn't read cancelled message {Id}", messageId); }
        }
        if (msg is { IsOutgoing: true, Status: MessageStatus.Sending })
        {
            await MarkOutgoingFailedAsync(msg);
        }
        else
        {
            EndMediaUpload(messageId, forget: true);
        }
        _logger?.LogInformation("Cancelled message {Id} before its upload started", messageId);
        return true;
    }

    /// <summary>
    /// After a media send's attempt: whether the message now shows "Not sent". A cancelled one does,
    /// whatever the bridge answered, unless it was written; so does a missing file or a failure no
    /// later try can fix (<see cref="MayRetryMediaSend"/>).
    /// </summary>
    private bool MediaSendFailedForGood(string messageId, BridgeResult? result, bool fileMissing)
    {
        if (result is { IsSuccess: true })
        {
            _cancelledUploads.TryRemove(messageId, out _);
            EndMediaUpload(messageId, forget: false);
            return false;
        }
        if (_cancelledUploads.ContainsKey(messageId)) return true;
        if (fileMissing) return true;
        return result is { } r && !MayRetryMediaSend(r.Status);
    }

    private static int ToBridgeMediaType(MessageContentType type) => type switch
    {
        MessageContentType.Image => 0,
        MessageContentType.Video => 1,
        MessageContentType.Audio => 2,
        _ => 3
    };

    public string CreateMessageId()
    {
        if (!IsTestingMode && _bridgeLoadError == null)
        {
            try
            {
                var id = WhatsAppNative.NewMessageId();
                if (id != null) return id;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                // No usable bridge: the local generator below makes the same kind of ID.
            }
        }
        return CreateLocalMessageId();
    }

    /// <summary>WhatsApp Web's ID shape, "3EB0" and 18 hex digits, from 9 random bytes.</summary>
    private static string CreateLocalMessageId() =>
        "3EB0" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9));

    public async Task<Message> SendMessageAsync(string chatId, MessageContent content, string? clientMessageId = null, CancellationToken ct = default)
    {
        var msg = new Message
        {
            // REL-SEND-01: the WhatsApp ID exists before anything else and never changes. An ID
            // the bridge wouldn't accept is replaced; the caller takes the returned one.
            Id = WhatsAppNative.IsValidOutgoingMessageId(clientMessageId) ? clientMessageId : CreateMessageId(),
            ChatId = chatId,
            PlatformId = PlatformId,
            Content = content,
            Timestamp = DateTimeOffset.UtcNow,
            Status = MessageStatus.Sending,
            SenderId = "me",
            IsOutgoing = true
        };

        if (IsTestingMode || chatId.StartsWith("sample_wa_"))
        {
            msg.Status = MessageStatus.Sent;
            _testingMessages.Add(msg);
            MessageReceived?.Invoke(this, new MessageReceivedEventArgs(msg));
            return msg;
        }

        // Committed before any network call (REL-SEND-01), so quitting or a crash can't lose it:
        // the outbox finds it again on the next connect (REL-SEND-03).
        var canonSendChatId = CanonicalizeCacheKey(chatId);
        if (_messageRepository != null)
        {
            try
            {
                await _messageRepository.SaveAsync(CloneMessage(msg));
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to persist outgoing message {Id}", msg.Id);
            }
        }
        UpsertMemoryCacheMessages(canonSendChatId, new[] { msg });

        bool written = false;
        bool attempted = false;
        bool failedForGood = false;
        bool queued = false;
        bool connected = HasClient && IsClientReady && ConnectionState == ConnectionState.Connected && HasInternetAccess();
        if (content.Type == MessageContentType.Text)
        {
            // The previous text to this chat finishes its attempt first, and a text with earlier
            // ones still queued waits behind them, so texts go in the order they were sent
            // (REL-SEND-03). The bubble is already showing with its clock; only this send waits.
            var gate = _chatSendGates.GetOrAdd(canonSendChatId, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                connected = HasClient && IsClientReady && ConnectionState == ConnectionState.Connected && HasInternetAccess();
                if (connected && !WasDeletedWhileSending(msg.Id) && !HasQueuedMessageForChat(canonSendChatId))
                {
                    try
                    {
                        var quotedId = content.QuotedMessageId;
                        if (!string.IsNullOrEmpty(quotedId) && quotedId.StartsWith("pending_"))
                        {
                            quotedId = null;
                        }
                        // No cancellation token once started: abandoning a send that the server may
                        // still accept would queue a duplicate. The bridge times the send out itself.
                        ct.ThrowIfCancellationRequested();
                        attempted = true;
                        var result = await WhatsAppCommands.SendMessageAsync(_client, chatId, content.Text, quotedId, content.QuotedText, content.QuotedParticipant ?? content.QuotedSender, msg.Id);
                        if (result.IsSuccess)
                        {
                            written = true;
                        }
                        else
                        {
                            _logger?.LogInformation("Direct send for message {Id} returned {Status}; queuing for retry", msg.Id, result.Status);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Direct send failed for message {Id}; queuing for retry", msg.Id);
                    }
                }

                if (!written)
                {
                    // Queued before the gate opens, so the next text to this chat sees it and
                    // queues behind it. Keeps the clock (Ashish, 2026-12-11); a failed direct
                    // attempt counts as its first try, so the next one waits a moment.
                    if (attempted) NoteFailedSendAttempt(msg.Id);
                    _logger?.LogInformation("Message {Id} enqueued in Outbox.", msg.Id);
                    EnqueueOutbox(msg);
                    queued = true;
                }
            }
            finally
            {
                gate.Release();
            }
        }
        else if (connected && !string.IsNullOrEmpty(content.LocalFilePath) && File.Exists(content.LocalFilePath))
        {
            _mediaSendsInFlight.TryAdd(msg.Id, 0);
            TrackMediaUpload(msg);
            BridgeResult? result = null;
            try
            {
                // As for text: no cancellation token once the upload has started; the user's
                // Cancel on the bubble stops it (CancelMediaUploadAsync).
                ct.ThrowIfCancellationRequested();
                attempted = true;
                if (!_cancelledUploads.ContainsKey(msg.Id))
                {
                    var sent = await WhatsAppCommands.SendMediaAsync(
                        _client,
                        chatId,
                        content.LocalFilePath,
                        ToBridgeMediaType(content.Type),
                        content.Caption ?? content.Text,
                        content.FileName,
                        msg.Id,
                        MediaSendDetails.From(content));
                    result = sent;
                    if (sent.IsSuccess)
                    {
                        written = true;
                    }
                    else
                    {
                        _logger?.LogInformation("Direct media send for message {Id} returned {Status}", msg.Id, sent.Status);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Direct media send failed for message {Id}", msg.Id);
            }
            finally
            {
                // Cancelled, refused by the media server or an unreadable file: "Not sent" with
                // Retry. A lost connection or a stall keeps the clock and goes from the outbox
                // (ADR-P11).
                failedForGood = MediaSendFailedForGood(msg.Id, result, fileMissing: false);
                _mediaSendsInFlight.TryRemove(msg.Id, out _);
            }
        }

        if (failedForGood)
        {
            await MarkOutgoingFailedAsync(msg);
            msg.Status = MessageStatus.Failed;
        }
        else if (!written && !queued)
        {
            // Keeps the clock and goes from the outbox (Ashish, 2026-12-11); a failed direct
            // attempt counts as its first try, so the next one waits a moment.
            if (attempted) NoteFailedSendAttempt(msg.Id);
            _logger?.LogInformation("Message {Id} enqueued in Outbox.", msg.Id);
            EnqueueOutbox(msg);
        }
        // Written: the message stays "sending" until the server's ack arrives as a message event,
        // Sent with WhatsApp's time or Failed on a rejection (plan-02 stage 2c, REL-SEND-02).

        // The chat's last message, after the send so it doesn't delay it. Not for a message the
        // user deleted during the send: saving the chat would store the message again.
        if (_chatRepository != null && !WasDeletedWhileSending(msg.Id))
        {
            try
            {
                var chat = await _chatRepository.GetByIdAsync(canonSendChatId)
                    ?? await _chatRepository.GetByIdAsync(chatId);
                if (chat != null)
                {
                    chat.LastMessage = CloneMessage(msg);
                    chat.LastMessageTime = msg.Timestamp;
                    await _chatRepository.SaveAsync(chat);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to update the chat of outgoing message {Id}", msg.Id);
            }
        }

        return CloneMessage(msg);
    }

    public async Task<bool> RetryMessageAsync(string chatId, string messageId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(messageId) || _messageRepository == null) return false;
        if (IsTestingMode || chatId.StartsWith("sample_wa_")) return false;
        ct.ThrowIfCancellationRequested();

        Message? msg;
        try
        {
            // The user's Retry is the only way back to Sending (MessageStatusRules). A message
            // that is already Sending again (an earlier Retry, or the outbox after a reconnect) is
            // queued below; confirmed, deleted or unknown ones are left alone.
            await _messageRepository.MarkForRetryAsync(messageId);
            msg = await _messageRepository.GetByIdAsync(messageId);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't mark message {Id} for retry", messageId);
            return false;
        }
        if (msg is not { IsOutgoing: true, Status: MessageStatus.Sending }) return false;

        _outboxRetryCounts.TryRemove(msg.Id, out _);
        _outboxNotBefore.TryRemove(msg.Id, out _);
        _outboxDropped.TryRemove(msg.Id, out _);
        _cancelledUploads.TryRemove(msg.Id, out _);
        // The outbox's two hours start again from this Retry.
        _outboxRetriedAt[msg.Id] = DateTimeOffset.UtcNow;

        // The chat's cache follows the store: its merge won't move Failed back to Sending.
        var canonChatId = CanonicalizeCacheKey(msg.ChatId);
        if (!string.IsNullOrEmpty(canonChatId) && _memoryMessageCache.TryGetValue(canonChatId, out var cachedList))
        {
            lock (cachedList)
            {
                foreach (var cached in cachedList)
                {
                    if (cached.Id == msg.Id) cached.Status = MessageStatus.Sending;
                }
            }
        }

        _logger?.LogInformation("Retrying message {Id}", msg.Id);
        EnqueueOutbox(msg);
        return true;
    }

    public (bool IsSyncing, int Progress) GetNativeSyncStatus()
    {
        if (IsTestingMode || !HasClient)
        {
            return (false, -1);
        }

        try
        {
            var ptr = WhatsAppNative.wa_get_sync_status(_client);
            if (ptr == IntPtr.Zero) return (false, -1);
            try
            {
                var json = Marshal.PtrToStringUTF8(ptr);
                if (string.IsNullOrWhiteSpace(json)) return (false, -1);
                using var doc = JsonDocument.Parse(json);
                bool syncing = doc.RootElement.TryGetProperty("isSyncing", out var sProp) && sProp.GetBoolean();
                int progress = doc.RootElement.TryGetProperty("progress", out var pProp) ? pProp.GetInt32() : -1;
                return (syncing, progress);
            }
            finally
            {
                WhatsAppNative.wa_free_string(ptr);
            }
        }
        catch
        {
            return (false, -1);
        }
    }

    public Task MarkAsReadAsync(string chatId, string messageId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<Contact>> GetContactsAsync(CancellationToken ct = default)
    {
        if (IsTestingMode)
        {
            return WhatsAppTestData.GetTestingContacts();
        }

        return await Task.Run(async () =>
        {
            var ptr = WhatsAppNative.wa_get_contacts(_client);
            if (ptr == IntPtr.Zero)
            {
                return (IReadOnlyList<Contact>)Array.Empty<Contact>();
            }

            try
            {
                var json = Marshal.PtrToStringUTF8(ptr);
                if (string.IsNullOrEmpty(json))
                {
                    return (IReadOnlyList<Contact>)Array.Empty<Contact>();
                }

                var nativeContacts = JsonSerializer.Deserialize(json, WhatsAppBridgeJsonContext.Default.ListNativeContactDto);

                if (nativeContacts == null || nativeContacts.Count == 0)
                {
                    return (IReadOnlyList<Contact>)Array.Empty<Contact>();
                }

                var result = new List<Contact>();
                foreach (var nc in nativeContacts)
                {
                    if (string.IsNullOrEmpty(nc.Id) ||
                        People.Core.Helpers.ContactNameHelper.GetNameRank(nc.Name) != People.Core.Helpers.ContactNameHelper.RankSavedName)
                    {
                        continue;
                    }
                    var contact = new Contact
                    {
                        Id = nc.Id,
                        Name = nc.Name!.Trim(),
                        PhoneNumber = nc.PhoneNumber,
                        PlatformId = "WhatsApp"
                    };
                    result.Add(contact);
                }

                // Persist to IContactRepository in a single batch
                try
                {
                    if (_contactRepository != null && result.Count > 0)
                    {
                        await _contactRepository.SaveManyAsync(result);
                    }
                }
                catch { }

                return (IReadOnlyList<Contact>)result;
            }
            finally
            {
                WhatsAppNative.wa_free_string(ptr);
            }
        }, ct);
    }

    public string? TryGetCachedProfilePicture(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId))
            return null;

        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
        var canonKey = string.Equals(cleanId, "self", StringComparison.OrdinalIgnoreCase)
            ? "self"
            : CanonicalizeCacheKey(cleanId);

        if (string.Equals(canonKey, "self", StringComparison.OrdinalIgnoreCase))
            return null;

        return TryFindExistingLocalAvatar(canonKey);
    }

    public Task<string?> GetProfilePictureUrlAsync(string chatId, CancellationToken ct = default)
    {
        if (IsTestingMode || !HasClient || string.IsNullOrEmpty(chatId))
        {
            return Task.FromResult<string?>(null);
        }

        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
        var canonKey = string.Equals(cleanId, "self", StringComparison.OrdinalIgnoreCase)
            ? "self"
            : CanonicalizeCacheKey(cleanId);

        if (!string.Equals(canonKey, "self", StringComparison.OrdinalIgnoreCase))
        {
            var localHit = TryFindExistingLocalAvatar(canonKey);
            if (!string.IsNullOrEmpty(localHit))
            {
                return Task.FromResult<string?>(localHit);
            }
        }

        var task = _inflightPictureLookups.GetOrAdd(canonKey, _ => FetchAndCacheProfilePictureInternalAsync(cleanId, canonKey));
        return ct.CanBeCanceled ? task.WaitAsync(ct) : task;
    }

    private async Task<string?> FetchAndCacheProfilePictureInternalAsync(string cleanId, string canonKey)
    {
        try
        {
            // Always finish asynchronously: the finally below removes this task from
            // _inflightPictureLookups, which must happen after GetOrAdd has stored it. A cached
            // URL can complete the bridge command on this thread before it returns.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

            var result = await WhatsAppCommands.GetProfilePictureAsync(_client, cleanId, preview: true).ConfigureAwait(false);
            var rawUrl = result.IsSuccess ? result.Payload : null;

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return null;
            }

            string? finalUrl = rawUrl;
            if (rawUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                finalUrl = await EnsureLocalAvatarAsync(canonKey, rawUrl, CancellationToken.None).ConfigureAwait(false) ?? rawUrl;
            }

            if (!string.Equals(canonKey, "self", StringComparison.OrdinalIgnoreCase))
            {
                await UpdateChatPictureInRepoAsync(canonKey, finalUrl).ConfigureAwait(false);
                ChatPictureUpdated?.Invoke(this, (canonKey, finalUrl));
            }
            return finalUrl;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to resolve profile picture for chat {ChatId}", cleanId);
            return null;
        }
        finally
        {
            _inflightPictureLookups.TryRemove(canonKey, out _);
        }
    }

    public async Task MarkChatAsReadAsync(string chatId, CancellationToken ct = default)
    {
        if (IsTestingMode || string.IsNullOrWhiteSpace(chatId)) return;

        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
        if (HasClient)
        {
            await Task.Run(() => WhatsAppNative.wa_mark_chat_read(_client, cleanId), ct);
        }

        if (_chatRepository != null)
        {
            try
            {
                var chat = await _chatRepository.GetByIdAsync(chatId);
                if (chat != null && chat.UnreadCount > 0)
                {
                    chat.UnreadCount = 0;
                    await _chatRepository.SaveAsync(chat);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to persist chat read state to SQLite for {ChatId}", chatId);
            }
        }
    }

    public async Task<bool> SendReactionAsync(string chatId, string messageId, string emoji, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(messageId))
            return false;

        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;

        Message? msg = null;
        if (_messageRepository != null)
        {
            try
            {
                msg = await _messageRepository.GetByIdAsync(messageId);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to load message {MessageId} for reaction", messageId);
            }
        }

        int fromMe = msg?.IsOutgoing == true ? 1 : 0;
        string? senderId = msg?.SenderId;

        if (IsTestingMode || !HasClient || chatId.StartsWith("sample_wa_"))
        {
            var testMsg = _testingMessages.FirstOrDefault(m => m.Id == messageId) 
                          ?? WhatsAppTestData.FindTestingMessage(messageId);
            if (testMsg != null)
            {
                testMsg.SetUserReaction("me", "You", isFromMe: true, emoji);
                if (!_testingMessages.Any(m => m.Id == testMsg.Id))
                {
                    _testingMessages.Add(testMsg);
                }
                MessageReceived?.Invoke(this, new MessageReceivedEventArgs(testMsg));
                return true;
            }
        }

        var sent = false;
        if (HasClient)
        {
            // Not cancellable once started, so the local copy always matches what was sent.
            ct.ThrowIfCancellationRequested();
            var result = await WhatsAppCommands.SendReactionAsync(_client, cleanId, messageId, senderId, fromMe == 1, emoji);
            sent = result.IsSuccess;
            if (!sent)
            {
                _logger?.LogInformation("Reaction for {MessageId} returned {Status}", messageId, result.Status);
            }
        }

        if (_messageRepository != null && msg != null)
        {
            try
            {
                msg.SetUserReaction("me", "You", isFromMe: true, emoji);
                await _messageRepository.SaveAsync(msg);
                MessageReceived?.Invoke(this, new MessageReceivedEventArgs(msg));
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to persist reaction update to SQLite for {MessageId}", messageId);
            }
        }

        return sent;
    }

    /// <summary>
    /// Used when there is no bridge client to ask. The same numbers as the bridge's fallbacks
    /// (<c>FALLBACK_*_LIMIT_MB</c> in lib.rs) and WhatsApp's 2 GB document limit.
    /// </summary>
    internal static readonly MediaSizeLimits FallbackMediaSizeLimits =
        new(ImageBytes: 16L << 20, VideoBytes: 64L << 20, AudioBytes: 16L << 20, DocumentBytes: 2048L << 20);

    private MediaSizeLimits? _lastLoggedMediaLimits;

    public async Task<MediaSizeLimits> GetMediaSizeLimitsAsync(CancellationToken ct = default)
    {
        if (IsTestingMode || !HasClient) return FallbackMediaSizeLimits;

        var result = await WhatsAppCommands.GetMediaLimitsAsync(_client, ct);
        if (result.IsSuccess && MediaSizeLimits.TryParse(result.Payload, FallbackMediaSizeLimits.DocumentBytes, out var limits))
        {
            if (limits != _lastLoggedMediaLimits)
            {
                _lastLoggedMediaLimits = limits;
                _logger?.LogInformation(
                    "Media limits: image {Image} MiB, video {Video} MiB, audio {Audio} MiB, document {Document} MiB",
                    limits.ImageBytes >> 20, limits.VideoBytes >> 20, limits.AudioBytes >> 20, limits.DocumentBytes >> 20);
            }
            return limits;
        }

        _logger?.LogWarning("Reading media limits returned {Status}; using the fallback limits", result.Status);
        return FallbackMediaSizeLimits;
    }

    public async Task<bool> DeleteMessageAsync(string chatId, string messageId, bool forEveryone = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(messageId))
            return false;

        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;

        if (!forEveryone) _deletedMessages.Add(messageId);
        // A message deleted before it was sent must never go out afterwards (plan-02 stage 2c).
        DropFromOutbox(messageId);
        if (_mediaUploads.ContainsKey(messageId))
        {
            // Its upload stops, and the encrypted file kept for a retry goes (plan-02 stage 2b).
            // The bridge's delete does the same when it runs; this covers a delete while offline.
            EndMediaUpload(messageId, forget: true);
            _ = Task.Run(() => CancelBridgeUpload(messageId));
        }
        if (_memoryMessageCache.TryGetValue(CanonicalizeCacheKey(chatId), out var cachedList))
        {
            // Reopening the chat in this session must not bring it back from RAM: gone for me,
            // deleted for everyone (2026-12-12).
            lock (cachedList)
            {
                if (!forEveryone)
                {
                    cachedList.RemoveAll(m => string.Equals(m.Id, messageId, StringComparison.Ordinal));
                }
                else if (cachedList.FirstOrDefault(m => string.Equals(m.Id, messageId, StringComparison.Ordinal)) is { } cached)
                {
                    cached.Content = new MessageContent
                    {
                        Type = MessageContentType.Text,
                        Text = cached.IsOutgoing ? "You deleted this message" : "This message was deleted",
                        IsRevoked = true,
                    };
                    cached.Reactions = new List<MessageReaction>();
                    cached.IsEdited = false;
                }
            }
        }

        if (IsTestingMode || cleanId.StartsWith("sample_wa_"))
        {
            if (_messageRepository != null)
            {
                try { await _messageRepository.DeleteAsync(messageId); } catch { }
            }
            return true;
        }

        if (!forEveryone)
        {
            return await DeleteForMeAsync(cleanId, messageId);
        }

        if (!HasClient || !IsClientReady)
        {
            if (_messageRepository != null)
            {
                try
                {
                    var existing = await _messageRepository.GetByIdAsync(messageId);
                    if (existing != null)
                    {
                        existing.IsRevoked = true;
                        existing.Content.IsRevoked = true;
                        existing.Content.Type = MessageContentType.Text;
                        existing.Content.Text = existing.IsOutgoing ? "You deleted this message" : "This message was deleted";
                        await _messageRepository.SaveAsync(existing);
                    }
                }
                catch { }
            }
            return true;
        }

        try
        {
            // Not cancellable once started: the local copy is updated whatever the server says.
            ct.ThrowIfCancellationRequested();
            var revoke = await WhatsAppCommands.RevokeMessageAsync(_client, cleanId, messageId);
            if (!revoke.IsSuccess)
            {
                _logger?.LogInformation("Revoke for {MessageId} returned {Status}", messageId, revoke.Status);
            }
            if (_messageRepository != null)
            {
                try
                {
                    var existing = await _messageRepository.GetByIdAsync(messageId);
                    if (existing != null)
                    {
                        existing.IsRevoked = true;
                        existing.Content.IsRevoked = true;
                        existing.Content.Type = MessageContentType.Text;
                        existing.Content.Text = existing.IsOutgoing ? "You deleted this message" : "This message was deleted";
                        existing.Content.Caption = null;
                        existing.Content.LocalFilePath = null;
                        existing.Content.ThumbnailUrl = null;
                        existing.Content.FileName = null;
                        existing.Content.FileSize = null;
                        existing.Content.MediaUrl = null;
                        existing.QuotedText = null;
                        existing.QuotedSender = null;
                        existing.QuotedMessageId = null;
                        existing.QuotedParticipant = null;
                        existing.Reactions = new List<MessageReaction>();
                        existing.IsEdited = false;
                        await _messageRepository.SaveAsync(existing);
                    }
                }
                catch { }
            }
            return revoke.IsSuccess;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "DeleteMessageAsync failed for {MessageId}", messageId);
            if (_messageRepository != null)
            {
                try { await _messageRepository.DeleteAsync(messageId); } catch { }
            }
            return false;
        }
    }

    /// <summary>
    /// Delete for me. Online or not, the stored copy goes first, then the bridge's copy and the chat
    /// preview that shows it, and only then the sync to the user's other devices, which can wait for
    /// the network. An app closed meanwhile must not find the message again on its next start, where
    /// the outbox would send one that was still sending (2c retests 1 and 2, 2026-12-11).
    /// </summary>
    private async Task<bool> DeleteForMeAsync(string cleanChatId, string messageId)
    {
        bool fromMe = true;
        if (_messageRepository != null)
        {
            try
            {
                var existing = await _messageRepository.GetByIdAsync(messageId);
                if (existing != null)
                {
                    fromMe = existing.IsOutgoing;
                }
            }
            catch { }
            try { await _messageRepository.DeleteAsync(messageId); } catch { }
        }

        if (!HasClient)
        {
            return true;
        }

        try
        {
            // Also while offline: the bridge drops its copy and fixes the chat preview before it
            // tries the sync, and that preview would otherwise store the message again here. Offline
            // the sync fails after at most 10 s, and the bridge still reports the delete as done.
            var delete = await WhatsAppCommands.DeleteMessageForMeAsync(_client, cleanChatId, messageId, fromMe, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (!delete.IsSuccess)
            {
                _logger?.LogInformation("Delete for me of {MessageId} returned {Status}", messageId, delete.Status);
            }
            return delete.IsSuccess;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Delete for me failed for {MessageId}", messageId);
            return false;
        }
    }

    /// <summary>
    /// Connection diagnostics. These used to go to an unrotated file in %TEMP%; they now go through
    /// the app logger, which writes to the app's own folder with redaction (plan-01 §4, SEC-LOG-02).
    /// </summary>
    internal static void LogDiagnostic(string message)
    {
        try
        {
            _activeInstance?._logger?.LogInformation("Connection diagnostic: {Detail}", message);
        }
        catch { }
    }

    /// <summary>Receives bridge diagnostics, including Rust panics caught at the FFI edge.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnNativeLog(int level, IntPtr messagePtr)
    {
        try
        {
            if (messagePtr == IntPtr.Zero) return;
            var message = Marshal.PtrToStringUTF8(messagePtr);
            if (string.IsNullOrEmpty(message)) return;
            var logLevel = level is >= (int)LogLevel.Trace and <= (int)LogLevel.Critical ? (LogLevel)level : LogLevel.Information;
            _activeInstance?._logger?.Log(logLevel, "Bridge: {Detail}", message);
        }
        catch { }
    }

    protected virtual void OnConnectionStateChanged(ConnectionState state, string? errorMessage = null)
    {
        LogDiagnostic($"ConnectionStateChanged -> {state}" + (!string.IsNullOrEmpty(errorMessage) ? $": {errorMessage}" : ""));
        ConnectionStateChanged?.Invoke(this, new ConnectionStateChangedEventArgs(PlatformId, state, errorMessage));
    }

    private static MessageContentType ParseContentType(string? mediaType) => mediaType?.ToLowerInvariant() switch
    {
        "image" => MessageContentType.Image,
        "video" => MessageContentType.Video,
        "audio" => MessageContentType.Audio,
        "document" => MessageContentType.Document,
        "location" => MessageContentType.Location,
        "system_notice" => MessageContentType.SystemNotice,
        _ => MessageContentType.Text
    };

    private static string GetExtensionForMime(string? mimeType, MessageContentType? type = null, string? fileName = null)
    {
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var ext = Path.GetExtension(fileName);
            if (!string.IsNullOrEmpty(ext) && ext.Length >= 2 && ext.Length <= 7)
            {
                return ext.ToLowerInvariant();
            }
        }

        if (!string.IsNullOrEmpty(mimeType))
        {
            var cleanMime = mimeType.Split(';')[0].Trim().ToLowerInvariant();
            switch (cleanMime)
            {
                case "image/jpeg":
                case "image/jpg":
                    return ".jpg";
                case "image/png":
                    return ".png";
                case "image/webp":
                    return ".webp";
                case "image/gif":
                    return ".gif";
                case "video/mp4":
                    return ".mp4";
                case "video/3gpp":
                case "video/3gp":
                    return ".3gp";
                case "video/quicktime":
                    return ".mov";
                case "video/x-msvideo":
                    return ".avi";
                case "audio/ogg":
                case "audio/opus":
                    return ".ogg";
                case "audio/mp4":
                case "audio/m4a":
                case "audio/x-m4a":
                    return ".m4a";
                case "audio/mpeg":
                case "audio/mp3":
                    return ".mp3";
                case "application/pdf":
                    return ".pdf";
                case "application/vnd.openxmlformats-officedocument.wordprocessingml.document":
                    return ".docx";
                case "application/msword":
                    return ".doc";
                case "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet":
                    return ".xlsx";
                case "application/vnd.ms-excel":
                    return ".xls";
                case "application/vnd.openxmlformats-officedocument.presentationml.presentation":
                    return ".pptx";
                case "application/vnd.ms-powerpoint":
                    return ".ppt";
                case "application/zip":
                    return ".zip";
                case "text/plain":
                    return ".txt";
            }
        }

        if (type.HasValue)
        {
            switch (type.Value)
            {
                case MessageContentType.Image:
                    return ".jpg";
                case MessageContentType.Video:
                    return ".mp4";
                case MessageContentType.Audio:
                    return ".ogg";
                case MessageContentType.Document:
                    return ".pdf";
            }
        }

        return ".bin";
    }

    public async Task<MediaDownloadResult> DownloadMediaAsync(string chatId, string messageId, string? fileName = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain);

        if (IsTestingMode || chatId.StartsWith("sample_wa_"))
        {
            var testMsg = WhatsAppTestData.FindTestingMessage(messageId);
            var path = WhatsAppTestData.GetTestImagePath();
            if (testMsg?.Content != null)
            {
                testMsg.Content.LocalFilePath = path;
                testMsg.Content.IsDownloading = false;
            }
            return MediaDownloadResult.Success(path);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var mediaDir = Path.Combine(localAppData, "People", "Media");
        Directory.CreateDirectory(mediaDir);

        Message? existingMsg = null;
        if (_messageRepository != null)
        {
            try { existingMsg = await _messageRepository.GetByIdAsync(messageId); } catch { }
        }

        var mime = existingMsg?.Content?.MimeType;
        var msgType = existingMsg?.Content?.Type;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = existingMsg?.Content?.FileName;
        }

        var ext = GetExtensionForMime(mime, msgType, fileName);

        // Part 2e: once the HD copy of a photo or video arrived, the bridge downloads the HD file
        // for this ID. It gets its own name, so a standard copy downloaded earlier isn't taken for it.
        bool wantHd = msgType is MessageContentType.Image or MessageContentType.Video
            && (existingMsg?.Content?.IsHd == true || _hdMessageIds.ContainsKey(messageId));

        // Media\<messageId>\<sanitised name>: names chosen by the sender can't collide with or
        // overwrite another message's file (plan-01 §5, SEC-FILE-04, review item S8).
        var idSegment = People.Core.Helpers.ReceivedFilePolicy.SanitizePathSegment(messageId);
        var defaultName = msgType switch
        {
            MessageContentType.Image => $"IMG_{idSegment}{ext}",
            MessageContentType.Video => $"VID_{idSegment}{ext}",
            MessageContentType.Audio => $"AUD_{idSegment}{ext}",
            _ => $"DOC_{idSegment}{ext}"
        };
        var safeFileName = People.Core.Helpers.ReceivedFilePolicy.SanitizeFileName(fileName, defaultName);
        if (!string.IsNullOrWhiteSpace(fileName) && !Path.HasExtension(safeFileName))
        {
            safeFileName += ext;
        }
        if (wantHd)
        {
            safeFileName = HdFileName(safeFileName);
        }

        // Migration shim: files downloaded before this layout stay where the database says they are.
        var recordedPath = existingMsg?.Content?.LocalFilePath;
        if (wantHd && !string.IsNullOrEmpty(recordedPath) && !IsHdFileName(recordedPath))
        {
            recordedPath = null; // the standard copy: fetch the HD one
        }
        if (!string.IsNullOrEmpty(recordedPath) &&
            recordedPath.StartsWith(mediaDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(recordedPath) && new FileInfo(recordedPath).Length > 0)
        {
            People.Core.Helpers.MarkOfTheWeb.Apply(recordedPath);
            RememberDownloadedFile(chatId, messageId, recordedPath);
            return MediaDownloadResult.Success(recordedPath);
        }

        var messageDir = Path.Combine(mediaDir, idSegment);
        Directory.CreateDirectory(messageDir);
        var targetPath = Path.Combine(messageDir, safeFileName);
        if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
        {
            People.Core.Helpers.MarkOfTheWeb.Apply(targetPath);
            RememberDownloadedFile(chatId, messageId, targetPath);
            return MediaDownloadResult.Success(targetPath);
        }

        // Another try this session would end the same way: say so without asking the phone again
        // or fetching its copy again (UX-CHAT-34). A file on disk still wins, above.
        var known = _knownDownloadFailures.For(messageId);
        if (known != MediaDownloadFailure.None)
        {
            return MediaDownloadResult.Failed(known);
        }

        if (!HasClient || !IsClientReady)
        {
            _logger?.LogWarning("Cannot download media: WhatsApp client not ready.");
            return MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain);
        }

        // The bridge download isn't cancellable once started: it finishes the file, and the steps
        // after it (MOTW and the database path) must not be skipped for a file that ends up on
        // disk. Cancel only stops this caller waiting. Selecting Download again while it still
        // runs waits for the same download: before, a second one started beside it and wrote the
        // same file (2d retest 3, 2026-12-13).
        ct.ThrowIfCancellationRequested();
        Task<MediaDownloadResult> running;
        lock (_downloadsInFlight)
        {
            if (!_downloadsInFlight.TryGetValue(messageId, out running!))
            {
                var started = Task.Run(() => RunBridgeDownloadAsync(chatId, messageId, targetPath));
                running = started;
                _downloadsInFlight[messageId] = started;
                _ = started.ContinueWith(_ =>
                {
                    lock (_downloadsInFlight)
                    {
                        if (_downloadsInFlight.TryGetValue(messageId, out var current) && current == started)
                        {
                            _downloadsInFlight.Remove(messageId);
                        }
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        return await running.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Downloads that are running, by message ID; see <see cref="DownloadMediaAsync"/>.</summary>
    private readonly Dictionary<string, Task<MediaDownloadResult>> _downloadsInFlight = new(StringComparer.Ordinal);

    /// <summary>
    /// Files this session already knows can't be downloaded, by message ID (UX-CHAT-34): gone, or
    /// the phone's copy can't be opened. In memory only, so a restart tries again.
    /// </summary>
    private readonly People.Core.Helpers.KnownDownloadFailures _knownDownloadFailures = new();

    public MediaDownloadFailure KnownDownloadFailure(string messageId) => _knownDownloadFailures.For(messageId);

    private async Task<MediaDownloadResult> RunBridgeDownloadAsync(string chatId, string messageId, string targetPath)
    {
        try
        {
            var cleanChatId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
            var result = await WhatsAppCommands.DownloadMediaAsync(_client, cleanChatId, messageId, targetPath).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                _logger?.LogWarning("Media download for {MessageId} returned {Status}", messageId, result.Status);
                // Remembered before any caller hears of it, so selecting the file again at once
                // already gets the answer (UX-CHAT-34).
                var failed = MediaDownloadResult.Failed(DownloadFailureFor(result.Status));
                _knownDownloadFailures.Record(messageId, failed);
                return failed;
            }

            // SEC-FFI-02: the bridge must have written exactly the path it was given.
            var resultPath = result.Payload;
            if (!string.Equals(resultPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                _logger?.LogWarning("Media download for {MessageId} reported an unexpected path; ignoring it.", messageId);
                return MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain);
            }
            if (!File.Exists(resultPath))
            {
                return MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain);
            }

            // Every received file carries Mark-of-the-Web (plan-01 §1, SEC-FILE-01).
            if (!People.Core.Helpers.MarkOfTheWeb.Apply(resultPath))
            {
                _logger?.LogWarning("Could not mark downloaded media {MessageId} as coming from the Internet zone.", messageId);
            }

            RememberDownloadedFile(chatId, messageId, resultPath);

            // Update SQLite repository asynchronously
            if (_messageRepository != null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var msg = await _messageRepository.GetByIdAsync(messageId);
                        if (msg != null)
                        {
                            msg.Content.LocalFilePath = resultPath;
                            msg.Content.MediaUrl = resultPath;
                            await _messageRepository.SaveAsync(msg);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "Failed to update downloaded media path in SQLite for {MessageId}", messageId);
                    }
                });
            }

            return MediaDownloadResult.Success(resultPath);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "DownloadMediaAsync failed for {MessageId}", messageId);
            return MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain);
        }
    }

    /// <summary>
    /// Puts a downloaded file's path on the RAM copy of its message. Reopening the chat reads that
    /// copy, and without the path the bubble showed the download button again until selected
    /// (2d retest 1, 2026-12-12; the database already had it).
    /// </summary>
    private void RememberDownloadedFile(string chatId, string messageId, string path)
    {
        if (!_memoryMessageCache.TryGetValue(CanonicalizeCacheKey(chatId), out var list)) return;
        lock (list)
        {
            var cached = list.FirstOrDefault(m => m.Id == messageId);
            if (cached?.Content != null && !cached.IsRevoked)
            {
                cached.Content.LocalFilePath = path;
                cached.Content.MediaUrl = path;
            }
        }
    }

    /// <summary>
    /// What the app says after a failed download (UX-CHAT-34): "not found" (WhatsApp and the
    /// phone no longer have the file, or the bridge has no download details for it) means
    /// another try can't work; a timeout means the phone didn't answer the request to send the
    /// file again; "remote" means the copy the phone sent can't be opened (2d retest 4).
    /// Everything else just brings the download button back.
    /// </summary>
    internal static MediaDownloadFailure DownloadFailureFor(BridgeStatus status) => status switch
    {
        BridgeStatus.NotFound => MediaDownloadFailure.Unavailable,
        BridgeStatus.Timeout => MediaDownloadFailure.PhoneDidNotAnswer,
        BridgeStatus.Remote => MediaDownloadFailure.CopyCantBeOpened,
        _ => MediaDownloadFailure.TryAgain,
    };

    private static void OnNativePictureUpdatedCore(string rawChatId, string? url)
    {
        if (_activeInstance == null) return;

        var instance = _activeInstance;
        var canonKey = instance.CanonicalizeCacheKey(rawChatId);
        _ = Task.Run(async () =>
        {
            try
            {
                string? finalUrl = url;
                if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    finalUrl = await instance.EnsureLocalAvatarAsync(canonKey, url, CancellationToken.None) ?? url;
                }
                else if (string.IsNullOrWhiteSpace(url))
                {
                    instance.InvalidateLocalAvatar(canonKey);
                    finalUrl = null;
                }
                await instance.UpdateChatPictureInRepoAsync(canonKey, finalUrl);
                instance.ChatPictureUpdated?.Invoke(instance, (canonKey, finalUrl));
            }
            catch { }
        });
    }

    private string CanonicalizeCacheKey(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return string.Empty;
        var clean = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
        if (HasClient && !IsTestingMode)
        {
            try
            {
                var ptr = WhatsAppNative.wa_canonicalize_chat_id(clean);
                if (ptr != IntPtr.Zero)
                {
                    try
                    {
                        var canon = Marshal.PtrToStringUTF8(ptr);
                        if (!string.IsNullOrWhiteSpace(canon))
                            return canon;
                    }
                    finally
                    {
                        WhatsAppNative.wa_free_string(ptr);
                    }
                }
            }
            catch { }
        }
        var atIdx = clean.IndexOf('@');
        var colonIdx = clean.IndexOf(':');
        if (colonIdx > 0 && (atIdx < 0 || colonIdx < atIdx))
        {
            clean = atIdx >= 0 ? string.Concat(clean.AsSpan(0, colonIdx), clean.AsSpan(atIdx)) : clean[..colonIdx];
        }
        return clean;
    }

    /// <summary>The name an HD download is saved under: <c>IMG_x.jpg</c> becomes <c>IMG_x_HD.jpg</c>.</summary>
    internal static string HdFileName(string fileName)
        => IsHdFileName(fileName)
            ? fileName
            : Path.GetFileNameWithoutExtension(fileName) + "_HD" + Path.GetExtension(fileName);

    internal static bool IsHdFileName(string path)
        => Path.GetFileNameWithoutExtension(path).EndsWith("_HD", StringComparison.OrdinalIgnoreCase);

    private static MessageContent CloneContent(MessageContent? src)
    {
        if (src == null) return new MessageContent();
        return new MessageContent
        {
            Type = src.Type,
            Text = src.Text,
            MediaUrl = src.MediaUrl,
            MimeType = src.MimeType,
            ThumbnailData = src.ThumbnailData != null ? (byte[])src.ThumbnailData.Clone() : null,
            QuotedMessageId = src.QuotedMessageId,
            QuotedParticipant = src.QuotedParticipant,
            QuotedText = src.QuotedText,
            QuotedSender = src.QuotedSender,
            FileName = src.FileName,
            FileSize = src.FileSize,
            ThumbnailUrl = src.ThumbnailUrl,
            LocalFilePath = src.LocalFilePath,
            Caption = src.Caption,
            DurationSeconds = src.DurationSeconds,
            MediaWidth = src.MediaWidth,
            MediaHeight = src.MediaHeight,
            IsHd = src.IsHd,
            IsRevoked = src.IsRevoked,
            IsDownloading = src.IsDownloading,
            DownloadProgress = src.DownloadProgress
        };
    }

    private static Message CloneMessage(Message src)
    {
        return new Message
        {
            Id = src.Id,
            ChatId = src.ChatId,
            PlatformId = src.PlatformId,
            SenderId = src.SenderId,
            SenderName = src.SenderName,
            SenderPhoneNumber = src.SenderPhoneNumber,
            SenderPictureUrl = src.SenderPictureUrl,
            IsOutgoing = src.IsOutgoing,
            Timestamp = src.Timestamp,
            Status = src.Status,
            IsEdited = src.IsEdited,
            IsRevoked = src.IsRevoked,
            QuotedText = src.QuotedText,
            QuotedSender = src.QuotedSender,
            QuotedSenderPhoneNumber = src.QuotedSenderPhoneNumber,
            QuotedMessageId = src.QuotedMessageId,
            QuotedParticipant = src.QuotedParticipant,
            Content = CloneContent(src.Content),
            Reactions = src.Reactions?.Select(r => new MessageReaction
            {
                Emoji = r.Emoji,
                SenderId = r.SenderId,
                SenderName = r.SenderName,
                IsFromMe = r.IsFromMe,
                Timestamp = r.Timestamp
            }).ToList() ?? new List<MessageReaction>()
        };
    }

    /// <summary>For tests: queues a message for the save loop, as a message event does.</summary>
    internal bool QueueForSave(Message message) => _messageSaveChannel.Writer.TryWrite(message);

    private async Task RunMessagePersistenceLoopAsync(CancellationToken ct)
    {
        var reader = _messageSaveChannel.Reader;
        var batch = new List<Message>(64);
        try
        {
            while (await reader.WaitToReadAsync(ct))
            {
                batch.Clear();
                while (batch.Count < 64 && reader.TryRead(out var item))
                {
                    batch.Add(item);
                }
                if (batch.Count > 0 && _messageRepository != null)
                {
                    try
                    {
                        await _messageRepository.SaveManyAsync(batch);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Batched SQLite SaveManyAsync failed for {Count} messages", batch.Count);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private static string SanitizeAvatarFilePrefix(string canonicalChatId)
    {
        var clean = canonicalChatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase)
            ? canonicalChatId[3..]
            : canonicalChatId;
        var sb = new System.Text.StringBuilder(clean.Length);
        foreach (char ch in clean)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' ? ch : '_');
        }
        return sb.ToString();
    }

    private static string ComputeUrlHash8(string url)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(bytes.AsSpan(0, 4)).ToLowerInvariant();
    }

    private string? TryFindExistingLocalAvatar(string chatId, string? expectedRemoteUrl = null)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return null;
        if (!string.IsNullOrWhiteSpace(expectedRemoteUrl) && !expectedRemoteUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(expectedRemoteUrl))
            {
                return expectedRemoteUrl;
            }
        }

        var key = CanonicalizeCacheKey(chatId);
        if (string.IsNullOrEmpty(key)) return null;

        if (_localAvatarPathCache.TryGetValue(key, out var cachedPath) &&
            !string.IsNullOrEmpty(cachedPath) &&
            File.Exists(cachedPath))
        {
            if (string.IsNullOrWhiteSpace(expectedRemoteUrl) || !expectedRemoteUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return cachedPath;
            }
            var expectedSuffix = "__" + ComputeUrlHash8(expectedRemoteUrl) + ".jpg";
            if (cachedPath.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return cachedPath;
            }
        }

        try
        {
            if (!Directory.Exists(_avatarCacheDir)) return null;
            var prefix = SanitizeAvatarFilePrefix(key);
            if (!string.IsNullOrWhiteSpace(expectedRemoteUrl) && expectedRemoteUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var exact = Path.Combine(_avatarCacheDir, $"{prefix}__{ComputeUrlHash8(expectedRemoteUrl)}.jpg");
                if (File.Exists(exact) && new FileInfo(exact).Length > 0)
                {
                    _localAvatarPathCache[key] = exact;
                    return exact;
                }
                return null;
            }

            foreach (var file in Directory.EnumerateFiles(_avatarCacheDir, $"{prefix}__*.jpg"))
            {
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > 0)
                {
                    _localAvatarPathCache[key] = file;
                    return file;
                }
            }
        }
        catch { }

        return null;
    }

    private void InvalidateLocalAvatar(string chatId)
    {
        var key = CanonicalizeCacheKey(chatId);
        if (string.IsNullOrEmpty(key)) return;
        _localAvatarPathCache.TryRemove(key, out _);
        try
        {
            if (Directory.Exists(_avatarCacheDir))
            {
                var prefix = SanitizeAvatarFilePrefix(key);
                foreach (var file in Directory.EnumerateFiles(_avatarCacheDir, $"{prefix}__*.jpg"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    private Task<string?> EnsureLocalAvatarAsync(string chatId, string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return Task.FromResult<string?>(null);
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<string?>(File.Exists(url) ? url : null);
        }

        var key = CanonicalizeCacheKey(chatId);
        var existing = TryFindExistingLocalAvatar(key, url);
        if (!string.IsNullOrEmpty(existing))
        {
            return Task.FromResult<string?>(existing);
        }

        var dedupKey = $"{key}|{url}";
        var task = _inflightAvatarDownloads.GetOrAdd(dedupKey, _ => DownloadAvatarInternalAsync(key, url));
        return ct.CanBeCanceled ? task.WaitAsync(ct) : task;
    }

    private async Task<string?> DownloadAvatarInternalAsync(string canonicalChatId, string url)
    {
        var dedupKey = $"{canonicalChatId}|{url}";
        try
        {
            Directory.CreateDirectory(_avatarCacheDir);
            var prefix = SanitizeAvatarFilePrefix(canonicalChatId);
            var hash = ComputeUrlHash8(url);
            var targetPath = Path.Combine(_avatarCacheDir, $"{prefix}__{hash}.jpg");
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            {
                _localAvatarPathCache[canonicalChatId] = targetPath;
                return targetPath;
            }

            using var resp = await _avatarHttpClient.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            var tmpPath = targetPath + $".tmp.{Guid.NewGuid():N}";
            await File.WriteAllBytesAsync(tmpPath, bytes).ConfigureAwait(false);
            File.Move(tmpPath, targetPath, overwrite: true);

            _localAvatarPathCache[canonicalChatId] = targetPath;

            var dir = _avatarCacheDir;
            var keepPath = targetPath;
            var filePattern = $"{prefix}__*.jpg";
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2000).ConfigureAwait(false);
                    foreach (var oldFile in Directory.EnumerateFiles(dir, filePattern))
                    {
                        if (!string.Equals(oldFile, keepPath, StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(oldFile); } catch { }
                        }
                    }
                }
                catch { }
            });

            return targetPath;
        }
        catch
        {
            return null;
        }
        finally
        {
            _inflightAvatarDownloads.TryRemove(dedupKey, out _);
        }
    }

    private async Task UpdateChatPictureInRepoAsync(string chatId, string? pictureUrl)
    {
        if (_chatRepository == null || string.IsNullOrWhiteSpace(chatId)) return;
        try
        {
            var chat = await _chatRepository.GetByIdAsync(chatId)
                ?? await _chatRepository.GetByIdAsync("wa_" + chatId);
            if (chat != null && !string.Equals(chat.PictureUrl, pictureUrl, StringComparison.Ordinal))
            {
                chat.PictureUrl = pictureUrl;
                await _chatRepository.SaveAsync(chat);
            }
        }
        catch { }
    }

    public async Task RefreshMissingProfilePicturesAsync(IReadOnlyList<Chat> chats, CancellationToken ct = default)
    {
        if (IsTestingMode || !HasClient || chats.Count == 0 || !HasInternetAccess())
        {
            return;
        }
        if (!IsClientReady || ConnectionState != ConnectionState.Connected)
        {
            return;
        }

        if (!await _avatarBatchGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            var toSave = new List<Chat>();

            // 1. Download any existing remote CDN URLs already known on chat objects into local disk cache first
            var cdnOnly = chats
                .Where(c => !string.IsNullOrWhiteSpace(c.PictureUrl)
                    && c.PictureUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrEmpty(TryFindExistingLocalAvatar(c.Id, c.PictureUrl)))
                .OrderByDescending(c => c.LastMessageTime)
                .Take(80)
                .ToList();

            if (cdnOnly.Count > 0)
            {
                using var cdnSem = new SemaphoreSlim(4, 4);
                var cdnTasks = cdnOnly.Select(async chat =>
                {
                    await cdnSem.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var url = chat.PictureUrl;
                        if (string.IsNullOrEmpty(url)) return;
                        var local = await EnsureLocalAvatarAsync(chat.Id, url, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(local))
                        {
                            lock (toSave)
                            {
                                chat.PictureUrl = local;
                                toSave.Add(chat);
                            }
                            ChatPictureUpdated?.Invoke(this, (CanonicalizeCacheKey(chat.Id), local));
                        }
                    }
                    finally
                    {
                        cdnSem.Release();
                    }
                });
                await Task.WhenAll(cdnTasks).ConfigureAwait(false);
            }

            // 2. Batch-query WhatsApp for ALL groups missing valid local avatars (single IQ per 50 groups!)
            var missingGroups = chats
                .Where(c => c.IsGroup
                    && string.IsNullOrEmpty(TryFindExistingLocalAvatar(c.Id, c.PictureUrl))
                    && (!_lastAvatarAttempt.TryGetValue(CanonicalizeCacheKey(c.Id), out var lastTs) || (now - lastTs).TotalSeconds >= 120))
                .ToList();

            if (missingGroups.Count > 0 && IsClientReady && !ct.IsCancellationRequested)
            {
                // The bridge accepts up to 1000 JIDs per call (SEC-FFI-06); the rest are picked up
                // by the next pass, since only the requested ones get an attempt timestamp.
                const int MaxGroupsPerLookup = 1000;
                var reqIds = new List<string>(Math.Min(missingGroups.Count, MaxGroupsPerLookup));
                foreach (var g in missingGroups.Take(MaxGroupsPerLookup))
                {
                    var key = CanonicalizeCacheKey(g.Id);
                    _lastAvatarAttempt[key] = now;
                    reqIds.Add(key);
                }

                var reqJson = JsonSerializer.Serialize(reqIds, WhatsAppBridgeJsonContext.Default.ListString);
                var lookup = await WhatsAppCommands.GetGroupProfilePicturesAsync(_client, reqJson, ct).ConfigureAwait(false);
                var respJson = lookup.IsSuccess ? lookup.Payload : null;

                if (!string.IsNullOrWhiteSpace(respJson))
                {
                    var groupHits = JsonSerializer.Deserialize(respJson, WhatsAppBridgeJsonContext.Default.ListNativePictureItemDto);

                    if (groupHits != null && groupHits.Count > 0)
                    {
                        var groupLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var hit in groupHits)
                        {
                            if (!string.IsNullOrWhiteSpace(hit.ChatId) && !string.IsNullOrWhiteSpace(hit.Url))
                            {
                                groupLookup[CanonicalizeCacheKey(hit.ChatId)] = hit.Url;
                            }
                        }

                        using var dlSem = new SemaphoreSlim(4, 4);
                        var dlTasks = missingGroups.Select(async gChat =>
                        {
                            var gk = CanonicalizeCacheKey(gChat.Id);
                            if (!groupLookup.TryGetValue(gk, out var remoteUrl)) return;
                            await dlSem.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                var finalPic = await EnsureLocalAvatarAsync(gk, remoteUrl, ct).ConfigureAwait(false) ?? remoteUrl;
                                lock (toSave)
                                {
                                    gChat.PictureUrl = finalPic;
                                    toSave.Add(gChat);
                                }
                                ChatPictureUpdated?.Invoke(this, (gk, finalPic));
                            }
                            finally
                            {
                                dlSem.Release();
                            }
                        });
                        await Task.WhenAll(dlTasks).ConfigureAwait(false);
                    }
                }
            }

            // 3. Throttled background trickle for remaining chats/groups missing avatars (most recent first)
            var missingContacts = chats
                .Where(c => string.IsNullOrEmpty(TryFindExistingLocalAvatar(c.Id, c.PictureUrl))
                    && (!_lastAvatarAttempt.TryGetValue(CanonicalizeCacheKey(c.Id), out var lastTs) || (now - lastTs).TotalSeconds >= 180))
                .OrderByDescending(c => c.LastMessageTime)
                .Take(80)
                .ToList();

            if (missingContacts.Count > 0 && IsClientReady && ConnectionState == ConnectionState.Connected)
            {
                using var contactSem = new SemaphoreSlim(2, 2);
                var contactTasks = new List<Task>();
                foreach (var chat in missingContacts)
                {
                    if (ct.IsCancellationRequested || !IsClientReady || ConnectionState != ConnectionState.Connected)
                    {
                        break;
                    }
                    var ck = CanonicalizeCacheKey(chat.Id);
                    _lastAvatarAttempt[ck] = now;
                    await contactSem.WaitAsync(ct).ConfigureAwait(false);
                    contactTasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            var pic = await GetProfilePictureUrlAsync(ck, ct).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(pic))
                            {
                                lock (toSave)
                                {
                                    chat.PictureUrl = pic;
                                    toSave.Add(chat);
                                }
                            }
                            await Task.Delay(180, ct).ConfigureAwait(false);
                        }
                        catch { }
                        finally
                        {
                            contactSem.Release();
                        }
                    }, ct));
                }
                await Task.WhenAll(contactTasks).ConfigureAwait(false);
            }

            if (_chatRepository != null && toSave.Count > 0)
            {
                var distinct = toSave.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
                try
                {
                    await _chatRepository.SaveManyAsync(distinct).ConfigureAwait(false);
                }
                catch { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "RefreshMissingProfilePicturesAsync failed.");
        }
        finally
        {
            _avatarBatchGate.Release();
        }
    }

    public void Dispose()
    {
        StopTimersAndNetworkEvents();
        try { _providerLifetimeCts.Cancel(); } catch { }
        _messageSaveChannel.Writer.TryComplete();
        _messageDeleteChannel.Writer.TryComplete();
        _avatarBatchGate.Dispose();
        _providerLifetimeCts.Dispose();
        _ = DisconnectAsync();
    }
}
