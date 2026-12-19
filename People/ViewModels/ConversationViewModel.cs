using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using People.Core.Helpers;
using People.Core.Interfaces;
using People.Core.Interfaces.Repositories;
using People.Core.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace People.ViewModels;

public partial class ConversationViewModel : ViewModelBase
{
    private readonly IMessagingProvider _provider;
    private readonly IDispatcherService _dispatcherService;
    private readonly ISettingsService? _settingsService;

    [ObservableProperty]
    public partial bool IsDoodleWallpaperVisible { get; set; }

    public void UpdateDoodleWallpaperVisibility()
    {
        var enabled = _settingsService?.GetValue<bool>("WhatsAppDoodleWallpaper", true) ?? true;
        var isWhatsApp = CurrentChat != null && CurrentChat.PlatformId == "WhatsApp";
        IsDoodleWallpaperVisible = isWhatsApp && enabled;
    }

    [ObservableProperty]
    public partial Chat? CurrentChat { get; set; }

    [ObservableProperty]
    public partial string MessageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ObservableCollection<Message> Messages { get; set; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingOlder { get; set; }

    public bool IsNotLoadingOlder => !IsLoadingOlder;

    partial void OnIsLoadingOlderChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotLoadingOlder));
    }

    [ObservableProperty]
    public partial string CurrentChatDateString { get; set; } = "Today";

    [ObservableProperty]
    public partial string HeaderTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double MaxBubbleWidth { get; set; } = 480;

    [ObservableProperty]
    public partial double MaxMediaWidth { get; set; } = 320;

    [ObservableProperty]
    public partial string? HeaderSubtitle { get; set; }

    [ObservableProperty]
    public partial Message? ReplyingToMessage { get; set; }

    public bool IsReplying => ReplyingToMessage != null;

    public string ReplySenderName => ReplyingToMessage?.IsOutgoing == true
        ? "You"
        : (!string.IsNullOrWhiteSpace(ReplyingToMessage?.SenderName) ? ReplyingToMessage.SenderName : "Contact");

    public string ReplyPreviewText
    {
        get
        {
            if (ReplyingToMessage == null) return string.Empty;
            if (!string.IsNullOrWhiteSpace(ReplyingToMessage.Content?.DisplayCaptionOrText))
                return ReplyingToMessage.Content.DisplayCaptionOrText;
            if (!string.IsNullOrWhiteSpace(ReplyingToMessage.Content?.Text))
                return ReplyingToMessage.Content.Text;
            if (ReplyingToMessage.Content?.IsImage == true)
                return "Photo";
            if (ReplyingToMessage.Content?.IsVideo == true)
                return "Video";
            if (ReplyingToMessage.Content?.IsAudio == true)
                return "Audio";
            if (ReplyingToMessage.Content?.IsDocument == true)
                return ReplyingToMessage.Content.DisplayName ?? "Document";
            return "Message";
        }
    }

    partial void OnReplyingToMessageChanged(Message? value)
    {
        OnPropertyChanged(nameof(IsReplying));
        OnPropertyChanged(nameof(ReplySenderName));
        OnPropertyChanged(nameof(ReplyPreviewText));
    }

    [RelayCommand]
    public void CancelReply()
    {
        ReplyingToMessage = null;
    }

    public void SetReplyingTo(Message? msg)
    {
        ReplyingToMessage = msg;
    }

    public bool HasMoreOlderMessages { get; set; } = true;

    public event EventHandler? InitialMessagesLoaded;

    /// <summary>
    /// Raised with the local path when the user tries to open a received file whose type
    /// can run code (SEC-FILE-03). The view explains why and offers "Show in folder" only.
    /// </summary>
    public event EventHandler<string>? DangerousFileBlocked;

    /// <summary>
    /// Save as or Open failed after the user asked for it (UI/UX audit A3, A4; UX-CHAT-29,
    /// UX-CTRL-08). The page shows a one-button dialog with the cause.
    /// </summary>
    public event EventHandler<FileActionFailedEventArgs>? FileActionFailed;

    private readonly ILogger<ConversationViewModel> _logger;
    // Messages the user deleted for themselves, here or on another device. An event or a page
    // already on its way for one of them must not put its bubble back.
    private readonly People.Core.Helpers.DeletedMessages _deletedMessages;

    public ConversationViewModel(
        IMessagingProvider provider,
        IDispatcherService dispatcherService,
        ILogger<ConversationViewModel> logger,
        People.Core.Helpers.DeletedMessages deletedMessages)
    {
        _deletedMessages = deletedMessages;
        _provider = provider;
        _dispatcherService = dispatcherService;
        _logger = logger;
        _settingsService = App.Current.Services.GetService<ISettingsService>();
        if (_settingsService != null)
        {
            _settingsService.SettingChanged += (s, key) =>
            {
                if (key == "WhatsAppDoodleWallpaper")
                {
                    _dispatcherService.Enqueue(UpdateDoodleWallpaperVisibility);
                }
            };
        }
        _provider.MessageReceived += OnMessageReceived;
        _provider.ChatUpdated += OnChatUpdated;
        if (_provider is IWhatsAppProvider waProvider)
        {
            waProvider.MediaDownloadProgress += OnMediaDownloadProgress;
            waProvider.MediaUploadProgressChanged += OnMediaUploadProgressChanged;
            waProvider.HistoryMessagesUpdated += OnHistoryMessagesUpdated;
            waProvider.ChatPictureUpdated += OnChatPictureUpdated;
            waProvider.MessageDeleted += OnMessageDeleted;
        }
        Messages.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null && CurrentChat != null)
            {
                bool isGroup = CurrentChat.IsGroup;
                foreach (Message m in args.NewItems)
                {
                    m.IsGroupChat = isGroup;
                    ShowUploadOf(m);
                }
            }
        };
    }

    public void NotifyBubbleLayoutChanged()
    {
        foreach (var m in Messages)
        {
            m.NotifyBubbleLayoutChanged();
        }
    }

    public void RefreshAfterContactsRebuilt()
    {
        _groupParticipantCache.Clear();
        if (CurrentChat?.IsGroup == true)
        {
            EnrichGroupParticipantMetadata();
        }
        UpdateHeaderDetails();
    }

    private void OnChatPictureUpdated(object? sender, (string ChatId, string? PictureUrl) e)
    {
        if (string.IsNullOrWhiteSpace(e.ChatId)) return;
        _dispatcherService.Enqueue(() =>
        {
            var current = CurrentChat;
            if (current != null && ChatIdsMatch(current.Id, e.ChatId))
            {
                if (!string.Equals(current.PictureUrl, e.PictureUrl, StringComparison.Ordinal))
                {
                    current.PictureUrl = e.PictureUrl;
                    OnPropertyChanged(nameof(CurrentChat));
                }
            }

            if (current?.IsGroup == true && !string.IsNullOrWhiteSpace(e.PictureUrl))
            {
                var picKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(e.ChatId);
                if (!string.IsNullOrEmpty(picKey) && _groupParticipantCache.TryGetValue(picKey, out var cachedMeta))
                {
                    _groupParticipantCache[picKey] = cachedMeta with { CachedPicture = e.PictureUrl };
                }

                foreach (var msg in Messages)
                {
                    if (!msg.IsOutgoing && !string.IsNullOrEmpty(msg.SenderId) && ChatIdsMatch(msg.SenderId, e.ChatId))
                    {
                        msg.SenderPictureUrl = e.PictureUrl;
                    }
                }
            }
        });
    }

    private CancellationTokenSource? _historyRefreshDebounceCts;

    private void OnHistoryMessagesUpdated(object? sender, string chatId)
    {
        var current = CurrentChat;
        if (current == null || !ChatIdsMatch(current.Id, chatId)) return;

        var newCts = new CancellationTokenSource();
        var oldCts = Interlocked.Exchange(ref _historyRefreshDebounceCts, newCts);
        try
        {
            oldCts?.Cancel();
            oldCts?.Dispose();
        }
        catch { }

        var token = newCts.Token;
        var targetChatId = current.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await RefreshMessagesAfterHistoryChunkAsync(targetChatId).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    private void OnMediaDownloadProgress(object? sender, (string MessageId, long BytesReceived, long TotalBytes) e)
    {
        _dispatcherService.Enqueue(() =>
        {
            var msg = Messages.FirstOrDefault(m => m.Id == e.MessageId);
            if (msg?.Content != null && msg.Content.IsDownloading)
            {
                double pct = e.TotalBytes > 0 ? (double)e.BytesReceived / e.TotalBytes * 100.0 : 0.0;
                msg.Content.DownloadProgress = Math.Min(100.0, Math.Max(0.0, pct));
            }
        });
    }

    /// <summary>
    /// The provider owns each upload's state (plan-02 stage 2b); the open chat copies it onto the
    /// bubble, whose ring and Cancel show it (UX-CHAT-32).
    /// </summary>
    private void OnMediaUploadProgressChanged(object? sender, MediaUploadProgress e)
    {
        _dispatcherService.Enqueue(() =>
        {
            var msg = Messages.FirstOrDefault(m => m.Id == e.MessageId);
            msg?.Content?.ApplyUpload(e);
        });
    }

    /// <summary>A bubble that appears mid-upload (opening the chat, a refresh) shows where it is.</summary>
    private void ShowUploadOf(Message m)
    {
        if (!m.IsOutgoing || m.Content == null || m.Content.Type == MessageContentType.Text) return;
        if (_provider is not IWhatsAppProvider waProvider) return;
        var upload = waProvider.GetMediaUploadProgress(m.Id);
        if (upload.State != MediaUploadState.None || m.Content.UploadState != MediaUploadState.None)
        {
            m.Content.ApplyUpload(upload);
        }
    }

    /// <summary>
    /// Stops sending a media message whose upload hasn't finished (UX-CHAT-32). It then shows "Not
    /// sent" with Retry; after the server has the file it is too late and the message goes.
    /// </summary>
    [RelayCommand]
    private async Task CancelUploadAsync(Message? message)
    {
        if (message?.Content is not { IsUploading: true } || _provider is not IWhatsAppProvider waProvider) return;
        try
        {
            await waProvider.CancelMediaUploadAsync(message.Id);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Cancelling the upload of message {Id} failed", message.Id);
        }
    }

    public event EventHandler<Message>? OlderMessagesLoaded;
    private CancellationTokenSource? _loadChatCts;
    private static readonly SemaphoreSlim _thumbSemaphore = new(1, 1);
    private static readonly SemaphoreSlim _groupAvatarSemaphore = new(3, 3);
    private readonly HashSet<string> _requestedGroupAvatarKeys = new(StringComparer.OrdinalIgnoreCase);
    private sealed record ParticipantMetadata(string? DisplayName, string? PhoneNumber, string? CachedPicture, bool IsNameResolved);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ParticipantMetadata> _groupParticipantCache = new(StringComparer.OrdinalIgnoreCase);
    private int _headerResolveGeneration;

    partial void OnCurrentChatChanged(Chat? value)
    {
        if (value == null)
        {
            _groupParticipantCache.Clear();
        }
    }

    public void CancelLoading()
    {
        _loadChatCts?.Cancel();
        _loadChatCts?.Dispose();
        _loadChatCts = null;

        var oldHist = Interlocked.Exchange(ref _historyRefreshDebounceCts, null);
        try
        {
            oldHist?.Cancel();
            oldHist?.Dispose();
        }
        catch { }
    }

    public void LoadChat(Chat chat)
    {
        // Chat open timing (plan-09 A1): ends when ConversationPage has scrolled to the first messages.
        People.Core.Diagnostics.PerfLog.BeginChatOpen();
        CancelLoading();
        _loadChatCts = new CancellationTokenSource();
        var token = _loadChatCts.Token;

        _requestedGroupAvatarKeys.Clear();
        Interlocked.Increment(ref _headerResolveGeneration);
        CurrentChat = chat;
        ReplyingToMessage = null;
        UpdateDoodleWallpaperVisibility();
        
        // Immediate UI header title - 0ms delay, no P/Invoke blocking
        HeaderTitle = CurrentChat.Title ?? string.Empty;
        HeaderSubtitle = null;

        // --- INSTANT CACHE FAST PATH (In-memory RAM cache only - 0ms UI Thread Execution) ---
        IReadOnlyList<Message>? syncMemoryCached = null;
        if (_provider is IWhatsAppProvider waFastProvider)
        {
            try
            {
                syncMemoryCached = waFastProvider.GetMemoryCachedMessages(chat.Id, 30);
            }
            catch { }
        }

        int unreadCount = chat.UnreadCount;
        bool initialLoadedFired = false;

        if (syncMemoryCached != null && syncMemoryCached.Count > 0)
        {
            // Instantly populate messages from memory cache - ZERO DELAY, NO SPINNER!
            IsLoading = true;
            Messages.Clear();
            foreach (var m in syncMemoryCached)
            {
                Messages.Add(m);
            }

            if (unreadCount > 0 && Messages.Count > 0)
            {
                int unreadIndex = Math.Max(0, Messages.Count - unreadCount);
                Messages[unreadIndex].ShowUnreadSeparator = true;
                Messages[unreadIndex].UnreadSeparatorText = $"{unreadCount} unread message" + (unreadCount > 1 ? "s" : "");
            }
            RecalculateDateSeparators();
            UpdateChatDateString();
            UpdateSenderPushName();
            IsLoading = false;
            initialLoadedFired = true;
            People.Core.Diagnostics.PerfLog.ChatOpenSource("memory", Messages.Count);
            InitialMessagesLoaded?.Invoke(this, EventArgs.Empty);
        }
        else if (chat.LastMessage != null)
        {
            // Fast preview using existing LastMessage from chat list item
            IsLoading = true;
            Messages.Clear();
            Messages.Add(new Message
            {
                Id = chat.LastMessage.Id,
                ChatId = chat.LastMessage.ChatId,
                PlatformId = chat.LastMessage.PlatformId,
                SenderId = chat.LastMessage.SenderId,
                SenderName = chat.LastMessage.SenderName,
                SenderPhoneNumber = chat.LastMessage.SenderPhoneNumber,
                SenderPictureUrl = chat.LastMessage.SenderPictureUrl,
                IsOutgoing = chat.LastMessage.IsOutgoing,
                Timestamp = chat.LastMessage.Timestamp,
                Status = chat.LastMessage.Status,
                IsEdited = chat.LastMessage.IsEdited,
                IsRevoked = chat.LastMessage.IsRevoked,
                QuotedText = chat.LastMessage.QuotedText,
                QuotedSender = chat.LastMessage.QuotedSender,
                QuotedSenderPhoneNumber = chat.LastMessage.QuotedSenderPhoneNumber,
                QuotedMessageId = chat.LastMessage.QuotedMessageId,
                QuotedParticipant = chat.LastMessage.QuotedParticipant,
                Content = chat.LastMessage.Content,
                Reactions = chat.LastMessage.Reactions?.ToList() ?? new List<MessageReaction>()
            });
            RecalculateDateSeparators();
            UpdateChatDateString();
            UpdateSenderPushName();
            IsLoading = false;
        }
        else
        {
            Messages.Clear();
            IsLoading = true;
        }

        if (unreadCount > 0)
        {
            chat.UnreadCount = 0;
            App.Current.Services.GetService<ChatListViewModel>()?.UpdateTrayUnreadBadge();
            var chatRepo = App.Current.Services.GetService<IChatRepository>();
            if (chatRepo != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await chatRepo.SaveAsync(chat); } catch { }
                });
            }
        }

        App.Current.Services.GetService<INotificationService>()?.ClearChatNotifications(chat.Id);

        if (_provider is IWhatsAppProvider waMarkProvider)
        {
            _ = Task.Run(() => waMarkProvider.MarkChatAsReadAsync(chat.Id));
        }

        HasMoreOlderMessages = true;
        UpdateChatDateString();

        _ = Task.Run(async () =>
        {
            if (token.IsCancellationRequested) return;

            // Run presence, header name resolution, and profile picture fetch concurrently so messages never wait on network/avatar
            _ = Task.Run(async () =>
            {
                try
                {
                    if (_provider is IWhatsAppProvider waSubProvider && !chat.IsGroup)
                    {
                        try { waSubProvider.SubscribePresence(chat.Id); } catch { }
                    }

                    if (!initialLoadedFired && chat.LastMessage == null)
                    {
                        ResolveHeaderDetailsInBackground(chat, token);
                    }

                    bool shouldFetchPic = string.IsNullOrEmpty(chat.PictureUrl)
                        || chat.PictureUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);

                    if (shouldFetchPic && _provider is IWhatsAppProvider waProvider && !token.IsCancellationRequested)
                    {
                        try
                        {
                            var picUrl = await waProvider.GetProfilePictureUrlAsync(chat.Id, token);
                            if (!string.IsNullOrEmpty(picUrl) && !string.Equals(chat.PictureUrl, picUrl, StringComparison.Ordinal))
                            {
                                _dispatcherService.Enqueue(() =>
                                {
                                    chat.PictureUrl = picUrl;
                                    if (!token.IsCancellationRequested && CurrentChat?.Id == chat.Id)
                                    {
                                        OnPropertyChanged(nameof(CurrentChat));
                                    }
                                });
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }, token);

            // Fast path 2: Load cached messages from SQLite immediately if in-memory cache was empty
            if (syncMemoryCached == null || syncMemoryCached.Count == 0)
            {
                var messageRepo = App.Current.Services.GetService<IMessageRepository>();
                if (messageRepo != null)
                {
                    try
                    {
                        var dbCached = await messageRepo.GetByChatIdAsync(chat.Id, 0, 30);
                        if (dbCached != null && dbCached.Count > 0)
                        {
                            var orderedDb = dbCached.OrderBy(m => m.Timestamp).ToList();
                            if (chat.IsGroup && _provider is IWhatsAppProvider waDbProvider)
                            {
                                ApplyGroupParticipantMetadata(orderedDb, chat.Id, waDbProvider, queueAsyncAvatars: false, CancellationToken.None);
                            }
                            _dispatcherService.Enqueue(() =>
                            {
                                if (token.IsCancellationRequested || CurrentChat?.Id != chat.Id) return;

                                Messages.Clear();
                                foreach (var m in orderedDb)
                                {
                                    if (_deletedMessages.Contains(m.Id)) continue;
                                    Messages.Add(m);
                                }

                                if (unreadCount > 0 && Messages.Count > 0)
                                {
                                    int unreadIndex = Math.Max(0, Messages.Count - unreadCount);
                                    Messages[unreadIndex].ShowUnreadSeparator = true;
                                    Messages[unreadIndex].UnreadSeparatorText = $"{unreadCount} unread message" + (unreadCount > 1 ? "s" : "");
                                }
                                RecalculateDateSeparators();
                                UpdateChatDateString();
                                UpdateSenderPushName();
                                IsLoading = false;
                                if (!initialLoadedFired)
                                {
                                    initialLoadedFired = true;
                                    People.Core.Diagnostics.PerfLog.ChatOpenSource("database", Messages.Count);
                                    InitialMessagesLoaded?.Invoke(this, EventArgs.Empty);
                                }
                            });
                        }
                    }
                    catch { }
                }
            }

            // Step 3: Fetch fresh messages from provider (network/bridge sync)
            try
            {
                var msgs = await _provider.GetMessagesAsync(chat.Id, 0, 30, token);
                if (token.IsCancellationRequested || CurrentChat?.Id != chat.Id) return;

                if (chat.IsGroup && _provider is IWhatsAppProvider waLiveProvider)
                {
                    ApplyGroupParticipantMetadata(msgs, chat.Id, waLiveProvider, queueAsyncAvatars: false, token);
                }

                _dispatcherService.Enqueue(() =>
                {
                    if (token.IsCancellationRequested || CurrentChat?.Id != chat.Id) return;

                    if (Messages.Count == 0)
                    {
                        foreach (var msg in msgs)
                        {
                            if (_deletedMessages.Contains(msg.Id)) continue;
                            Messages.Add(msg);
                        }
                        if (unreadCount > 0 && Messages.Count > 0)
                        {
                            int unreadIndex = Math.Max(0, Messages.Count - unreadCount);
                            Messages[unreadIndex].ShowUnreadSeparator = true;
                            Messages[unreadIndex].UnreadSeparatorText = $"{unreadCount} unread message" + (unreadCount > 1 ? "s" : "");
                        }
                    }
                    else
                    {
                        // Merge incoming with existing without resetting whole collection
                        foreach (var msg in msgs)
                        {
                            if (_deletedMessages.Contains(msg.Id)) continue;
                            // Content matching only for a bubble still under an older "pending_" ID.
                            var existing = Messages.FirstOrDefault(m => m.Id == msg.Id) ??
                                Messages.FirstOrDefault(m => m.IsOutgoing && msg.IsOutgoing &&
                                    m.Id.StartsWith("pending_", StringComparison.Ordinal) &&
                                    m.Content?.Text == msg.Content?.Text);
                            if (existing != null)
                            {
                                MergeIncomingMessageMetadata(existing, msg);
                            }
                            else
                            {
                                int index = 0;
                                while (index < Messages.Count && Messages[index].Timestamp < msg.Timestamp)
                                {
                                    index++;
                                }
                                Messages.Insert(index, msg);
                            }
                        }
                    }

                    if (unreadCount > 0 && Messages.Count > 0 && !Messages.Any(m => m.ShowUnreadSeparator))
                    {
                        int unreadIndex = Math.Max(0, Messages.Count - unreadCount);
                        Messages[unreadIndex].ShowUnreadSeparator = true;
                        Messages[unreadIndex].UnreadSeparatorText = $"{unreadCount} unread message" + (unreadCount > 1 ? "s" : "");
                    }
                    RecalculateDateSeparators();
                    UpdateChatDateString();
                    UpdateSenderPushName();
                    IsLoading = false;

                    if (!initialLoadedFired)
                    {
                        initialLoadedFired = true;
                        People.Core.Diagnostics.PerfLog.ChatOpenSource("bridge", Messages.Count);
                        InitialMessagesLoaded?.Invoke(this, EventArgs.Empty);
                    }

                    foreach (var m in Messages)
                    {
                        if (m.Content?.IsVideo == true && !string.IsNullOrEmpty(m.Content.LocalFilePath))
                        {
                            _ = EnsureVideoThumbnailAsync(m.Content);
                        }
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                _dispatcherService.Enqueue(() =>
                {
                    if (token.IsCancellationRequested || CurrentChat?.Id != chat.Id) return;
                    IsLoading = false;
                });
            }
        }, token);
    }

    public void ClearUnreadSeparators()
    {
        foreach (var msg in Messages)
        {
            if (msg.ShowUnreadSeparator)
            {
                msg.ShowUnreadSeparator = false;
                msg.UnreadSeparatorText = null;
            }
        }
    }

    [RelayCommand]
    public async Task LoadOlderMessagesAsync()
    {
        if (CurrentChat == null || IsLoadingOlder || !HasMoreOlderMessages) return;

        var targetChatId = CurrentChat.Id;
        IsLoadingOlder = true;
        var anchor = Messages.FirstOrDefault();
        // Older-page timing (plan-09 A1): the provider call, and until the page is in the list.
        var olderTimer = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var older = await _provider.GetOlderMessagesAsync(
                targetChatId,
                25,
                anchor?.Timestamp,
                anchor?.Id,
                anchor?.IsOutgoing ?? false);
            var providerMs = olderTimer.ElapsedMilliseconds;

            if (older.Count > 0 && CurrentChat?.IsGroup == true && _provider is IWhatsAppProvider waOlderProvider)
            {
                await Task.Run(() => ApplyGroupParticipantMetadata(older, targetChatId, waOlderProvider, queueAsyncAvatars: false, CancellationToken.None));
            }

            _dispatcherService.Enqueue(() =>
            {
                if (CurrentChat?.Id != targetChatId)
                {
                    IsLoadingOlder = false;
                    return;
                }

                if (older.Count == 0)
                {
                    HasMoreOlderMessages = false;
                }

                bool addedAny = false;
                foreach (var msg in older)
                {
                    if (_deletedMessages.Contains(msg.Id)) continue;
                    var existing = Messages.FirstOrDefault(m => m.Id == msg.Id);
                    if (existing != null)
                    {
                        MergeIncomingMessageMetadata(existing, msg);
                    }
                    else
                    {
                        int index = 0;
                        while (index < Messages.Count && Messages[index].Timestamp < msg.Timestamp)
                        {
                            index++;
                        }
                        Messages.Insert(index, msg);
                        addedAny = true;
                    }
                }
                IsLoadingOlder = false;
                RecalculateDateSeparators();
                UpdateChatDateString();
                if (addedAny)
                {
                    UpdateSenderPushName();
                }
                People.Core.Diagnostics.PerfLog.OlderPage(older.Count, providerMs, olderTimer.ElapsedMilliseconds);

                if (addedAny && anchor != null)
                {
                    OlderMessagesLoaded?.Invoke(this, anchor);
                }
            });
        }
        catch
        {
            _dispatcherService.Enqueue(() =>
            {
                IsLoadingOlder = false;
            });
        }
    }

    // AllowConcurrentExecutions: the composer is ready again as soon as the bubble shows. By
    // default the command stays disabled until the previous send's network call returns, which
    // greyed out the send button for up to 10 s on a dead connection (2c retest 4, 2026-12-11).
    // The provider keeps texts to one chat in order.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SendMessageAsync()
    {
        if (string.IsNullOrWhiteSpace(MessageText) || CurrentChat == null) return;

        var text = MessageText;
        MessageText = string.Empty;

        var replyTarget = ReplyingToMessage;
        string? quotedText = replyTarget != null ? ReplyPreviewText : null;
        string? quotedSender = replyTarget != null ? ReplySenderName : null;
        string? quotedMessageId = replyTarget?.Id;
        string? quotedParticipant = replyTarget?.SenderId;
        ReplyingToMessage = null;

        var content = new MessageContent
        {
            Text = text,
            Type = MessageContentType.Text,
            QuotedMessageId = quotedMessageId,
            QuotedParticipant = quotedParticipant,
            QuotedText = quotedText,
            QuotedSender = quotedSender
        };
        // REL-SEND-01: the bubble carries the message's WhatsApp ID from the start, so the ack,
        // receipts and Retry all find it by ID.
        var pendingId = _provider.CreateMessageId();
        var pendingMsg = new Message
        {
            Id = pendingId,
            ChatId = CurrentChat.Id,
            PlatformId = CurrentChat.PlatformId,
            Content = content,
            Timestamp = DateTimeOffset.UtcNow,
            Status = MessageStatus.Sending,
            SenderId = "me",
            IsOutgoing = true,
            QuotedText = quotedText,
            QuotedSender = quotedSender,
            QuotedMessageId = quotedMessageId,
            QuotedParticipant = quotedParticipant
        };

        // 1. Instantly display in conversation history with timer icon
        Messages.Add(pendingMsg);
        RecalculateDateSeparators();
        UpdateChatDateString();

        CurrentChat.LastMessage = pendingMsg;
        CurrentChat.LastMessageTime = pendingMsg.Timestamp;

        var chatRepo = App.Current.Services.GetService<IChatRepository>();
        if (chatRepo != null)
        {
            _ = Task.Run(async () =>
            {
                try { await chatRepo.SaveAsync(CurrentChat); } catch { }
            });
        }

        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        if (chatListVm != null)
        {
            if (!chatListVm.Chats.Any(c => c.Id == CurrentChat.Id))
            {
                chatListVm.Chats.Insert(0, CurrentChat);
            }
            else
            {
                chatListVm.SortChatsInPlace();
            }
        }

        // 2. Dispatch to provider asynchronously
        Message sentMsg;
        try
        {
            sentMsg = await _provider.SendMessageAsync(CurrentChat.Id, content, pendingMsg.Id);
        }
        catch
        {
            sentMsg = pendingMsg;
        }

        // 3. Update the pending message in place
        _dispatcherService.Enqueue(() =>
        {
            var existing = Messages.FirstOrDefault(m => m.Id == pendingId);
            if (existing != null)
            {
                ApplySendResult(existing, sentMsg);
            }
            else if (!Messages.Any(m => m.Id == sentMsg.Id) && !_deletedMessages.Contains(sentMsg.Id))
            {
                Messages.Add(sentMsg);
            }
            RecalculateDateSeparators();
            UpdateChatDateString();
        });
    }

    /// <summary>
    /// Applies what the provider returned for a message the user just sent. The bubble keeps the
    /// PC's time and "sending" until WhatsApp's ack arrives as a MessageReceived event (plan-02
    /// stage 2c); status only moves forward, so an ack that got here first isn't undone.
    /// </summary>
    private static void ApplySendResult(Message bubble, Message result)
    {
        if (!string.Equals(bubble.Id, result.Id, StringComparison.Ordinal))
        {
            bubble.Id = result.Id;
        }
        bubble.Status = MessageStatusRules.Merge(bubble.Status, result.Status);
        if (MessageStatusRules.ShouldTakeTimestamp(isOutgoing: true, result.Status) && result.Timestamp != default)
        {
            bubble.Timestamp = result.Timestamp;
        }
    }

    /// <summary>
    /// Applies a newer copy's status and, for a sent message WhatsApp confirmed, its time
    /// (REL-TIME-01). Status never moves backwards (MessageStatusRules).
    /// </summary>
    private static void MergeStatusAndTime(Message existing, Message incoming)
    {
        if (existing.IsOutgoing &&
            MessageStatusRules.ShouldTakeTimestamp(isOutgoing: true, incoming.Status) &&
            incoming.Timestamp != default && incoming.Timestamp != existing.Timestamp)
        {
            existing.Timestamp = incoming.Timestamp;
        }
        existing.Status = MessageStatusRules.Merge(existing.Status, incoming.Status);
    }

    /// <summary>Sends a message that wasn't sent again, under its own ID (UX-CHAT-29).</summary>
    [RelayCommand]
    private async Task RetryMessageAsync(Message? message)
    {
        if (message == null || !message.IsOutgoing || !MessageStatusRules.CanRetry(message.Status) || CurrentChat == null) return;

        // The user's Retry is the one thing that moves a message back to "sending". Set it before
        // the send starts so a quick ack isn't overwritten afterwards.
        message.Status = MessageStatus.Sending;
        bool queued;
        try
        {
            queued = await _provider.RetryMessageAsync(CurrentChat.Id, message.Id);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Retry failed for message {message.Id}: {ex.Message}");
            queued = false;
        }

        if (!queued && message.Status == MessageStatus.Sending)
        {
            message.Status = MessageStatus.Failed;
        }
    }

    private void OnChatUpdated(object? sender, ChatUpdatedEventArgs e)
    {
        if (CurrentChat == null) return;
        _dispatcherService.Enqueue(() =>
        {
            if (CurrentChat == null) return;
            if (CurrentChat.IsGroup)
            {
                EnrichGroupParticipantMetadata();
            }
            UpdateHeaderDetails();
        });
    }

    private async Task RefreshMessagesAfterHistoryChunkAsync(string targetChatId)
    {
        if (CurrentChat == null || !ChatIdsMatch(CurrentChat.Id, targetChatId)) return;

        int initialCount = Messages.Count;
        int limit = Math.Clamp(initialCount + 50, 50, 200);
        var msgs = await _provider.GetMessagesAsync(targetChatId, 0, limit);
        if (CurrentChat == null || !ChatIdsMatch(CurrentChat.Id, targetChatId)) return;

        if (CurrentChat.IsGroup && _provider is IWhatsAppProvider waHistProvider)
        {
            ApplyGroupParticipantMetadata(msgs, targetChatId, waHistProvider, queueAsyncAvatars: false, CancellationToken.None);
        }

        _dispatcherService.Enqueue(() =>
        {
            if (CurrentChat == null || !ChatIdsMatch(CurrentChat.Id, targetChatId)) return;

            bool hadFewMessages = Messages.Count <= 2;
            var anchor = Messages.FirstOrDefault();
            bool anyAdded = false;
            bool anyMetadataChanged = false;

            foreach (var msg in msgs)
            {
                if (_deletedMessages.Contains(msg.Id)) continue;
                msg.IsGroupChat = CurrentChat.IsGroup;
                var existingById = Messages.FirstOrDefault(m => m.Id == msg.Id);
                if (existingById != null)
                {
                    if (MergeIncomingMessageMetadata(existingById, msg))
                    {
                        anyMetadataChanged = true;
                    }
                    continue;
                }

                int index = 0;
                while (index < Messages.Count && Messages[index].Timestamp < msg.Timestamp)
                {
                    index++;
                }
                Messages.Insert(index, msg);
                anyAdded = true;
            }

            if (anyAdded)
            {
                HasMoreOlderMessages = true;
                RecalculateDateSeparators();
                UpdateChatDateString();
                UpdateSenderPushName();

                if (hadFewMessages)
                {
                    People.Core.Diagnostics.PerfLog.ChatOpenSource("history", Messages.Count);
                    InitialMessagesLoaded?.Invoke(this, EventArgs.Empty);
                }
                else if (anchor != null)
                {
                    OlderMessagesLoaded?.Invoke(this, anchor);
                }
            }
            else if (anyMetadataChanged)
            {
                EnrichGroupParticipantMetadata();
                UpdateSenderPushName();
            }
        });
    }

    private async Task RefreshMessagesAsync()
    {
        if (CurrentChat == null) return;
        try
        {
            // Use a larger limit to catch newly-synced messages beyond the initial page
            var msgs = await _provider.GetMessagesAsync(CurrentChat.Id, 0, 100);
            if (CurrentChat?.IsGroup == true && _provider is IWhatsAppProvider waRefreshProvider)
            {
                ApplyGroupParticipantMetadata(msgs, CurrentChat.Id, waRefreshProvider, queueAsyncAvatars: false, CancellationToken.None);
            }
            _dispatcherService.Enqueue(() =>
            {
                bool anyAdded = false;
                bool anyMetadataChanged = false;
                foreach (var msg in msgs)
                {
                    if (CurrentChat != null) msg.IsGroupChat = CurrentChat.IsGroup;
                    var existingById = Messages.FirstOrDefault(m => m.Id == msg.Id);
                    if (existingById != null)
                    {
                        if (MergeIncomingMessageMetadata(existingById, msg))
                        {
                            anyMetadataChanged = true;
                        }
                        continue;
                    }

                    // A bubble from an older version still under its "pending_" ID takes the sent
                    // message's ID. Bubbles with WhatsApp IDs match by ID only (plan-02 stage 2c).
                    if (msg.IsOutgoing)
                    {
                        var pendingMatch = Messages.FirstOrDefault(m => m.IsOutgoing &&
                            m.Id.StartsWith("pending_", StringComparison.Ordinal) &&
                            m.Content?.Text == msg.Content?.Text);
                        if (pendingMatch != null)
                        {
                            pendingMatch.Id = msg.Id;
                            MergeStatusAndTime(pendingMatch, msg);
                            continue;
                        }
                    }
                    if (_deletedMessages.Contains(msg.Id)) continue;

                    int index = 0;
                    while (index < Messages.Count && Messages[index].Timestamp < msg.Timestamp)
                    {
                        index++;
                    }
                    Messages.Insert(index, msg);
                    anyAdded = true;
                }
                if (anyAdded)
                {
                    HasMoreOlderMessages = true;
                    RecalculateDateSeparators();
                    UpdateChatDateString();
                    UpdateSenderPushName();
                }
                else if (anyMetadataChanged)
                {
                    EnrichGroupParticipantMetadata();
                    UpdateSenderPushName();
                }
            });
        }
        catch
        {
            // Ignore
        }
    }

    public static bool ChatIdsMatch(string? id1, string? id2)
    {
        if (string.Equals(id1, id2, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrEmpty(id1) || string.IsNullOrEmpty(id2)) return false;

        var clean1 = id1.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? id1[3..] : id1;
        var clean2 = id2.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? id2[3..] : id2;

        if (string.Equals(clean1, clean2, StringComparison.OrdinalIgnoreCase)) return true;

        bool isGroup1 = clean1.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
        bool isGroup2 = clean2.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
        if (isGroup1 != isGroup2) return false;

        bool isLid1 = clean1.EndsWith("@lid", StringComparison.OrdinalIgnoreCase);
        bool isLid2 = clean2.EndsWith("@lid", StringComparison.OrdinalIgnoreCase);

        var parts1 = clean1.Split('@');
        var parts2 = clean2.Split('@');
        var user1 = parts1[0].Split(':')[0];
        var user2 = parts2[0].Split(':')[0];

        if (parts1.Length > 1 && parts2.Length > 1)
        {
            var server1 = parts1[1].ToLowerInvariant();
            var server2 = parts2[1].ToLowerInvariant();
            bool serverMatch = server1 == server2
                || (server1 == "s.whatsapp.net" && server2 == "c.us")
                || (server1 == "c.us" && server2 == "s.whatsapp.net");
            if (serverMatch && string.Equals(user1, user2, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        else if (!isGroup1 && !isGroup2 && !isLid1 && !isLid2 && string.Equals(user1, user2, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!isGroup1 && !isGroup2 && !isLid1 && !isLid2)
        {
            var digits1 = new string(user1.Where(char.IsDigit).ToArray());
            var digits2 = new string(user2.Where(char.IsDigit).ToArray());
            if (digits1.Length >= 7 && digits2.Length >= 7 &&
                (digits1 == digits2 || (digits1.Length >= 10 && digits2.Length >= 10 && digits1[^10..] == digits2[^10..])))
            {
                return true;
            }
        }

        try
        {
            return People.Interop.WhatsAppNative.wa_chat_ids_match(clean1, clean2) == 1;
        }
        catch
        {
            return false;
        }
    }

    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        bool isMatch = CurrentChat != null && (
            ChatIdsMatch(CurrentChat.Id, e.Message.ChatId)
            || (!CurrentChat.IsGroup && !string.IsNullOrEmpty(e.Message.SenderName) && string.Equals(CurrentChat.Title, e.Message.SenderName, StringComparison.OrdinalIgnoreCase))
        );

        if (isMatch)
        {
            _dispatcherService.Enqueue(() =>
            {
                // By ID first. Only a bubble from an older version, still under its "pending_" ID,
                // is matched by content; bubbles with WhatsApp IDs never are, so two identical
                // messages sent close together keep their own statuses (plan-02 stage 2c).
                var existing = Messages.FirstOrDefault(m => m.Id == e.Message.Id)
                    ?? Messages.FirstOrDefault(m => m.IsOutgoing && e.Message.IsOutgoing &&
                        m.Id.StartsWith("pending_", StringComparison.Ordinal) &&
                        Math.Abs((e.Message.Timestamp - m.Timestamp).TotalSeconds) <= 120 &&
                        (m.Content?.Text == e.Message.Content?.Text || (m.Content?.Type != MessageContentType.Text && m.Content?.Type == e.Message.Content?.Type)));
                if (existing == null && _deletedMessages.Contains(e.Message.Id))
                {
                    return;
                }
                if (existing != null)
                {
                    existing.Id = e.Message.Id;
                    MergeStatusAndTime(existing, e.Message);
                    if (e.Message.IsRevoked)
                    {
                        existing.Content = RevokedContent(
                            e.Message.Content?.Text ?? (existing.IsOutgoing ? "You deleted this message" : "This message was deleted"));
                        existing.QuotedText = null;
                        existing.QuotedSender = null;
                        existing.QuotedMessageId = null;
                        existing.QuotedParticipant = null;
                        existing.Reactions = new List<MessageReaction>();
                        existing.IsEdited = false;
                        existing.NotifyReactionPropertiesChanged();
                    }
                    else
                    {
                        if (e.Message.Content != null && existing.Content != null)
                        {
                            if (e.Message.IsEdited)
                            {
                                existing.Content.Text = e.Message.Content.Text;
                                existing.Content.Caption = e.Message.Content.Caption;
                                existing.IsEdited = true;
                            }
                            if (!string.IsNullOrEmpty(e.Message.Content.LocalFilePath))
                                existing.Content.LocalFilePath = e.Message.Content.LocalFilePath;
                            if (!string.IsNullOrEmpty(e.Message.Content.ThumbnailUrl))
                                existing.Content.ThumbnailUrl = e.Message.Content.ThumbnailUrl;
                            ApplyHdAndLength(existing.Content, e.Message.Content);
                        }
                        if (!e.Message.IsOutgoing)
                        {
                            bool metaChanged = false;
                            if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.SenderName, e.Message.SenderName))
                            {
                                existing.SenderName = e.Message.SenderName;
                                metaChanged = true;
                            }
                            if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.QuotedSender, e.Message.QuotedSender))
                            {
                                existing.QuotedSender = e.Message.QuotedSender;
                                metaChanged = true;
                            }
                            if (metaChanged)
                            {
                                if (People.Core.Helpers.ContactNameHelper.GetNameRank(e.Message.SenderName) >= People.Core.Helpers.ContactNameHelper.RankPushName &&
                                    !string.IsNullOrWhiteSpace(e.Message.SenderId))
                                {
                                    _groupParticipantCache.TryRemove(People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(e.Message.SenderId), out _);
                                }
                                EnrichGroupParticipantMetadata();
                                UpdateSenderPushName();
                            }
                        }
                        existing.Reactions = new List<MessageReaction>(e.Message.Reactions);
                    }
                }
                else
                {
                    if (e.Message.Content != null && (!string.IsNullOrWhiteSpace(e.Message.Content.Text) || e.Message.Content.Type != MessageContentType.Text))
                    {
                        bool learnedSenderName = false;
                        if (CurrentChat != null)
                        {
                            e.Message.IsGroupChat = CurrentChat.IsGroup;
                            if (CurrentChat.IsGroup && _provider is IWhatsAppProvider waMsgProvider)
                            {
                                if (!e.Message.IsOutgoing &&
                                    !string.IsNullOrWhiteSpace(e.Message.SenderId) &&
                                    People.Core.Helpers.ContactNameHelper.GetNameRank(e.Message.SenderName) >= People.Core.Helpers.ContactNameHelper.RankPushName)
                                {
                                    var key = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(e.Message.SenderId);
                                    if (_groupParticipantCache.TryGetValue(key, out var cachedMeta) && !cachedMeta.IsNameResolved)
                                    {
                                        _groupParticipantCache.TryRemove(key, out _);
                                        learnedSenderName = true;
                                    }
                                }
                                ApplyGroupParticipantMetadata(new[] { e.Message }, CurrentChat.Id, waMsgProvider, queueAsyncAvatars: false, CancellationToken.None);
                            }
                        }
                        Messages.Add(e.Message);
                        if (learnedSenderName)
                        {
                            EnrichGroupParticipantMetadata();
                        }
                        RecalculateDateSeparators();
                        UpdateChatDateString();
                        UpdateSenderPushName();
                    }
                }
            });
        }
    }

    private static bool MergeIncomingMessageMetadata(Message existing, Message incoming)
    {
        bool nameChanged = false;
        if (!string.IsNullOrWhiteSpace(incoming.Id) && !incoming.Id.StartsWith("pending_", StringComparison.Ordinal))
        {
            existing.Id = incoming.Id;
        }
        MergeStatusAndTime(existing, incoming);
        if (!incoming.IsOutgoing &&
            People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.SenderName, incoming.SenderName))
        {
            existing.SenderName = incoming.SenderName;
            nameChanged = true;
        }
        if (!incoming.IsOutgoing && !string.Equals(existing.SenderPhoneNumber, incoming.SenderPhoneNumber, StringComparison.Ordinal))
        {
            existing.SenderPhoneNumber =
                People.Core.Helpers.ContactNameHelper.GetNameRank(existing.SenderName) == People.Core.Helpers.ContactNameHelper.RankPushName
                    ? (!string.IsNullOrEmpty(incoming.SenderPhoneNumber) ? incoming.SenderPhoneNumber : existing.SenderPhoneNumber)
                    : null;
        }
        if (string.IsNullOrWhiteSpace(existing.SenderPictureUrl) && !string.IsNullOrWhiteSpace(incoming.SenderPictureUrl))
        {
            existing.SenderPictureUrl = incoming.SenderPictureUrl;
        }
        if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.QuotedSender, incoming.QuotedSender))
        {
            existing.QuotedSender = incoming.QuotedSender;
            nameChanged = true;
        }
        if (!string.Equals(existing.QuotedSenderPhoneNumber, incoming.QuotedSenderPhoneNumber, StringComparison.Ordinal))
        {
            existing.QuotedSenderPhoneNumber =
                People.Core.Helpers.ContactNameHelper.GetNameRank(existing.QuotedSender) == People.Core.Helpers.ContactNameHelper.RankPushName
                    ? (!string.IsNullOrEmpty(incoming.QuotedSenderPhoneNumber) ? incoming.QuotedSenderPhoneNumber : existing.QuotedSenderPhoneNumber)
                    : null;
        }
        if (string.IsNullOrWhiteSpace(existing.QuotedParticipant) && !string.IsNullOrWhiteSpace(incoming.QuotedParticipant))
        {
            existing.QuotedParticipant = incoming.QuotedParticipant;
        }
        // A deletion is final: a bubble deleted for everyone never takes back an older copy's
        // photo or video (2026-12-12).
        if (incoming.Content != null && !(existing.IsRevoked && !incoming.IsRevoked) &&
            (existing.Content == null ||
             (existing.Content.Type == MessageContentType.Text && incoming.Content.Type != MessageContentType.Text) ||
             (string.IsNullOrEmpty(existing.Content.ThumbnailUrl) && !string.IsNullOrEmpty(incoming.Content.ThumbnailUrl))))
        {
            var previous = existing.Content;
            existing.Content = incoming.Content;
            // The upload ring lives on the bubble's content (UX-CHAT-32): keep it across the swap.
            if (previous != null && previous.UploadState != MediaUploadState.None)
            {
                incoming.Content.ApplyUpload(new MediaUploadProgress(
                    existing.Id, previous.UploadState, previous.UploadSentBytes, previous.UploadTotalBytes));
            }
        }
        if (existing.Content != null && incoming.Content != null && !ReferenceEquals(existing.Content, incoming.Content))
        {
            ApplyHdAndLength(existing.Content, incoming.Content);
        }
        MergeReactionsIfChanged(existing, incoming);
        return nameChanged;
    }

    /// <summary>
    /// Part 2e (UX-CHAT-35): the HD copy of a photo or video arrives after the standard one and
    /// marks it HD, with the HD file's size. "HD" never goes away once shown, and a length that
    /// arrives later fills the badge.
    /// </summary>
    private static void ApplyHdAndLength(MessageContent existing, MessageContent incoming)
    {
        if (incoming.IsHd && !existing.IsHd && existing.Type == incoming.Type)
        {
            existing.IsHd = true;
            if (incoming.FileSize is > 0) existing.FileSize = incoming.FileSize;
        }
        if (existing.DurationSeconds is not > 0 && incoming.DurationSeconds is > 0)
        {
            existing.DurationSeconds = incoming.DurationSeconds;
        }
    }

    private static void MergeReactionsIfChanged(Message existing, Message incoming)
    {
        if (incoming.Reactions == null) return;
        if (incoming.Reactions.Count == 0 && incoming.Status == MessageStatus.Sending) return;

        var current = existing.Reactions;
        if (current.Count == incoming.Reactions.Count)
        {
            bool identical = true;
            for (int i = 0; i < current.Count; i++)
            {
                if (!string.Equals(current[i].Emoji, incoming.Reactions[i].Emoji, StringComparison.Ordinal) ||
                    !string.Equals(current[i].SenderId, incoming.Reactions[i].SenderId, StringComparison.OrdinalIgnoreCase) ||
                    current[i].IsFromMe != incoming.Reactions[i].IsFromMe)
                {
                    identical = false;
                    break;
                }
            }
            if (identical) return;
        }

        existing.Reactions = incoming.Reactions.Select(r => new MessageReaction
        {
            Emoji = r.Emoji,
            SenderId = r.SenderId,
            SenderName = r.SenderName,
            IsFromMe = r.IsFromMe,
            Timestamp = r.Timestamp
        }).ToList();
    }

    public void RecalculateDateSeparators()
    {
        DateTime? lastDate = null;
        for (int i = 0; i < Messages.Count; i++)
        {
            var msg = Messages[i];
            var msgDate = msg.Timestamp.ToLocalTime().Date;
            if (lastDate == null || msgDate != lastDate.Value)
            {
                msg.ShowDateSeparator = true;
                msg.DateSeparatorText = FormatChatDate(msg.Timestamp);
                lastDate = msgDate;
            }
            else
            {
                msg.ShowDateSeparator = false;
                msg.DateSeparatorText = null;
            }
        }

        EnrichGroupParticipantMetadata();
    }

    private void EnrichGroupParticipantMetadata()
    {
        if (CurrentChat?.IsGroup != true || Messages.Count == 0 || _provider is not IWhatsAppProvider waProvider)
            return;

        ApplyGroupParticipantMetadata(Messages, CurrentChat.Id, waProvider, queueAsyncAvatars: true, _loadChatCts?.Token ?? CancellationToken.None);
    }

    private void ApplyGroupParticipantMetadata(
        IEnumerable<Message> messages,
        string chatId,
        IWhatsAppProvider waProvider,
        bool queueAsyncAvatars,
        CancellationToken token)
    {
        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        List<(string ColorKey, string SenderId)>? avatarsToFetch = null;

        ParticipantMetadata ResolveCached(string participantId, string? existingName, bool includePicture)
        {
            var key = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(participantId);
            if (_groupParticipantCache.TryGetValue(key, out var cached) &&
                (cached.IsNameResolved || IsPlaceholderContactName(existingName)))
            {
                if (!cached.IsNameResolved &&
                    !string.IsNullOrEmpty(participantId) &&
                    !participantId.Equals("peer", StringComparison.OrdinalIgnoreCase))
                {
                    var refreshed = ResolveParticipantInfo(waProvider, chatListVm, participantId, existingName, includePicture);
                    if (refreshed.IsNameResolved || !string.Equals(refreshed.DisplayName, cached.DisplayName, StringComparison.Ordinal))
                    {
                        var updated = new ParticipantMetadata(
                            refreshed.DisplayName,
                            refreshed.PhoneNumber,
                            refreshed.CachedPicture ?? cached.CachedPicture,
                            refreshed.IsNameResolved);
                        _groupParticipantCache[key] = updated;
                        return updated;
                    }
                }
                if (includePicture && string.IsNullOrWhiteSpace(cached.CachedPicture))
                {
                    var pic = waProvider.TryGetCachedProfilePicture(participantId);
                    if (!string.IsNullOrWhiteSpace(pic))
                    {
                        cached = cached with { CachedPicture = pic };
                        _groupParticipantCache[key] = cached;
                    }
                }
                return cached;
            }

            var resolved = ResolveParticipantInfo(waProvider, chatListVm, participantId, existingName, includePicture);
            var existingPic = _groupParticipantCache.TryGetValue(key, out var prev) ? prev.CachedPicture : null;
            var meta = new ParticipantMetadata(resolved.DisplayName, resolved.PhoneNumber, resolved.CachedPicture ?? existingPic, resolved.IsNameResolved);
            _groupParticipantCache[key] = meta;
            return meta;
        }

        foreach (var msg in messages)
        {
            if (token.IsCancellationRequested) return;
            if (msg.IsSystemNotice) continue;
            msg.IsGroupChat = true;

            if (!msg.IsOutgoing && !string.IsNullOrWhiteSpace(msg.SenderId))
            {
                var meta = ResolveCached(msg.SenderId, msg.SenderName, includePicture: true);
                if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(msg.SenderName, meta.DisplayName) ||
                    (IsPlaceholderContactName(msg.SenderName) && !string.Equals(msg.SenderName, meta.DisplayName, StringComparison.Ordinal)))
                {
                    msg.SenderName = meta.DisplayName;
                }
                msg.SenderPhoneNumber =
                    People.Core.Helpers.ContactNameHelper.GetNameRank(msg.SenderName) == People.Core.Helpers.ContactNameHelper.RankPushName
                        ? meta.PhoneNumber
                        : null;

                if (!string.IsNullOrWhiteSpace(meta.CachedPicture))
                {
                    msg.SenderPictureUrl = meta.CachedPicture;
                }
                else if (queueAsyncAvatars && !msg.SenderId.Equals("peer", StringComparison.OrdinalIgnoreCase))
                {
                    var senderKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(msg.SenderId);
                    if (!string.IsNullOrEmpty(senderKey) && _requestedGroupAvatarKeys.Add(senderKey))
                    {
                        avatarsToFetch ??= new List<(string, string)>();
                        avatarsToFetch.Add((senderKey, msg.SenderId));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(msg.QuotedText) &&
                !string.IsNullOrWhiteSpace(msg.QuotedParticipant) &&
                !msg.QuotedParticipant.Equals("me", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(msg.QuotedSender, "You", StringComparison.OrdinalIgnoreCase))
            {
                var qMeta = ResolveCached(msg.QuotedParticipant, msg.QuotedSender, includePicture: false);
                if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(msg.QuotedSender, qMeta.DisplayName) ||
                    ((string.IsNullOrWhiteSpace(msg.QuotedSender) || IsPlaceholderContactName(msg.QuotedSender)) &&
                     !string.Equals(msg.QuotedSender, qMeta.DisplayName, StringComparison.Ordinal)))
                {
                    msg.QuotedSender = qMeta.DisplayName;
                }
                msg.QuotedSenderPhoneNumber =
                    People.Core.Helpers.ContactNameHelper.GetNameRank(msg.QuotedSender) == People.Core.Helpers.ContactNameHelper.RankPushName
                        ? qMeta.PhoneNumber
                        : null;
            }
            else if (string.Equals(msg.QuotedSender, "You", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(msg.QuotedParticipant, "me", StringComparison.OrdinalIgnoreCase))
            {
                msg.QuotedSenderPhoneNumber = null;
            }
        }

        if (avatarsToFetch is { Count: > 0 })
        {
            foreach (var (colorKey, rawSenderId) in avatarsToFetch)
            {
                _ = FetchGroupParticipantAvatarAsync(waProvider, chatId, colorKey, rawSenderId, token);
            }
        }
    }

    private static bool IsPlaceholderContactName(string? value) =>
        People.Core.Helpers.ContactNameHelper.IsPlaceholderOrPhone(value);

    private static bool IsValidPushNameCandidate(string? value) =>
        People.Core.Helpers.ContactNameHelper.IsValidPushNameCandidate(value);

    private static (string? DisplayName, string? PhoneNumber, string? CachedPicture, string RawId, bool IsNameResolved) ResolveParticipantInfo(
        IWhatsAppProvider? waProvider,
        ChatListViewModel? chatListVm,
        string participantId,
        string? existingName,
        bool includePicture)
    {
        if (string.IsNullOrWhiteSpace(participantId) ||
            participantId.Equals("peer", StringComparison.OrdinalIgnoreCase))
        {
            var existing = IsPlaceholderContactName(existingName) ? null : existingName?.Trim();
            return (existing, null, null, participantId, !string.IsNullOrEmpty(existing));
        }

        if (waProvider == null)
        {
            return (IsPlaceholderContactName(existingName) ? null : existingName, null, null, participantId, false);
        }

        var cleanId = participantId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? participantId[3..] : participantId;
        var isLid = cleanId.EndsWith("@lid", StringComparison.OrdinalIgnoreCase);
        var bareUser = cleanId.Split('@')[0].Split(':')[0];
        var digits = new string(bareUser.Where(char.IsDigit).ToArray());

        string? rawPhone = waProvider.GetPhoneNumber(participantId);
        string? phoneDigits = !string.IsNullOrWhiteSpace(rawPhone)
            ? new string(rawPhone.Where(char.IsDigit).ToArray())
            : (!isLid && digits.Length >= 5 ? digits : null);
        string? formattedPhone = !string.IsNullOrWhiteSpace(rawPhone)
            ? People.Core.Helpers.PhoneNumberHelper.FormatPhoneNumber(rawPhone)
            : (!isLid && digits.Length >= 5 ? People.Core.Helpers.PhoneNumberHelper.FormatPhoneNumber($"+{digits}") : null);

        string? savedName = chatListVm?.TryLookupSavedContactName(cleanId, phoneDigits);
        if (IsPlaceholderContactName(savedName))
        {
            savedName = waProvider.GetContactName(participantId);
        }
        if (IsPlaceholderContactName(savedName) && !string.IsNullOrEmpty(phoneDigits) && phoneDigits.Length >= 5)
        {
            savedName = waProvider.GetContactName(phoneDigits);
        }
        if (IsPlaceholderContactName(savedName))
        {
            savedName = null;
        }

        string? cachedPic = includePicture ? waProvider.TryGetCachedProfilePicture(participantId) : null;

        if (!string.IsNullOrWhiteSpace(savedName))
        {
            return (savedName.Trim(), null, cachedPic, participantId, true);
        }

        string? pushName = waProvider.GetPushName(participantId);
        if (string.IsNullOrWhiteSpace(pushName) && !string.IsNullOrEmpty(phoneDigits) && phoneDigits.Length >= 5)
        {
            pushName = waProvider.GetPushName(phoneDigits)
                ?? waProvider.GetPushName($"{phoneDigits}@s.whatsapp.net");
        }
        if (string.IsNullOrWhiteSpace(pushName) && !string.IsNullOrWhiteSpace(existingName))
        {
            var trimmed = People.Core.Helpers.ContactNameHelper.StripPushPrefix(existingName);
            if (IsValidPushNameCandidate(trimmed))
            {
                pushName = trimmed;
            }
        }

        if (IsValidPushNameCandidate(pushName))
        {
            return (People.Core.Helpers.ContactNameHelper.FormatPushName(pushName!), formattedPhone, cachedPic, participantId, true);
        }

        if (!string.IsNullOrWhiteSpace(formattedPhone))
        {
            // No pushname yet: place formatted phone on left in participant accent color
            return (formattedPhone, null, cachedPic, participantId, false);
        }

        return (People.Core.Helpers.ContactNameHelper.IsPlaceholderName(existingName) ? null : existingName, null, cachedPic, participantId, false);
    }

    private async Task FetchGroupParticipantAvatarAsync(
        IWhatsAppProvider waProvider,
        string chatId,
        string colorKey,
        string rawSenderId,
        CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        await _groupAvatarSemaphore.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (token.IsCancellationRequested) return;
            var url = await waProvider.GetProfilePictureUrlAsync(rawSenderId, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(url) || token.IsCancellationRequested) return;

            if (_groupParticipantCache.TryGetValue(colorKey, out var cachedMeta))
            {
                _groupParticipantCache[colorKey] = cachedMeta with { CachedPicture = url };
            }

            _dispatcherService.Enqueue(() =>
            {
                if (CurrentChat?.Id != chatId) return;
                foreach (var m in Messages)
                {
                    if (!m.IsOutgoing && !string.IsNullOrEmpty(m.SenderId) &&
                        string.Equals(People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(m.SenderId), colorKey, StringComparison.OrdinalIgnoreCase))
                    {
                        m.SenderPictureUrl = url;
                    }
                }
            });
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            _groupAvatarSemaphore.Release();
        }
    }

    public void ResolveHeaderDetailsInBackground(Chat? chat, CancellationToken token)
    {
        if (chat == null) return;
        int gen = Interlocked.Increment(ref _headerResolveGeneration);
        ResolveHeaderCore(chat, gen, fallbackPushNameFromMessages: null, token);
    }

    public void UpdateSenderPushName()
    {
        UpdateHeaderDetails();
    }

    public void UpdateHeaderDetails()
    {
        var chat = CurrentChat;
        if (chat == null)
        {
            Interlocked.Increment(ref _headerResolveGeneration);
            HeaderTitle = string.Empty;
            HeaderSubtitle = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(HeaderTitle))
        {
            HeaderTitle = chat.Title ?? string.Empty;
        }

        if (chat.IsGroup)
        {
            Interlocked.Increment(ref _headerResolveGeneration);
            HeaderTitle = chat.Title ?? string.Empty;
            HeaderSubtitle = null;
            return;
        }

        string? msgFallbackPush = null;
        for (int i = Messages.Count - 1; i >= 0; i--)
        {
            var m = Messages[i];
            if (!m.IsOutgoing && IsValidPushNameCandidate(m.SenderName))
            {
                msgFallbackPush = m.SenderName;
                break;
            }
        }

        int gen = Interlocked.Increment(ref _headerResolveGeneration);
        var token = _loadChatCts?.Token ?? CancellationToken.None;
        _ = Task.Run(() => ResolveHeaderCore(chat, gen, msgFallbackPush, token), token);
    }

    private void ResolveHeaderCore(Chat chat, int gen, string? fallbackPushNameFromMessages, CancellationToken token)
    {
        if (token.IsCancellationRequested || gen != Volatile.Read(ref _headerResolveGeneration)) return;

        if (chat.IsGroup)
        {
            _dispatcherService.Enqueue(() =>
            {
                if (token.IsCancellationRequested || gen != Volatile.Read(ref _headerResolveGeneration) || CurrentChat?.Id != chat.Id) return;
                HeaderTitle = chat.Title ?? string.Empty;
                HeaderSubtitle = null;
            });
            return;
        }

        var waProvider = _provider as IWhatsAppProvider;
        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        var chatId = chat.Id ?? string.Empty;
        bool isSampleChat = chatId.StartsWith("sample_wa_", StringComparison.OrdinalIgnoreCase);
        var cleanId = chatId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? chatId[3..] : chatId;
        var isLid = cleanId.EndsWith("@lid", StringComparison.OrdinalIgnoreCase);
        var userPart = cleanId.Split('@')[0].Split(':')[0];
        var idDigits = new string(userPart.Where(char.IsDigit).ToArray());

        string? phone = null;
        if (waProvider != null && !string.IsNullOrEmpty(chatId))
        {
            try { phone = waProvider.GetPhoneNumber(chatId); } catch { }
        }
        if (string.IsNullOrEmpty(phone) && !isLid && idDigits.Length >= 5)
        {
            phone = $"+{idDigits}";
        }
        var phoneDigits = !string.IsNullOrEmpty(phone)
            ? new string(phone.Where(char.IsDigit).ToArray())
            : (!isLid && idDigits.Length >= 5 ? idDigits : string.Empty);

        string rawTitle = chat.Title?.Trim() ?? string.Empty;

        string? savedName = chatListVm?.TryLookupSavedContactName(cleanId, phoneDigits);
        if (IsPlaceholderContactName(savedName) && waProvider != null && !string.IsNullOrEmpty(chatId))
        {
            try
            {
                savedName = waProvider.GetContactName(chatId);
                if (IsPlaceholderContactName(savedName) && phoneDigits.Length >= 5)
                {
                    savedName = waProvider.GetContactName(phoneDigits);
                }
            }
            catch { }
        }
        if (IsPlaceholderContactName(savedName))
        {
            savedName = null;
        }

        bool isUnsaved;
        if (!string.IsNullOrWhiteSpace(savedName))
        {
            isUnsaved = false;
        }
        else if (waProvider != null && !isSampleChat)
        {
            isUnsaved = true;
        }
        else
        {
            if (rawTitle.StartsWith('+') || rawTitle.StartsWith('~') || IsPhoneNumber(rawTitle) || IsPlaceholderContactName(rawTitle))
            {
                isUnsaved = true;
            }
            else
            {
                int letterCount = rawTitle.Count(char.IsLetter);
                int digitCount = rawTitle.Count(char.IsDigit);
                var titleDigits = new string(rawTitle.Where(char.IsDigit).ToArray());

                if ((letterCount == 0 && digitCount >= 5) || (!string.IsNullOrEmpty(phoneDigits) && titleDigits == phoneDigits))
                {
                    isUnsaved = true;
                }
                else
                {
                    isUnsaved = false;
                    savedName = rawTitle;
                }
            }
        }

        string finalTitle;
        string? finalSubtitle = null;

        if (isUnsaved)
        {
            if (!string.IsNullOrEmpty(phone))
            {
                finalTitle = FormatPhoneNumber(phone);
            }
            else if (!isLid && !string.IsNullOrWhiteSpace(rawTitle) && !IsPlaceholderContactName(rawTitle))
            {
                finalTitle = FormatPhoneNumber(rawTitle);
            }
            else if (IsPhoneNumber(rawTitle))
            {
                finalTitle = FormatPhoneNumber(rawTitle);
            }
            else
            {
                finalTitle = "WhatsApp Contact";
            }

            string? pushName = null;
            if (waProvider != null && !string.IsNullOrEmpty(chatId))
            {
                try
                {
                    pushName = waProvider.GetPushName(chatId);
                    if (!IsValidPushNameCandidate(pushName) && phoneDigits.Length >= 5)
                    {
                        pushName = waProvider.GetPushName(phoneDigits)
                            ?? waProvider.GetPushName($"{phoneDigits}@s.whatsapp.net");
                    }
                }
                catch { }
            }

            if (!IsValidPushNameCandidate(pushName) && rawTitle.StartsWith('~') && IsValidPushNameCandidate(rawTitle))
            {
                pushName = rawTitle.TrimStart('~').Trim();
            }

            if (!IsValidPushNameCandidate(pushName) && chat.LastMessage != null && !chat.LastMessage.IsOutgoing)
            {
                var sn = chat.LastMessage.SenderName;
                if (IsValidPushNameCandidate(sn))
                {
                    pushName = sn;
                }
            }

            if (!IsValidPushNameCandidate(pushName) && IsValidPushNameCandidate(fallbackPushNameFromMessages))
            {
                pushName = fallbackPushNameFromMessages;
            }

            if (!IsValidPushNameCandidate(pushName) && waProvider != null)
            {
                try
                {
                    var cachedMsgs = waProvider.GetMemoryCachedMessages(chatId, 20);
                    for (int i = cachedMsgs.Count - 1; i >= 0; i--)
                    {
                        var m = cachedMsgs[i];
                        if (!m.IsOutgoing && IsValidPushNameCandidate(m.SenderName))
                        {
                            pushName = m.SenderName;
                            break;
                        }
                    }

                    if (!IsValidPushNameCandidate(pushName))
                    {
                        var nativeMsgs = waProvider.GetCachedMessages(chatId, 40);
                        for (int i = nativeMsgs.Count - 1; i >= 0; i--)
                        {
                            var m = nativeMsgs[i];
                            if (!m.IsOutgoing && IsValidPushNameCandidate(m.SenderName))
                            {
                                pushName = m.SenderName;
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            if (!IsValidPushNameCandidate(pushName) && waProvider != null && !string.IsNullOrEmpty(chatId))
            {
                try { waProvider.SubscribePresence(chatId); } catch { }
            }

            if (IsValidPushNameCandidate(pushName))
            {
                finalSubtitle = People.Core.Helpers.ContactNameHelper.FormatPushName(pushName!);
            }
        }
        else
        {
            finalTitle = !string.IsNullOrWhiteSpace(savedName) ? savedName! : rawTitle;
            finalSubtitle = !string.IsNullOrEmpty(phone) ? FormatPhoneNumber(phone) : null;
        }

        _dispatcherService.Enqueue(() =>
        {
            if (token.IsCancellationRequested || gen != Volatile.Read(ref _headerResolveGeneration) || CurrentChat?.Id != chat.Id) return;
            HeaderTitle = finalTitle;
            HeaderSubtitle = finalSubtitle;
        });
    }

    public static string FormatPhoneNumber(string? raw) =>
        People.Core.Helpers.PhoneNumberHelper.FormatPhoneNumber(raw);

    private static bool IsPhoneNumber(string? s) =>
        People.Core.Helpers.PhoneNumberHelper.IsPhoneNumber(s);

    public void UpdateChatDateString()
    {
        if (Messages.Count == 0)
        {
            CurrentChatDateString = "Today";
            return;
        }

        var latestDate = Messages[^1].Timestamp;
        CurrentChatDateString = FormatChatDate(latestDate);
    }

    public static string FormatChatDate(DateTimeOffset date)
    {
        var localDate = date.ToLocalTime().Date;
        var today = DateTime.Today;
        if (localDate == today) return "Today";
        if (localDate == today.AddDays(-1)) return "Yesterday";
        if (localDate > today.AddDays(-7)) return localDate.ToString("dddd");

        int day = localDate.Day;
        string suffix = (day % 10 == 1 && day != 11) ? "st" :
                        (day % 10 == 2 && day != 12) ? "nd" :
                        (day % 10 == 3 && day != 13) ? "rd" : "th";

        return $"{day}{suffix} {localDate:MMMM yyyy}";
    }

    [ObservableProperty]
    public partial bool IsMediaViewerOpen { get; set; }

    [ObservableProperty]
    public partial Message? ActiveMediaItem { get; set; }

    [ObservableProperty]
    public partial string? ActiveMediaImageSource { get; set; }

    [ObservableProperty]
    public partial bool IsActiveMediaImage { get; set; }

    [ObservableProperty]
    public partial bool IsActiveMediaVideo { get; set; }

    [ObservableProperty]
    public partial bool IsMediaDownloading { get; set; }

    [ObservableProperty]
    public partial string ActiveMediaTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ActiveMediaSubtitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ActiveMediaCaption { get; set; }

    public event EventHandler<string?>? ActiveVideoSourceChanged;

    [RelayCommand]
    public async Task OpenMediaViewerAsync(Message? msg)
    {
        if (msg == null || msg.Content == null) return;
        if (!msg.Content.IsImage && !msg.Content.IsVideo) return;
        // A file this session knows can't be downloaded: say so without opening the viewer.
        if (!msg.Content.IsDownloaded && !BeginDownload(msg)) return;

        ActiveMediaItem = msg;
        IsActiveMediaImage = msg.Content.IsImage;
        IsActiveMediaVideo = msg.Content.IsVideo;
        ActiveMediaTitle = msg.Content.DisplayName;
        ActiveMediaSubtitle = $"{msg.SenderName ?? (msg.IsOutgoing ? "You" : "")} • {msg.FormattedTime}".Trim(' ', '•');
        ActiveMediaCaption = msg.Content.Caption;
        IsMediaViewerOpen = true;

        if (msg.Content.IsDownloaded)
        {
            if (IsActiveMediaImage)
            {
                ActiveMediaImageSource = msg.Content.LocalFilePath;
            }
            else if (IsActiveMediaVideo)
            {
                ActiveVideoSourceChanged?.Invoke(this, msg.Content.LocalFilePath);
            }
        }
        else
        {
            // Show thumbnail immediately while downloading
            if (IsActiveMediaImage && !string.IsNullOrEmpty(msg.Content.ThumbnailUrl))
            {
                ActiveMediaImageSource = msg.Content.ThumbnailUrl;
            }

            IsMediaDownloading = true;
            try
            {
                var result = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName);
                if (result.NeedsTelling && (ActiveMediaItem is null || ActiveMediaItem.Id == msg.Id))
                {
                    // Nothing to show: close the viewer and say why above the message box
                    // (UX-CHAT-34). Said too when the viewer was closed during the wait, as the
                    // chat's other downloads do; not over another photo the viewer now shows.
                    if (ActiveMediaItem?.Id == msg.Id) CloseMediaViewer();
                    MediaDownloadFailed?.Invoke(this, new MediaDownloadFailedEventArgs(msg, result.Failure));
                }
                var localPath = result.Path;
                if (!string.IsNullOrEmpty(localPath))
                {
                    msg.Content.LocalFilePath = localPath;
                    msg.Content.MediaUrl = localPath;

                    if (ActiveMediaItem?.Id == msg.Id)
                    {
                        if (IsActiveMediaImage)
                        {
                            ActiveMediaImageSource = localPath;
                        }
                        else if (IsActiveMediaVideo)
                        {
                            ActiveVideoSourceChanged?.Invoke(this, localPath);
                        }
                    }
                }
            }
            finally
            {
                IsMediaDownloading = false;
            }
        }
    }

    [RelayCommand]
    public void CloseMediaViewer()
    {
        // Stop the video first: closing unloads the viewer (x:Load), and a player stopped after
        // that kept playing its sound until it was cleaned up (2d retest 2).
        ActiveVideoSourceChanged?.Invoke(this, null);
        IsMediaViewerOpen = false;
        ActiveMediaItem = null;
        ActiveMediaImageSource = null;
        IsActiveMediaImage = false;
        IsActiveMediaVideo = false;
    }

    [RelayCommand]
    public async Task OpenActiveMediaInDefaultAppAsync()
    {
        if (ActiveMediaItem != null)
        {
            await OpenMessageInDefaultAppAsync(ActiveMediaItem);
        }
    }

    [RelayCommand]
    public async Task SaveActiveMediaAsAsync()
    {
        if (ActiveMediaItem != null)
        {
            await SaveMediaAsAsync(ActiveMediaItem);
        }
    }

    [RelayCommand]
    public async Task SaveMediaAsAsync(Message? msg)
    {
        if (msg == null || msg.Content == null) return;

        try
        {
            string? localPath = msg.Content.LocalFilePath;
            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
            {
                if (!BeginDownload(msg)) return;
                var result = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName);
                if (result.NeedsTelling) MediaDownloadFailed?.Invoke(this, new MediaDownloadFailedEventArgs(msg, result.Failure));
                localPath = result.Path;
                if (!string.IsNullOrEmpty(localPath))
                {
                    msg.Content.LocalFilePath = localPath;
                }
            }

            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
            {
                return;
            }

            var ext = Path.GetExtension(localPath).ToLowerInvariant();
            var picker = new Windows.Storage.Pickers.FileSavePicker();

            var app = (App)App.Current;
            if (app.MainWindow != null)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(app.MainWindow);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            }

            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads;
            var suggestedName = !string.IsNullOrWhiteSpace(msg.Content.FileName)
                ? Path.GetFileNameWithoutExtension(msg.Content.FileName)
                : Path.GetFileNameWithoutExtension(localPath);
            picker.SuggestedFileName = suggestedName;

            var extFilter = string.IsNullOrEmpty(ext) ? ".bin" : ext;
            var desc = extFilter switch
            {
                ".jpg" or ".jpeg" => "JPEG Image",
                ".png" => "PNG Image",
                ".webp" => "WebP Image",
                ".mp4" => "MP4 Video",
                ".pdf" => "PDF Document",
                ".docx" => "Word Document",
                _ => $"{extFilter.TrimStart('.').ToUpperInvariant()} File"
            };

            picker.FileTypeChoices.Add(desc, new List<string> { extFilter });

            var destFile = await picker.PickSaveFileAsync();
            if (destFile != null)
            {
                using (var inStream = File.OpenRead(localPath))
                using (var outStream = await destFile.OpenStreamForWriteAsync())
                {
                    outStream.SetLength(0);
                    await inStream.CopyToAsync(outStream);
                }

                // The saved copy came from the internet too (SEC-FILE-11).
                if (!string.IsNullOrEmpty(destFile.Path) && !MarkOfTheWeb.Apply(destFile.Path))
                {
                    _logger.LogWarning("Could not mark a saved file with Mark-of-the-Web");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving media failed for message {MessageId}", msg.Id);
            FileActionFailed?.Invoke(this, new FileActionFailedEventArgs(msg, FileAction.Save, FileFailureCauses.From(ex)));
        }
    }

    public async Task OpenMessageInDefaultAppAsync(Message? msg)
    {
        if (msg == null || msg.Content == null) return;

        string? filePath = msg.Content.LocalFilePath;
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
        {
            if (!BeginDownload(msg)) return;
            var result = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName);
            if (result.NeedsTelling) MediaDownloadFailed?.Invoke(this, new MediaDownloadFailedEventArgs(msg, result.Failure));
            filePath = result.Path;
            if (!string.IsNullOrEmpty(filePath))
            {
                msg.Content.LocalFilePath = filePath;
                msg.Content.MediaUrl = filePath;
            }
        }

        if (!string.IsNullOrEmpty(filePath) && System.IO.File.Exists(filePath))
        {
            await LaunchFileAsync(filePath);
        }
    }

    [RelayCommand]
    public async Task DownloadAndOpenDocumentAsync(Message? msg)
    {
        if (msg == null || msg.Content == null) return;

        if (msg.Content.IsDownloaded)
        {
            await LaunchFileAsync(msg.Content.LocalFilePath!);
            return;
        }

        if (msg.Content.IsDownloading)
        {
            return;
        }

        if (!BeginDownload(msg)) return;

        msg.Content.DownloadCts?.Cancel();
        msg.Content.DownloadCts?.Dispose();
        msg.Content.DownloadCts = new CancellationTokenSource();
        var ct = msg.Content.DownloadCts.Token;

        msg.Content.IsDownloading = true;
        msg.Content.DownloadProgress = 0.0;

        try
        {
            var result = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName, ct);
            var downloadedPath = result.Path;
            if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath))
            {
                _dispatcherService.Enqueue(async () =>
                {
                    msg.Content.LocalFilePath = downloadedPath;
                    msg.Content.DownloadProgress = 100.0;
                    msg.Content.IsDownloading = false;
                    await LaunchFileAsync(downloadedPath);
                });
            }
            else
            {
                _dispatcherService.Enqueue(() => EndFailedDownload(msg, result, ct));
            }
        }
        catch (OperationCanceledException)
        {
            _dispatcherService.Enqueue(() =>
            {
                msg.Content.IsDownloading = false;
                msg.Content.DownloadProgress = 0.0;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DownloadAndOpenDocumentAsync failed for {msg.Id}: {ex}");
            _dispatcherService.Enqueue(() => EndFailedDownload(msg, MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain), ct));
        }
    }

    [RelayCommand]
    public async Task DownloadMediaAsync(Message? msg)
    {
        if (msg?.Content == null || string.IsNullOrEmpty(msg.ChatId) || string.IsNullOrEmpty(msg.Id)) return;
        if (msg.Content.IsDownloaded || msg.Content.IsDownloading) return;
        if (!BeginDownload(msg)) return;

        msg.Content.DownloadCts?.Cancel();
        msg.Content.DownloadCts?.Dispose();
        msg.Content.DownloadCts = new CancellationTokenSource();
        var ct = msg.Content.DownloadCts.Token;

        msg.Content.IsDownloading = true;
        msg.Content.DownloadProgress = 0.0;

        try
        {
            var result = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName, ct);
            var downloadedPath = result.Path;
            if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath))
            {
                _dispatcherService.Enqueue(async () =>
                {
                    msg.Content.LocalFilePath = downloadedPath;
                    msg.Content.DownloadProgress = 100.0;
                    msg.Content.IsDownloading = false;

                    if (msg.Content.Type == MessageContentType.Video)
                    {
                        await EnsureVideoThumbnailAsync(msg.Content);
                    }

                    try
                    {
                        var repo = App.Current.Services.GetService<IMessageRepository>();
                        if (repo != null)
                        {
                            await repo.SaveAsync(msg);
                        }
                    }
                    catch { }
                });
            }
            else
            {
                _dispatcherService.Enqueue(() => EndFailedDownload(msg, result, ct));
            }
        }
        catch (OperationCanceledException)
        {
            _dispatcherService.Enqueue(() =>
            {
                msg.Content.IsDownloading = false;
                msg.Content.DownloadProgress = 0.0;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DownloadMediaAsync failed for {msg.Id}: {ex}");
            _dispatcherService.Enqueue(() => EndFailedDownload(msg, MediaDownloadResult.Failed(MediaDownloadFailure.TryAgain), ct));
        }
    }

    /// <summary>
    /// Raised on the UI thread when a download fails in a way the user is told about: WhatsApp
    /// and the phone no longer have the file, the phone didn't answer, or the phone's copy
    /// can't be opened (UX-CHAT-34). The page shows it in its error bar above the message box.
    /// </summary>
    public event EventHandler<MediaDownloadFailedEventArgs>? MediaDownloadFailed;

    /// <summary>
    /// Raised on the UI thread when a download the user asked for starts, or joins one already
    /// running, so the page closes an error bar about that file's last try (UX-CHAT-34). A
    /// download that ends well always started this way, so this covers its success too.
    /// </summary>
    public event EventHandler<Message>? MediaDownloadStarted;

    /// <summary>
    /// The first step of every download the user starts (UX-CHAT-34). A failure this session
    /// already knows another try would repeat is told at once, with no ring and no new request
    /// to the phone, and the download doesn't start (false). Otherwise the page hears that it
    /// starts (true).
    /// </summary>
    private bool BeginDownload(Message msg)
    {
        var known = _provider.KnownDownloadFailure(msg.Id);
        if (known != MediaDownloadFailure.None)
        {
            MediaDownloadFailed?.Invoke(this, new MediaDownloadFailedEventArgs(msg, known));
            return false;
        }
        MediaDownloadStarted?.Invoke(this, msg);
        return true;
    }

    /// <summary>
    /// Ends a download that brought no file. As on Android, the bubble goes back to its plain
    /// download button whatever the reason, so selecting it tries again. A file the phone no
    /// longer has, and a phone that didn't answer, also get a message (UX-CHAT-34, Ashish's
    /// retests, 2026-12-13).
    /// </summary>
    private void EndFailedDownload(Message msg, MediaDownloadResult result, CancellationToken ct)
    {
        msg.Content!.IsDownloading = false;
        msg.Content.DownloadProgress = 0.0;
        if (!ct.IsCancellationRequested && result.NeedsTelling)
        {
            MediaDownloadFailed?.Invoke(this, new MediaDownloadFailedEventArgs(msg, result.Failure));
        }
    }

    [RelayCommand]
    public void CancelDownload(Message? msg)
    {
        if (msg?.Content == null) return;
        try
        {
            msg.Content.DownloadCts?.Cancel();
        }
        catch { }
        msg.Content.IsDownloading = false;
        msg.Content.DownloadProgress = 0.0;
    }

    public async Task<string?> EnsureMediaDownloadedAsync(Message? msg)
    {
        if (msg?.Content == null) return null;

        if (!string.IsNullOrEmpty(msg.Content.LocalFilePath) && File.Exists(msg.Content.LocalFilePath))
        {
            return msg.Content.LocalFilePath;
        }

        if (!msg.Content.IsDownloading)
        {
            await DownloadMediaAsync(msg);
        }

        int waitedMs = 0;
        while (msg.Content.IsDownloading && waitedMs < 60000)
        {
            await Task.Delay(100);
            waitedMs += 100;
        }

        // Allow UI dispatcher to finish setting LocalFilePath
        await Task.Delay(50);

        if (!string.IsNullOrEmpty(msg.Content.LocalFilePath) && File.Exists(msg.Content.LocalFilePath))
        {
            return msg.Content.LocalFilePath;
        }

        return null;
    }

    [RelayCommand]
    public void CancelDocumentDownload(Message? msg) => CancelDownload(msg);

    /// <summary>
    /// Opens a received file through <see cref="Helpers.ReceivedFileLauncher"/>
    /// (SEC-FILE-01 to SEC-FILE-03, SEC-FILE-06). Dangerous types raise
    /// <see cref="DangerousFileBlocked"/> instead of opening.
    /// </summary>
    private async Task LaunchFileAsync(string filePath)
    {
        var result = await Helpers.ReceivedFileLauncher.LaunchAsync(filePath, _logger);
        if (result == Helpers.ReceivedFileLaunchResult.Blocked)
        {
            DangerousFileBlocked?.Invoke(this, filePath);
        }
        else if (result == Helpers.ReceivedFileLaunchResult.Failed)
        {
            // Not NotOpened: that is "Open with" closed without an app, the user's own choice.
            var msg = Messages.FirstOrDefault(m => m.Content?.LocalFilePath == filePath);
            FileActionFailed?.Invoke(this, new FileActionFailedEventArgs(msg, FileAction.Open, FileFailureCause.Other));
        }
    }

    public Task<bool> ShowFileInFolderAsync(string filePath) =>
        Helpers.ReceivedFileLauncher.ShowInFolderAsync(filePath, _logger);

    private Windows.Media.Playback.MediaPlayer? _audioPlayer;
    private MessageContent? _currentlyPlayingContent;

    public async Task PlayAudioAsync(Message? msg)
    {
        if (msg?.Content == null) return;
        if (!msg.Content.IsDownloaded)
        {
            await DownloadMediaAsync(msg);
            return;
        }

        if (string.IsNullOrEmpty(msg.Content.LocalFilePath) || !File.Exists(msg.Content.LocalFilePath))
            return;

        // Toggle pause/play if same track
        if (_currentlyPlayingContent == msg.Content && _audioPlayer != null)
        {
            if (msg.Content.IsPlaying)
            {
                _audioPlayer.Pause();
                msg.Content.IsPlaying = false;
            }
            else
            {
                _audioPlayer.Play();
                msg.Content.IsPlaying = true;
            }
            return;
        }

        // Switching track: reset previous
        if (_currentlyPlayingContent != null)
        {
            _currentlyPlayingContent.IsPlaying = false;
            _currentlyPlayingContent.PlaybackProgress = 0;
            _currentlyPlayingContent.PlaybackTimeText = null;
            _currentlyPlayingContent = null;
        }

        try
        {
            _audioPlayer?.Dispose();
            _audioPlayer = new Windows.Media.Playback.MediaPlayer();
            _currentlyPlayingContent = msg.Content;
            msg.Content.IsPlaying = true;
            msg.Content.PlaybackProgress = 0;

            var startProgress = msg.Content.PlaybackProgress;
            _audioPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(msg.Content.LocalFilePath));
            if (startProgress > 0)
            {
                void OnMediaOpened(Windows.Media.Playback.MediaPlayer p, object _)
                {
                    p.MediaOpened -= OnMediaOpened;
                    var dur = p.PlaybackSession.NaturalDuration;
                    if (dur.TotalSeconds > 0)
                    {
                        p.PlaybackSession.Position = TimeSpan.FromSeconds((startProgress / 100.0) * dur.TotalSeconds);
                    }
                }
                _audioPlayer.MediaOpened += OnMediaOpened;
            }
            _audioPlayer.PlaybackSession.PositionChanged += (session, _) =>
            {
                _dispatcherService.Enqueue(() =>
                {
                    if (_currentlyPlayingContent == msg.Content)
                    {
                        var dur = session.NaturalDuration.TotalSeconds;
                        var pos = session.Position.TotalSeconds;
                        if (dur > 0)
                        {
                            msg.Content.PlaybackProgress = Math.Clamp((pos / dur) * 100.0, 0, 100);
                            msg.Content.PlaybackTimeText = $"{session.Position:mm\\:ss}";
                        }
                    }
                });
            };
            _audioPlayer.MediaEnded += (_, _) =>
            {
                _dispatcherService.Enqueue(() =>
                {
                    if (_currentlyPlayingContent == msg.Content)
                    {
                        msg.Content.IsPlaying = false;
                        msg.Content.PlaybackProgress = 0;
                        msg.Content.PlaybackTimeText = null;
                        _currentlyPlayingContent = null;
                    }
                });
            };
            _audioPlayer.Play();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"PlayAudioAsync failed: {ex.Message}");
            msg.Content.IsPlaying = false;
            _currentlyPlayingContent = null;
            await LaunchFileAsync(msg.Content.LocalFilePath);
        }
    }

    public void SeekAudio(MessageContent? content, double percent)
    {
        if (content == null) return;
        percent = Math.Clamp(percent, 0, 100);
        content.PlaybackProgress = percent;

        if (_currentlyPlayingContent == content && _audioPlayer != null)
        {
            var dur = _audioPlayer.PlaybackSession.NaturalDuration;
            if (dur.TotalSeconds > 0)
            {
                var targetPos = TimeSpan.FromSeconds((percent / 100.0) * dur.TotalSeconds);
                _audioPlayer.PlaybackSession.Position = targetPos;
                content.PlaybackTimeText = $"{targetPos:mm\\:ss}";
            }
        }
    }

    public static async Task EnsureVideoThumbnailAsync(MessageContent? content)
    {
        if (content == null || string.IsNullOrEmpty(content.LocalFilePath) || !File.Exists(content.LocalFilePath))
            return;

        if (!string.IsNullOrEmpty(content.ThumbnailUrl) &&
            !content.ThumbnailUrl.StartsWith("data:image", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(content.ThumbnailUrl))
        {
            return;
        }

        // In the app's own storage, never beside the user's video (People.Core.Helpers.VideoThumbnailCache).
        var thumbPath = People.Core.Helpers.VideoThumbnailCache.PathFor(content.LocalFilePath);
        if (File.Exists(thumbPath) && new FileInfo(thumbPath).Length > 0)
        {
            content.ThumbnailUrl = thumbPath;
            return;
        }

        _ = Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                acquired = await _thumbSemaphore.WaitAsync(100);
                if (!acquired) return;

                if (File.Exists(thumbPath) && new FileInfo(thumbPath).Length > 0)
                {
                    var dispatcher = App.Current.Services.GetService<IDispatcherService>();
                    if (dispatcher != null)
                        dispatcher.Enqueue(() => content.ThumbnailUrl = thumbPath);
                    else
                        content.ThumbnailUrl = thumbPath;
                    return;
                }

                Directory.CreateDirectory(People.Core.Helpers.VideoThumbnailCache.Root);
                var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(content.LocalFilePath);

                // 1. Primary: Extract an exact video frame via Windows Media Composition
                try
                {
                    var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(storageFile);
                    var composition = new Windows.Media.Editing.MediaComposition();
                    composition.Clips.Add(clip);
                    using var imageStream = await composition.GetThumbnailAsync(
                        TimeSpan.FromMilliseconds(200),
                        320,
                        0,
                        Windows.Media.Editing.VideoFramePrecision.NearestFrame);

                    if (imageStream != null && imageStream.Size > 0)
                    {
                        using var fileStream = File.Create(thumbPath);
                        using var readStream = imageStream.AsStreamForRead();
                        await readStream.CopyToAsync(fileStream);
                        var dispatcher = App.Current.Services.GetService<IDispatcherService>();
                        if (dispatcher != null)
                            dispatcher.Enqueue(() => content.ThumbnailUrl = thumbPath);
                        else
                            content.ThumbnailUrl = thumbPath;
                        return;
                    }
                }
                catch { }

                // 2. Fallback: Shell thumbnail
                using var thumb = await storageFile.GetThumbnailAsync(
                    Windows.Storage.FileProperties.ThumbnailMode.VideosView,
                    320,
                    Windows.Storage.FileProperties.ThumbnailOptions.UseCurrentScale);

                if (thumb != null && thumb.Size > 0)
                {
                    using var fileStream = File.Create(thumbPath);
                    using var readStream = thumb.AsStreamForRead();
                    await readStream.CopyToAsync(fileStream);
                    var dispatcher = App.Current.Services.GetService<IDispatcherService>();
                    if (dispatcher != null)
                        dispatcher.Enqueue(() => content.ThumbnailUrl = thumbPath);
                    else
                        content.ThumbnailUrl = thumbPath;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"EnsureVideoThumbnailAsync failed: {ex.Message}");
            }
            finally
            {
                if (acquired)
                {
                    _thumbSemaphore.Release();
                }
            }
        });
    }

    public async Task SendDocumentFileAsync(string filePath)
    {
        // The chat is read once, here: everything after an await uses this one (pitfalls).
        if (CurrentChat is not { } chat) return;
        await SendDocumentToAsync(chat, filePath, fileName: null);
    }

    /// <param name="fileName">The name the other side sees; the file's own name when null.</param>
    private async Task<bool> SendDocumentToAsync(Chat chat, string filePath, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

        var fi = new FileInfo(filePath);
        var content = new MessageContent
        {
            Type = MessageContentType.Document,
            LocalFilePath = filePath,
            FileName = string.IsNullOrWhiteSpace(fileName) ? fi.Name : fileName,
            FileSize = fi.Length,
            Text = string.Empty
        };

        await SendCustomMessageAsync(chat, content);
        return true;
    }

    /// <summary>Whether a file from the photos and videos picker is sent as a video or a photo.</summary>
    public static MessageContentType MediaTypeForFile(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm"
            ? MessageContentType.Video
            : MessageContentType.Image;
    }

    /// <summary>
    /// UX-CHAT-33: checks a file the user attached against the network's size limits before
    /// anything is sent or uploaded. <c>LimitBytes</c> is the limit that was exceeded (the
    /// document limit for <see cref="AttachmentSizeCheck.TooLarge"/>).
    /// </summary>
    public async Task<(AttachmentSizeCheck Check, long FileBytes, long LimitBytes)> CheckAttachmentSizeAsync(
        string filePath, MessageContentType type)
    {
        long size;
        try
        {
            size = new FileInfo(filePath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The send path reports a file it can't read.
            return (AttachmentSizeCheck.Fits, 0, 0);
        }

        MediaSizeLimits limits;
        try
        {
            limits = await _provider.GetMediaSizeLimitsAsync();
        }
        catch (Exception ex)
        {
            // The bridge refuses an oversized file before uploading it (WA_ERR_TOO_LARGE), so
            // letting the send go ahead can't start an upload that never ends.
            System.Diagnostics.Debug.WriteLine($"GetMediaSizeLimitsAsync failed: {ex.Message}");
            return (AttachmentSizeCheck.Fits, size, 0);
        }

        var check = limits.Check(type, size);
        var limit = check == AttachmentSizeCheck.TooLarge ? limits.DocumentBytes : limits.ForType(type);
        return (check, size, limit);
    }

    public async Task SendMediaFileAsync(string filePath, string? caption = null)
    {
        if (CurrentChat is not { } chat) return;
        await SendMediaToAsync(chat, filePath, caption);
    }

    private async Task<bool> SendMediaToAsync(Chat chat, string filePath, string? caption)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

        var fi = new FileInfo(filePath);
        bool isVideo = MediaTypeForFile(filePath) == MessageContentType.Video;
        var normalizedCaption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
        var content = new MessageContent
        {
            Type = isVideo ? MessageContentType.Video : MessageContentType.Image,
            LocalFilePath = filePath,
            FileName = fi.Name,
            FileSize = fi.Length,
            ThumbnailUrl = isVideo ? null : filePath,
            Caption = normalizedCaption,
            Text = string.Empty
        };

        if (isVideo)
        {
            await EnsureVideoThumbnailAsync(content);
        }

        // Part 2e (F-MED-13): the preview, size and length the phone shows before downloading.
        // Read while the bubble is already on screen; the send waits for them (at most
        // MediaSendDetailsReader.Deadline) so the stored and sent message carry them.
        await SendCustomMessageAsync(chat, content, People.Helpers.MediaSendDetailsReader.ReadIntoAsync(content));
        return true;
    }

    public async Task SendAudioFileAsync(string filePath)
    {
        if (CurrentChat is not { } chat) return;
        await SendAudioToAsync(chat, filePath, durationSeconds: null);
    }

    private async Task<bool> SendAudioToAsync(Chat chat, string filePath, int? durationSeconds)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

        var fi = new FileInfo(filePath);
        var content = new MessageContent
        {
            Type = MessageContentType.Audio,
            LocalFilePath = filePath,
            FileName = fi.Name,
            FileSize = fi.Length,
            DurationSeconds = durationSeconds,
            Text = string.Empty
        };

        await SendCustomMessageAsync(chat, content);
        return true;
    }

    public async Task ReactToMessageAsync(Message? message, string emoji)
    {
        if (CurrentChat == null || message == null || string.IsNullOrWhiteSpace(message.Id)) return;

        var currentReaction = message.UserReaction;
        string targetEmoji = emoji;
        if (currentReaction != null && currentReaction.Emoji == emoji)
        {
            // Clicking same reaction removes it
            targetEmoji = string.Empty;
        }

        var previousReactions = new List<MessageReaction>(message.Reactions);
        message.SetUserReaction("me", "You", isFromMe: true, targetEmoji);

        try
        {
            var repo = App.Current.Services.GetService<IMessageRepository>();
            if (repo != null) await repo.SaveAsync(message);

            await _provider.SendReactionAsync(CurrentChat.Id, message.Id, targetEmoji);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to send reaction {targetEmoji} for message {message.Id}: {ex}");
            message.Reactions = previousReactions;
            var repo = App.Current.Services.GetService<IMessageRepository>();
            if (repo != null) await repo.SaveAsync(message);
        }
    }

    /// <summary>
    /// Sends <paramref name="content"/> to <paramref name="chat"/>, which need not be the open chat
    /// (forwarding, UX-CHAT-42). The bubble is added only when it is.
    /// </summary>
    /// <param name="beforeSend">
    /// Work on <paramref name="content"/> that must finish before the provider commits and sends it
    /// (the media details of part 2e). The bubble shows first; it never throws.
    /// </param>
    private async Task SendCustomMessageAsync(Chat chat, MessageContent content, Task? beforeSend = null)
    {
        // REL-SEND-01: the WhatsApp ID first; the provider commits the message under it.
        var pendingId = _provider.CreateMessageId();
        var pendingMsg = new Message
        {
            Id = pendingId,
            ChatId = chat.Id,
            PlatformId = chat.PlatformId,
            Content = content,
            Timestamp = DateTimeOffset.UtcNow,
            Status = MessageStatus.Sending,
            SenderId = "me",
            IsOutgoing = true
        };

        if (CurrentChat is { } open && ChatIdsMatch(open.Id, chat.Id))
        {
            Messages.Add(pendingMsg);
            RecalculateDateSeparators();
            UpdateChatDateString();
        }
        chat.LastMessage = pendingMsg;
        chat.LastMessageTime = pendingMsg.Timestamp;

        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        if (chatListVm != null)
        {
            if (!chatListVm.Chats.Any(c => ChatIdsMatch(c.Id, chat.Id)))
            {
                chatListVm.Chats.Insert(0, chat);
            }
            else
            {
                chatListVm.SortChatsInPlace();
            }
        }

        try
        {
            // The provider commits the message itself before sending it (REL-SEND-01).
            var chatRepo = App.Current.Services.GetService<IChatRepository>();
            if (chatRepo != null) await chatRepo.SaveAsync(chat);
        }
        catch { }

        if (beforeSend != null)
        {
            await beforeSend;
        }

        try
        {
            var sentMsg = await _provider.SendMessageAsync(chat.Id, content, pendingMsg.Id);
            _dispatcherService.Enqueue(() =>
            {
                var existing = Messages.FirstOrDefault(m => m.Id == pendingId);
                if (existing != null)
                {
                    ApplySendResult(existing, sentMsg);
                }
                chat.RefreshLastMessagePreview();
                RecalculateDateSeparators();
                UpdateChatDateString();
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to send message: {ex}");
            _dispatcherService.Enqueue(() =>
            {
                var existing = Messages.FirstOrDefault(m => m.Id == pendingId);
                if (existing != null && MessageStatusRules.CanTransition(existing.Status, MessageStatus.Failed))
                {
                    existing.Status = MessageStatus.Failed;
                }
            });
        }
    }

    [RelayCommand]
    public async Task DeleteMessageAsync(Message? msg)
    {
        await DeleteMessageAsync(msg, false);
    }

    /// <summary>
    /// The content of a message deleted for everyone. It replaces the old content rather than
    /// changing it in place: the bubble picks its photo, video, file or text section from
    /// <see cref="Message.IsVideoContent"/> and the like, which only update when
    /// <see cref="Message.Content"/> is set. A video deleted for everyone kept its video section
    /// under "You deleted this message" until the chat was reopened (Ashish, 2026-12-12).
    /// </summary>
    private static MessageContent RevokedContent(string text) => new()
    {
        Type = MessageContentType.Text,
        Text = text,
        IsRevoked = true,
    };

    public async Task DeleteMessageAsync(Message? msg, bool forEveryone)
    {
        if (msg == null) return;

        if (forEveryone)
        {
            // "Delete for everyone": retain the bubble in-place as a revoked message
            msg.Content = RevokedContent(msg.IsOutgoing ? "You deleted this message" : "This message was deleted");
            msg.QuotedText = null;
            msg.QuotedSender = null;
            msg.QuotedMessageId = null;
            msg.QuotedParticipant = null;
            msg.Reactions = new List<MessageReaction>();
            msg.IsEdited = false;
            msg.NotifyReactionPropertiesChanged();

            if (CurrentChat != null && CurrentChat.LastMessage?.Id == msg.Id)
            {
                CurrentChat.LastMessage = msg;
                // Usually the same message object, so setting it raises nothing: the chat list's
                // preview must be told, or it keeps "You: 🎥 Video" (Ashish, 2026-12-12).
                CurrentChat.RefreshLastMessagePreview();
                var listedChat = App.Current.Services.GetService<ChatListViewModel>()?.Chats
                    .FirstOrDefault(c => c.Id == CurrentChat.Id);
                if (listedChat != null && !ReferenceEquals(listedChat, CurrentChat) && listedChat.LastMessage?.Id == msg.Id)
                {
                    listedChat.LastMessage = msg;
                    listedChat.RefreshLastMessagePreview();
                }
                var chatRepo = App.Current.Services.GetService<IChatRepository>();
                if (chatRepo != null)
                {
                    _ = Task.Run(async () =>
                    {
                        try { await chatRepo.SaveAsync(CurrentChat); } catch { }
                    });
                }
            }

            var messageRepo = App.Current.Services.GetService<IMessageRepository>();
            if (messageRepo != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await messageRepo.SaveAsync(msg); } catch { }
                });
            }

            if (_provider != null && CurrentChat != null && !string.IsNullOrEmpty(msg.Id))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _provider.DeleteMessageAsync(CurrentChat.Id, msg.Id, true);
                    }
                    catch { }
                });
            }
        }
        else
        {
            // "Delete for me": remove from local view and local SQLite storage
            _deletedMessages.Add(msg.Id);
            if (RemoveDeletedBubble(msg) && CurrentChat != null)
            {
                var chatRepo = App.Current.Services.GetService<IChatRepository>();
                if (chatRepo != null)
                {
                    _ = Task.Run(async () =>
                    {
                        try { await chatRepo.SaveAsync(CurrentChat); } catch { }
                    });
                }
            }

            var messageRepo = App.Current.Services.GetService<IMessageRepository>();
            if (messageRepo != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await messageRepo.DeleteAsync(msg.Id); } catch { }
                });
            }

            if (_provider != null && CurrentChat != null && !string.IsNullOrEmpty(msg.Id))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _provider.DeleteMessageAsync(CurrentChat.Id, msg.Id, false);
                    }
                    catch { }
                });
            }
        }
    }

    /// <summary>
    /// Takes a message deleted for the user out of the open chat, and moves the chat's preview to
    /// the message before it. True when it was the preview.
    /// </summary>
    private bool RemoveDeletedBubble(Message msg)
    {
        Messages.Remove(msg);
        RecalculateDateSeparators();
        UpdateChatDateString();

        if (CurrentChat == null || CurrentChat.LastMessage?.Id != msg.Id) return false;
        CurrentChat.LastMessage = Messages.LastOrDefault();
        CurrentChat.LastMessageTime = CurrentChat.LastMessage?.Timestamp ?? DateTimeOffset.MinValue;
        return true;
    }

    /// <summary>
    /// Deleted for the user on another device (F-SYNC-07), or the echo of a delete made here, whose
    /// bubble is already gone. The provider takes it out of the stores.
    /// </summary>
    private void OnMessageDeleted(object? sender, (string ChatId, string MessageId) e) =>
        _dispatcherService.Enqueue(() =>
        {
            if (Messages.FirstOrDefault(m => m.Id == e.MessageId) is { } bubble) RemoveDeletedBubble(bubble);
        });

    /// <summary>
    /// Forwards <paramref name="sourceMsg"/> to <paramref name="targetChat"/> (UX-CHAT-42). It goes
    /// to that chat whichever chat is open; a bubble shows only if it is the open chat. Returns
    /// false when nothing was sent: a photo, video, voice message or file that couldn't be
    /// downloaded first (its bubble shows why, UX-CHAT-34), or an empty message.
    /// </summary>
    /// <remarks>
    /// Before 2026-12-16 a forwarded photo, video, voice message or file went to the open chat
    /// instead (UI/UX audit 2026-12-15, item 0): it called the composer's send methods, which send
    /// to <see cref="CurrentChat"/>, and left a second bubble stuck at "Sending" when the chosen
    /// chat was the open one. Captions now go with the photo or video, as on the phone.
    /// </remarks>
    public async Task<bool> ForwardMessageAsync(Message sourceMsg, Chat targetChat)
    {
        if (sourceMsg?.Content is not { } source || targetChat == null) return false;

        if (source.IsImage || source.IsVideo || source.IsAudio || source.IsDocument)
        {
            var localPath = await EnsureMediaDownloadedAsync(sourceMsg);
            if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath)) return false;
            source.LocalFilePath = localPath;

            if (source.IsImage || source.IsVideo)
                return await SendMediaToAsync(targetChat, localPath, source.Caption);
            if (source.IsAudio)
                return await SendAudioToAsync(targetChat, localPath, source.DurationSeconds);
            return await SendDocumentToAsync(targetChat, localPath, source.FileName);
        }

        if (string.IsNullOrWhiteSpace(source.Text)) return false;
        await SendCustomMessageAsync(targetChat, new MessageContent
        {
            Type = MessageContentType.Text,
            Text = source.Text,
        });
        return true;
    }
}
