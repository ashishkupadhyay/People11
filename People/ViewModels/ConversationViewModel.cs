using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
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

    public ConversationViewModel(IMessagingProvider provider, IDispatcherService dispatcherService)
    {
        _provider = provider;
        _dispatcherService = dispatcherService;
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
            waProvider.HistoryMessagesUpdated += OnHistoryMessagesUpdated;
            waProvider.ChatPictureUpdated += OnChatPictureUpdated;
        }
        Messages.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null && CurrentChat != null)
            {
                bool isGroup = CurrentChat.IsGroup;
                foreach (Message m in args.NewItems)
                {
                    m.IsGroupChat = isGroup;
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

    public event EventHandler<Message>? OlderMessagesLoaded;
    private CancellationTokenSource? _loadChatCts;
    private int _consecutiveEmptyOlderLoads;
    private static readonly SemaphoreSlim _thumbSemaphore = new(1, 1);
    private static readonly SemaphoreSlim _groupAvatarSemaphore = new(3, 3);
    private readonly HashSet<string> _requestedGroupAvatarKeys = new(StringComparer.OrdinalIgnoreCase);
    private sealed record ParticipantMetadata(string? DisplayName, string? PhoneNumber, string? CachedPicture, bool IsNameResolved);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ParticipantMetadata> _groupParticipantCache = new(StringComparer.OrdinalIgnoreCase);
    private int _participantEnrichGeneration;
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
        CancelLoading();
        _loadChatCts = new CancellationTokenSource();
        var token = _loadChatCts.Token;

        _requestedGroupAvatarKeys.Clear();
        Interlocked.Increment(ref _participantEnrichGeneration);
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

        _consecutiveEmptyOlderLoads = 0;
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
                                PreEnrichGroupMessagesOnBackground(chat.Id, orderedDb, waDbProvider, token);
                            }
                            _dispatcherService.Enqueue(() =>
                            {
                                if (token.IsCancellationRequested || CurrentChat?.Id != chat.Id) return;

                                Messages.Clear();
                                foreach (var m in orderedDb)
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
                                if (!initialLoadedFired)
                                {
                                    initialLoadedFired = true;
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

                _dispatcherService.Enqueue(() =>
                {
                    if (token.IsCancellationRequested || CurrentChat?.Id != chat.Id) return;

                    if (Messages.Count == 0)
                    {
                        foreach (var msg in msgs)
                        {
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
                            var existing = Messages.FirstOrDefault(m => m.Id == msg.Id ||
                                (m.IsOutgoing && m.Status == MessageStatus.Sending && m.Content?.Text == msg.Content?.Text));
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

        try
        {
            var older = await _provider.GetOlderMessagesAsync(
                targetChatId, 
                25, 
                anchor?.Timestamp, 
                anchor?.Id, 
                anchor?.IsOutgoing ?? false);

            _dispatcherService.Enqueue(() =>
            {
                if (CurrentChat?.Id != targetChatId)
                {
                    IsLoadingOlder = false;
                    return;
                }

                if (older.Count == 0)
                {
                    _consecutiveEmptyOlderLoads++;
                    if (_consecutiveEmptyOlderLoads >= 2)
                    {
                        HasMoreOlderMessages = false;
                    }
                }
                else
                {
                    _consecutiveEmptyOlderLoads = 0;
                }

                bool addedAny = false;
                foreach (var msg in older)
                {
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

    [RelayCommand]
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
        var pendingId = "pending_" + Guid.NewGuid().ToString("N");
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
                if (sentMsg.Id != pendingId)
                {
                    existing.Id = sentMsg.Id;
                }
                existing.Status = sentMsg.Status;
                existing.Timestamp = sentMsg.Timestamp;
            }
            else if (!Messages.Any(m => m.Id == sentMsg.Id))
            {
                Messages.Add(sentMsg);
            }
            RecalculateDateSeparators();
            UpdateChatDateString();
        });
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

        _dispatcherService.Enqueue(() =>
        {
            if (CurrentChat == null || !ChatIdsMatch(CurrentChat.Id, targetChatId)) return;

            bool hadFewMessages = Messages.Count <= 2;
            var anchor = Messages.FirstOrDefault();
            bool anyAdded = false;
            bool anyMetadataChanged = false;

            foreach (var msg in msgs)
            {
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
                _consecutiveEmptyOlderLoads = 0;
                HasMoreOlderMessages = true;
                RecalculateDateSeparators();
                UpdateChatDateString();
                UpdateSenderPushName();

                if (hadFewMessages)
                {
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

                    // Check if there is an outgoing pending message matching this sent message
                    if (msg.IsOutgoing)
                    {
                        var pendingMatch = Messages.FirstOrDefault(m => m.IsOutgoing &&
                            (m.Status == MessageStatus.Sending || m.Id.StartsWith("pending_")) &&
                            m.Content?.Text == msg.Content?.Text);
                        if (pendingMatch != null)
                        {
                            pendingMatch.Id = msg.Id;
                            pendingMatch.Status = msg.Status;
                            pendingMatch.Timestamp = msg.Timestamp;
                            continue;
                        }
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
                var existing = Messages.FirstOrDefault(m => m.Id == e.Message.Id ||
                    (m.IsOutgoing && e.Message.IsOutgoing &&
                     (m.Status == MessageStatus.Sending || m.Id.StartsWith("pending_")) &&
                     Math.Abs((e.Message.Timestamp - m.Timestamp).TotalSeconds) <= 120 &&
                     (m.Content?.Text == e.Message.Content?.Text || (m.Content?.Type != MessageContentType.Text && m.Content?.Type == e.Message.Content?.Type))));
                if (existing != null)
                {
                    existing.Id = e.Message.Id;
                    if (e.Message.Status > existing.Status)
                    {
                        existing.Status = e.Message.Status;
                    }
                    if (e.Message.IsRevoked)
                    {
                        existing.IsRevoked = true;
                        existing.Content.IsRevoked = true;
                        existing.Content.Type = MessageContentType.Text;
                        existing.Content.Text = e.Message.Content?.Text ?? (existing.IsOutgoing ? "You deleted this message" : "This message was deleted");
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
                        Messages.Add(e.Message);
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
        if (incoming.Status > existing.Status)
        {
            existing.Status = incoming.Status;
        }
        if (!incoming.IsOutgoing &&
            (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.SenderName, incoming.SenderName) ||
             (incoming.SenderName == null && !string.IsNullOrEmpty(incoming.SenderPhoneNumber) && IsPlaceholderContactName(existing.SenderName))))
        {
            existing.SenderName = incoming.SenderName;
            nameChanged = true;
        }
        if (!incoming.IsOutgoing && !string.Equals(existing.SenderPhoneNumber, incoming.SenderPhoneNumber, StringComparison.Ordinal))
        {
            if (People.Core.Helpers.ContactNameHelper.GetNameRank(existing.SenderName) == People.Core.Helpers.ContactNameHelper.RankSavedName)
            {
                existing.SenderPhoneNumber = null;
            }
            else if (!string.IsNullOrEmpty(incoming.SenderPhoneNumber))
            {
                existing.SenderPhoneNumber = incoming.SenderPhoneNumber;
            }
        }
        if (string.IsNullOrWhiteSpace(existing.SenderPictureUrl) && !string.IsNullOrWhiteSpace(incoming.SenderPictureUrl))
        {
            existing.SenderPictureUrl = incoming.SenderPictureUrl;
        }
        if (People.Core.Helpers.ContactNameHelper.ShouldUpgradeName(existing.QuotedSender, incoming.QuotedSender) ||
            (incoming.QuotedSender == null && !string.IsNullOrEmpty(incoming.QuotedSenderPhoneNumber) && IsPlaceholderContactName(existing.QuotedSender)))
        {
            existing.QuotedSender = incoming.QuotedSender;
            nameChanged = true;
        }
        if (!string.Equals(existing.QuotedSenderPhoneNumber, incoming.QuotedSenderPhoneNumber, StringComparison.Ordinal))
        {
            if (People.Core.Helpers.ContactNameHelper.GetNameRank(existing.QuotedSender) == People.Core.Helpers.ContactNameHelper.RankSavedName)
            {
                existing.QuotedSenderPhoneNumber = null;
            }
            else if (!string.IsNullOrEmpty(incoming.QuotedSenderPhoneNumber))
            {
                existing.QuotedSenderPhoneNumber = incoming.QuotedSenderPhoneNumber;
            }
        }
        if (string.IsNullOrWhiteSpace(existing.QuotedParticipant) && !string.IsNullOrWhiteSpace(incoming.QuotedParticipant))
        {
            existing.QuotedParticipant = incoming.QuotedParticipant;
        }
        if (incoming.Content != null &&
            (existing.Content == null ||
             (existing.Content.Type == MessageContentType.Text && incoming.Content.Type != MessageContentType.Text) ||
             (string.IsNullOrEmpty(existing.Content.ThumbnailUrl) && !string.IsNullOrEmpty(incoming.Content.ThumbnailUrl))))
        {
            existing.Content = incoming.Content;
        }
        MergeReactionsIfChanged(existing, incoming);
        return nameChanged;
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
        if (CurrentChat?.IsGroup != true || Messages.Count == 0)
            return;

        var waProvider = _provider as IWhatsAppProvider;
        var chatListVmSync = App.Current.Services.GetService<ChatListViewModel>();
        var missingToResolve = new Dictionary<string, (string RawId, string? ExistingName, bool IncludePic)>(StringComparer.OrdinalIgnoreCase);
        List<(string ColorKey, string SenderId)>? avatarsToFetch = null;

        foreach (var msg in Messages)
        {
            if (msg.IsSystemNotice) continue;

            if (!msg.IsOutgoing && !string.IsNullOrWhiteSpace(msg.SenderId))
            {
                var senderKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(msg.SenderId);
                if (_groupParticipantCache.TryGetValue(senderKey, out var info))
                {
                    if (info.IsNameResolved)
                    {
                        if (!string.IsNullOrWhiteSpace(info.DisplayName))
                        {
                            msg.SenderName = info.DisplayName;
                        }
                        msg.SenderPhoneNumber = info.PhoneNumber;
                    }
                    else
                    {
                        // Cached phone-only fallback: never overwrite an already valid ~PushName; queue upgrade check
                        if ((string.IsNullOrWhiteSpace(msg.SenderName) || IsPlaceholderContactName(msg.SenderName)) &&
                            !string.IsNullOrWhiteSpace(info.DisplayName))
                        {
                            msg.SenderName = info.DisplayName;
                            msg.SenderPhoneNumber = info.PhoneNumber;
                        }
                        else if (IsValidPushNameCandidate(msg.SenderName))
                        {
                            msg.SenderPhoneNumber = info.PhoneNumber;
                        }
                        else
                        {
                            if (IsPlaceholderContactName(msg.SenderName))
                            {
                                msg.SenderName = null;
                            }
                            if (string.IsNullOrWhiteSpace(msg.SenderPhoneNumber) && !string.IsNullOrWhiteSpace(info.PhoneNumber))
                            {
                                msg.SenderPhoneNumber = info.PhoneNumber;
                            }
                        }

                        if (!missingToResolve.ContainsKey(senderKey) || IsValidPushNameCandidate(msg.SenderName))
                        {
                            missingToResolve[senderKey] = (msg.SenderId, msg.SenderName, false);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(info.CachedPicture))
                    {
                        msg.SenderPictureUrl = info.CachedPicture;
                    }
                    else if (waProvider != null &&
                             !string.IsNullOrEmpty(senderKey) &&
                             !msg.SenderId.Equals("peer", StringComparison.OrdinalIgnoreCase) &&
                             _requestedGroupAvatarKeys.Add(senderKey))
                    {
                        avatarsToFetch ??= new List<(string, string)>();
                        avatarsToFetch.Add((senderKey, msg.SenderId));
                    }
                }
                else
                {
                    ApplyInstantParticipantFallback(msg, chatListVmSync);
                    if (!missingToResolve.TryGetValue(senderKey, out var req))
                    {
                        missingToResolve[senderKey] = (msg.SenderId, msg.SenderName, true);
                    }
                    else if ((string.IsNullOrWhiteSpace(req.ExistingName) || IsPlaceholderContactName(req.ExistingName)) &&
                             !string.IsNullOrWhiteSpace(msg.SenderName))
                    {
                        missingToResolve[senderKey] = (req.RawId, msg.SenderName, true);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(msg.QuotedText) &&
                !string.IsNullOrWhiteSpace(msg.QuotedParticipant) &&
                !msg.QuotedParticipant.Equals("me", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(msg.QuotedSender, "You", StringComparison.OrdinalIgnoreCase))
            {
                var quoteKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(msg.QuotedParticipant);
                if (_groupParticipantCache.TryGetValue(quoteKey, out var qInfo))
                {
                    if (qInfo.IsNameResolved)
                    {
                        if (!string.IsNullOrWhiteSpace(qInfo.DisplayName))
                        {
                            msg.QuotedSender = qInfo.DisplayName;
                        }
                        msg.QuotedSenderPhoneNumber = qInfo.PhoneNumber;
                    }
                    else
                    {
                        if ((string.IsNullOrWhiteSpace(msg.QuotedSender) || IsPlaceholderContactName(msg.QuotedSender)) &&
                            !string.IsNullOrWhiteSpace(qInfo.DisplayName))
                        {
                            msg.QuotedSender = qInfo.DisplayName;
                            msg.QuotedSenderPhoneNumber = qInfo.PhoneNumber;
                        }
                        else if (IsValidPushNameCandidate(msg.QuotedSender))
                        {
                            msg.QuotedSenderPhoneNumber = qInfo.PhoneNumber;
                        }
                        else
                        {
                            if (IsPlaceholderContactName(msg.QuotedSender))
                            {
                                msg.QuotedSender = null;
                            }
                            if (string.IsNullOrWhiteSpace(msg.QuotedSenderPhoneNumber) && !string.IsNullOrWhiteSpace(qInfo.PhoneNumber))
                            {
                                msg.QuotedSenderPhoneNumber = qInfo.PhoneNumber;
                            }
                        }

                        if (!missingToResolve.ContainsKey(quoteKey) || IsValidPushNameCandidate(msg.QuotedSender))
                        {
                            missingToResolve[quoteKey] = (msg.QuotedParticipant, msg.QuotedSender, false);
                        }
                    }
                }
                else
                {
                    ApplyInstantQuotedFallback(msg, chatListVmSync);
                    if (!missingToResolve.ContainsKey(quoteKey))
                    {
                        missingToResolve[quoteKey] = (msg.QuotedParticipant, msg.QuotedSender, false);
                    }
                }
            }
            else if (string.Equals(msg.QuotedSender, "You", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(msg.QuotedParticipant, "me", StringComparison.OrdinalIgnoreCase))
            {
                msg.QuotedSenderPhoneNumber = null;
            }
        }

        var chatId = CurrentChat.Id;
        var token = _loadChatCts?.Token ?? CancellationToken.None;

        if (avatarsToFetch is { Count: > 0 } && waProvider != null)
        {
            foreach (var (colorKey, rawSenderId) in avatarsToFetch)
            {
                _ = FetchGroupParticipantAvatarAsync(waProvider, chatId, colorKey, rawSenderId, token);
            }
        }

        if (missingToResolve.Count > 0 && waProvider != null)
        {
            int enrichGen = Interlocked.Increment(ref _participantEnrichGeneration);
            var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
            var batch = missingToResolve.ToList();

            _ = Task.Run(() =>
            {
                try
                {
                    if (token.IsCancellationRequested || enrichGen != Volatile.Read(ref _participantEnrichGeneration))
                        return;

                    List<string>? unresolvedIds = null;
                    foreach (var kvp in batch)
                    {
                        if (token.IsCancellationRequested || enrichGen != Volatile.Read(ref _participantEnrichGeneration))
                            return;

                        var resolved = ResolveParticipantInfo(waProvider, chatListVm, kvp.Value.RawId, kvp.Value.ExistingName, kvp.Value.IncludePic);
                        var pic = resolved.CachedPicture ?? (_groupParticipantCache.TryGetValue(kvp.Key, out var old) ? old.CachedPicture : null);
                        _groupParticipantCache[kvp.Key] = new ParticipantMetadata(resolved.DisplayName, resolved.PhoneNumber, pic, resolved.IsNameResolved);
                        if (!resolved.IsNameResolved && !string.IsNullOrWhiteSpace(kvp.Value.RawId))
                        {
                            unresolvedIds ??= new List<string>();
                            unresolvedIds.Add(kvp.Value.RawId);
                        }
                    }

                    if (unresolvedIds is { Count: > 0 })
                    {
                        waProvider.ResolveParticipantsInfo(chatId, unresolvedIds);
                    }

                    _dispatcherService.Enqueue(() =>
                    {
                        if (token.IsCancellationRequested ||
                            enrichGen != Volatile.Read(ref _participantEnrichGeneration) ||
                            CurrentChat?.Id != chatId)
                        {
                            return;
                        }

                        List<(string ColorKey, string SenderId)>? postAvatars = null;
                        foreach (var m in Messages)
                        {
                            if (m.IsSystemNotice) continue;

                            if (!m.IsOutgoing && !string.IsNullOrWhiteSpace(m.SenderId))
                            {
                                var key = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(m.SenderId);
                                if (_groupParticipantCache.TryGetValue(key, out var info))
                                {
                                    if (!string.IsNullOrWhiteSpace(info.DisplayName))
                                    {
                                        if ((info.IsNameResolved || IsPlaceholderContactName(m.SenderName)) &&
                                            !string.Equals(m.SenderName, info.DisplayName, StringComparison.Ordinal))
                                        {
                                            m.SenderName = info.DisplayName;
                                        }
                                    }
                                    else if (IsPlaceholderContactName(m.SenderName))
                                    {
                                        m.SenderName = null;
                                    }
                                    if (!string.Equals(m.SenderPhoneNumber, info.PhoneNumber, StringComparison.Ordinal))
                                    {
                                        m.SenderPhoneNumber = info.PhoneNumber;
                                    }
                                    if (!string.IsNullOrWhiteSpace(info.CachedPicture))
                                    {
                                        m.SenderPictureUrl = info.CachedPicture;
                                    }
                                    else if (!string.IsNullOrEmpty(key) &&
                                             !m.SenderId.Equals("peer", StringComparison.OrdinalIgnoreCase) &&
                                             _requestedGroupAvatarKeys.Add(key))
                                    {
                                        postAvatars ??= new List<(string, string)>();
                                        postAvatars.Add((key, m.SenderId));
                                    }
                                }
                            }

                            if (!string.IsNullOrWhiteSpace(m.QuotedText) &&
                                !string.IsNullOrWhiteSpace(m.QuotedParticipant) &&
                                !m.QuotedParticipant.Equals("me", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(m.QuotedSender, "You", StringComparison.OrdinalIgnoreCase))
                            {
                                var qKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(m.QuotedParticipant);
                                if (_groupParticipantCache.TryGetValue(qKey, out var qInfo))
                                {
                                    if (!string.IsNullOrWhiteSpace(qInfo.DisplayName) &&
                                        (qInfo.IsNameResolved || string.IsNullOrWhiteSpace(m.QuotedSender) || IsPlaceholderContactName(m.QuotedSender)) &&
                                        !string.Equals(m.QuotedSender, qInfo.DisplayName, StringComparison.Ordinal))
                                    {
                                        m.QuotedSender = qInfo.DisplayName;
                                    }
                                    else if (string.IsNullOrWhiteSpace(qInfo.DisplayName) && IsPlaceholderContactName(m.QuotedSender))
                                    {
                                        m.QuotedSender = null;
                                    }
                                    if (!string.Equals(m.QuotedSenderPhoneNumber, qInfo.PhoneNumber, StringComparison.Ordinal))
                                    {
                                        m.QuotedSenderPhoneNumber = qInfo.PhoneNumber;
                                    }
                                }
                            }
                        }

                        if (postAvatars is { Count: > 0 })
                        {
                            foreach (var (colorKey, rawSenderId) in postAvatars)
                            {
                                _ = FetchGroupParticipantAvatarAsync(waProvider, chatId, colorKey, rawSenderId, token);
                            }
                        }
                    });
                }
                catch { }
            }, token);
        }
    }

    private static void ApplyInstantParticipantFallback(Message msg, ChatListViewModel? chatListVm)
    {
        var (name, phone) = ResolveInstantFallback(msg.SenderId, msg.SenderName, msg.SenderPhoneNumber, chatListVm);
        msg.SenderName = name;
        msg.SenderPhoneNumber = phone;
    }

    private static void ApplyInstantQuotedFallback(Message msg, ChatListViewModel? chatListVm)
    {
        var (name, phone) = ResolveInstantFallback(msg.QuotedParticipant, msg.QuotedSender, msg.QuotedSenderPhoneNumber, chatListVm);
        msg.QuotedSender = name;
        msg.QuotedSenderPhoneNumber = phone;
    }

    private static (string? Name, string? Phone) ResolveInstantFallback(
        string? rawId,
        string? currentName,
        string? currentPhone,
        ChatListViewModel? chatListVm)
    {
        if (string.IsNullOrWhiteSpace(rawId) || rawId.Equals("peer", StringComparison.OrdinalIgnoreCase))
            return (currentName, currentPhone);

        var cleanId = rawId.StartsWith("wa_", StringComparison.OrdinalIgnoreCase) ? rawId[3..] : rawId;
        if (cleanId.EndsWith("@lid", StringComparison.OrdinalIgnoreCase))
            return (currentName, currentPhone);

        var bareUser = cleanId.Split('@')[0].Split(':')[0];
        var digits = new string(bareUser.Where(char.IsDigit).ToArray());
        if (digits.Length < 5)
            return (currentName, currentPhone);

        var savedName = chatListVm?.TryLookupSavedContactName(cleanId, digits);
        if (!IsPlaceholderContactName(savedName))
            return (savedName!.Trim(), null);

        if (People.Core.Helpers.ContactNameHelper.GetNameRank(currentName) == People.Core.Helpers.ContactNameHelper.RankSavedName)
            return (currentName, null);

        var formattedPhone = People.Core.Helpers.PhoneNumberHelper.FormatPhoneNumber($"+{digits}");
        if (!string.IsNullOrWhiteSpace(formattedPhone))
        {
            var nextName = IsPlaceholderContactName(currentName) ? null : currentName;
            var nextPhone = string.IsNullOrWhiteSpace(currentPhone) ? formattedPhone : currentPhone;
            return (nextName, nextPhone);
        }

        return (currentName, currentPhone);
    }

    private void PreEnrichGroupMessagesOnBackground(string chatId, List<Message> messages, IWhatsAppProvider waProvider, CancellationToken token)
    {
        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        HashSet<string>? unresolvedIds = null;
        foreach (var msg in messages)
        {
            if (token.IsCancellationRequested) return;
            if (msg.IsSystemNotice) continue;
            msg.IsGroupChat = true;

            if (!msg.IsOutgoing && !string.IsNullOrWhiteSpace(msg.SenderId))
            {
                var key = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(msg.SenderId);
                if (!_groupParticipantCache.TryGetValue(key, out var meta))
                {
                    var resolved = ResolveParticipantInfo(waProvider, chatListVm, msg.SenderId, msg.SenderName, true);
                    meta = new ParticipantMetadata(resolved.DisplayName, resolved.PhoneNumber, resolved.CachedPicture, resolved.IsNameResolved);
                    _groupParticipantCache[key] = meta;
                }
                if (!meta.IsNameResolved)
                {
                    unresolvedIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    unresolvedIds.Add(msg.SenderId);
                }
                if (!string.IsNullOrWhiteSpace(meta.DisplayName))
                {
                    if (meta.IsNameResolved || IsPlaceholderContactName(msg.SenderName))
                    {
                        msg.SenderName = meta.DisplayName;
                    }
                }
                else if (IsPlaceholderContactName(msg.SenderName))
                {
                    msg.SenderName = null;
                }
                msg.SenderPhoneNumber = meta.PhoneNumber;
                if (!string.IsNullOrWhiteSpace(meta.CachedPicture))
                {
                    msg.SenderPictureUrl = meta.CachedPicture;
                }
            }

            if (!string.IsNullOrWhiteSpace(msg.QuotedText) &&
                !string.IsNullOrWhiteSpace(msg.QuotedParticipant) &&
                !msg.QuotedParticipant.Equals("me", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(msg.QuotedSender, "You", StringComparison.OrdinalIgnoreCase))
            {
                var qKey = People.Core.Helpers.ParticipantColorHelper.NormalizeColorKey(msg.QuotedParticipant);
                if (!_groupParticipantCache.TryGetValue(qKey, out var qMeta))
                {
                    var resolved = ResolveParticipantInfo(waProvider, chatListVm, msg.QuotedParticipant, msg.QuotedSender, false);
                    qMeta = new ParticipantMetadata(resolved.DisplayName, resolved.PhoneNumber, resolved.CachedPicture, resolved.IsNameResolved);
                    _groupParticipantCache[qKey] = qMeta;
                }
                if (!qMeta.IsNameResolved)
                {
                    unresolvedIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    unresolvedIds.Add(msg.QuotedParticipant);
                }
                if (!string.IsNullOrWhiteSpace(qMeta.DisplayName) &&
                    (qMeta.IsNameResolved || string.IsNullOrWhiteSpace(msg.QuotedSender) || IsPlaceholderContactName(msg.QuotedSender)))
                {
                    msg.QuotedSender = qMeta.DisplayName;
                }
                else if (string.IsNullOrWhiteSpace(qMeta.DisplayName) && IsPlaceholderContactName(msg.QuotedSender))
                {
                    msg.QuotedSender = null;
                }
                msg.QuotedSenderPhoneNumber = qMeta.PhoneNumber;
            }
        }

        if (unresolvedIds is { Count: > 0 } && !token.IsCancellationRequested)
        {
            waProvider.ResolveParticipantsInfo(chatId, unresolvedIds);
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
        if (waProvider == null)
        {
            return (existingName, null, null, participantId, IsValidPushNameCandidate(existingName));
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
            // Keep SenderName null so SenderPhoneNumber displays cleanly on the right and upgrades later if pushname arrives
            return (null, formattedPhone, cachedPic, participantId, false);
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
                var localPath = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName);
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
        IsMediaViewerOpen = false;
        ActiveMediaItem = null;
        ActiveMediaImageSource = null;
        IsActiveMediaImage = false;
        IsActiveMediaVideo = false;
        ActiveVideoSourceChanged?.Invoke(this, null);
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
                localPath = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName);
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
                using var inStream = File.OpenRead(localPath);
                using var outStream = await destFile.OpenStreamForWriteAsync();
                outStream.SetLength(0);
                await inStream.CopyToAsync(outStream);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SaveMediaAsAsync failed for {msg.Id}: {ex}");
        }
    }

    public async Task OpenMessageInDefaultAppAsync(Message? msg)
    {
        if (msg == null || msg.Content == null) return;

        string? filePath = msg.Content.LocalFilePath;
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
        {
            filePath = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName);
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

        msg.Content.DownloadCts?.Cancel();
        msg.Content.DownloadCts?.Dispose();
        msg.Content.DownloadCts = new CancellationTokenSource();
        var ct = msg.Content.DownloadCts.Token;

        msg.Content.IsDownloading = true;
        msg.Content.DownloadProgress = 0.0;

        try
        {
            var downloadedPath = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName, ct);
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
                _dispatcherService.Enqueue(() =>
                {
                    msg.Content.IsDownloading = false;
                    msg.Content.DownloadProgress = 0.0;
                });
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
            _dispatcherService.Enqueue(() =>
            {
                msg.Content.IsDownloading = false;
                msg.Content.DownloadProgress = 0.0;
            });
        }
    }

    [RelayCommand]
    public async Task DownloadMediaAsync(Message? msg)
    {
        if (msg?.Content == null || string.IsNullOrEmpty(msg.ChatId) || string.IsNullOrEmpty(msg.Id)) return;
        if (msg.Content.IsDownloaded || msg.Content.IsDownloading) return;

        msg.Content.DownloadCts?.Cancel();
        msg.Content.DownloadCts?.Dispose();
        msg.Content.DownloadCts = new CancellationTokenSource();
        var ct = msg.Content.DownloadCts.Token;

        msg.Content.IsDownloading = true;
        msg.Content.DownloadProgress = 0.0;

        try
        {
            var downloadedPath = await _provider.DownloadMediaAsync(msg.ChatId, msg.Id, msg.Content.FileName, ct);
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
                _dispatcherService.Enqueue(() =>
                {
                    msg.Content.IsDownloading = false;
                    msg.Content.DownloadProgress = 0.0;
                });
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
            _dispatcherService.Enqueue(() =>
            {
                msg.Content.IsDownloading = false;
                msg.Content.DownloadProgress = 0.0;
            });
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

    private static async Task LaunchFileAsync(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

            // In packaged Windows App SDK apps, sandboxed external viewers (Edge, Chrome) cannot read private app directories.
            // Copy to user Temp directory so all external readers have full permission.
            string launchPath = filePath;
            try
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "People", "Media");
                Directory.CreateDirectory(tempDir);
                var tempPath = Path.Combine(tempDir, Path.GetFileName(filePath));
                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length != new FileInfo(filePath).Length)
                {
                    File.Copy(filePath, tempPath, true);
                }
                launchPath = tempPath;
            }
            catch { }

            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(launchPath);
            var success = await Windows.System.Launcher.LaunchFileAsync(file);
            if (!success)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = launchPath,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = filePath,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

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

        var thumbPath = content.LocalFilePath + ".thumb.jpg";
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
        if (CurrentChat == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        var fi = new FileInfo(filePath);
        var content = new MessageContent
        {
            Type = MessageContentType.Document,
            LocalFilePath = filePath,
            FileName = fi.Name,
            FileSize = fi.Length,
            Text = string.Empty
        };

        await SendCustomMessageAsync(content);
    }

    public async Task SendMediaFileAsync(string filePath, string? caption = null)
    {
        if (CurrentChat == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        var fi = new FileInfo(filePath);
        var ext = fi.Extension.ToLowerInvariant();
        bool isVideo = ext is ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm";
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

        await SendCustomMessageAsync(content);
    }

    public async Task SendAudioFileAsync(string filePath)
    {
        if (CurrentChat == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        var fi = new FileInfo(filePath);
        var content = new MessageContent
        {
            Type = MessageContentType.Audio,
            LocalFilePath = filePath,
            FileName = fi.Name,
            FileSize = fi.Length,
            Text = string.Empty
        };

        await SendCustomMessageAsync(content);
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

    private async Task SendCustomMessageAsync(MessageContent content)
    {
        if (CurrentChat == null) return;
        var pendingId = "pending_" + Guid.NewGuid().ToString("N");
        var pendingMsg = new Message
        {
            Id = pendingId,
            ChatId = CurrentChat.Id,
            PlatformId = CurrentChat.PlatformId,
            Content = content,
            Timestamp = DateTimeOffset.UtcNow,
            Status = MessageStatus.Sending,
            SenderId = "me",
            IsOutgoing = true
        };

        Messages.Add(pendingMsg);
        RecalculateDateSeparators();
        UpdateChatDateString();
        CurrentChat.LastMessage = pendingMsg;
        CurrentChat.LastMessageTime = pendingMsg.Timestamp;

        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        if (chatListVm != null)
        {
            if (!chatListVm.Chats.Any(c => ChatIdsMatch(c.Id, CurrentChat.Id)))
            {
                chatListVm.Chats.Insert(0, CurrentChat);
            }
            else
            {
                chatListVm.SortChatsInPlace();
            }
        }

        try
        {
            var repo = App.Current.Services.GetService<IMessageRepository>();
            if (repo != null) await repo.SaveAsync(pendingMsg);
            var chatRepo = App.Current.Services.GetService<IChatRepository>();
            if (chatRepo != null) await chatRepo.SaveAsync(CurrentChat);
        }
        catch { }

        try
        {
            var sentMsg = await _provider.SendMessageAsync(CurrentChat.Id, content, pendingMsg.Id);
            _dispatcherService.Enqueue(() =>
            {
                var existing = Messages.FirstOrDefault(m => m.Id == pendingId);
                if (existing != null)
                {
                    existing.Id = sentMsg.Id;
                    existing.Status = sentMsg.Status;
                    existing.Timestamp = sentMsg.Timestamp;
                }
                CurrentChat.RefreshLastMessagePreview();
                RecalculateDateSeparators();
                UpdateChatDateString();
            });
            if (sentMsg.Id != pendingId)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var repo = App.Current.Services.GetService<IMessageRepository>();
                        if (repo != null)
                        {
                            await repo.DeleteAsync(pendingId);
                            await repo.SaveAsync(sentMsg);
                        }
                        var chatRepo = App.Current.Services.GetService<IChatRepository>();
                        if (chatRepo != null) await chatRepo.SaveAsync(CurrentChat);
                    }
                    catch { }
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to send message: {ex}");
            _dispatcherService.Enqueue(() =>
            {
                var existing = Messages.FirstOrDefault(m => m.Id == pendingId);
                if (existing != null)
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

    public async Task DeleteMessageAsync(Message? msg, bool forEveryone)
    {
        if (msg == null) return;

        if (forEveryone)
        {
            // "Delete for everyone": retain the bubble in-place as a revoked message
            msg.IsRevoked = true;
            msg.Content.IsRevoked = true;
            msg.Content.Type = MessageContentType.Text;
            msg.Content.Text = msg.IsOutgoing ? "You deleted this message" : "This message was deleted";
            msg.Content.Caption = null;
            msg.Content.MediaUrl = null;
            msg.Content.LocalFilePath = null;
            msg.Content.ThumbnailUrl = null;
            msg.Content.FileName = null;
            msg.Content.FileSize = null;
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
            Messages.Remove(msg);
            RecalculateDateSeparators();
            UpdateChatDateString();

            if (CurrentChat != null && CurrentChat.LastMessage?.Id == msg.Id)
            {
                CurrentChat.LastMessage = Messages.LastOrDefault();
                CurrentChat.LastMessageTime = CurrentChat.LastMessage?.Timestamp ?? DateTimeOffset.MinValue;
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

    public async Task ForwardMessageAsync(Message sourceMsg, Chat targetChat)
    {
        if (sourceMsg == null || targetChat == null) return;

        if (sourceMsg.Content != null && (sourceMsg.Content.IsImage || sourceMsg.Content.IsVideo || sourceMsg.Content.IsAudio || sourceMsg.Content.IsDocument))
        {
            var downloadedPath = await EnsureMediaDownloadedAsync(sourceMsg);
            if (!string.IsNullOrEmpty(downloadedPath))
            {
                sourceMsg.Content.LocalFilePath = downloadedPath;
            }
        }

        var content = new MessageContent
        {
            Text = sourceMsg.Content?.Text ?? string.Empty,
            Caption = sourceMsg.Content?.Caption,
            Type = sourceMsg.Content?.Type ?? MessageContentType.Text,
            LocalFilePath = sourceMsg.Content?.LocalFilePath,
            FileName = sourceMsg.Content?.FileName,
            FileSize = sourceMsg.Content?.FileSize,
            MimeType = sourceMsg.Content?.MimeType,
            DurationSeconds = sourceMsg.Content?.DurationSeconds
        };

        var pendingId = "pending_" + Guid.NewGuid().ToString("N");
        var fwdMsg = new Message
        {
            Id = pendingId,
            ChatId = targetChat.Id,
            PlatformId = targetChat.PlatformId,
            Content = content,
            Timestamp = DateTimeOffset.UtcNow,
            Status = MessageStatus.Sending,
            SenderId = "me",
            IsOutgoing = true
        };

        if (CurrentChat?.Id == targetChat.Id)
        {
            Messages.Add(fwdMsg);
            RecalculateDateSeparators();
            UpdateChatDateString();
        }

        targetChat.LastMessage = fwdMsg;
        targetChat.LastMessageTime = fwdMsg.Timestamp;

        var chatRepo = App.Current.Services.GetService<IChatRepository>();
        if (chatRepo != null)
        {
            _ = Task.Run(async () =>
            {
                try { await chatRepo.SaveAsync(targetChat); } catch { }
            });
        }

        try
        {
            string? localPath = content.LocalFilePath ?? sourceMsg.Content?.EffectiveImagePath;
            if (content.IsMedia && !string.IsNullOrEmpty(localPath) && File.Exists(localPath))
            {
                if (content.IsImage || content.IsVideo)
                    await SendMediaFileAsync(localPath);
                else if (content.IsDocument)
                    await SendDocumentFileAsync(localPath);
                else if (content.IsAudio)
                    await SendAudioFileAsync(localPath);
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    try { await _provider.SendMessageAsync(targetChat.Id, content, pendingId); } catch { }
                });
            }
        }
        catch { }
    }
}
