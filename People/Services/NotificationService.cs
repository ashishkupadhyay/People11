using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using People.Core.Interfaces;
using People.Core.Interfaces.Repositories;
using People.Core.Models;
using People.Providers;
using People.ViewModels;
using People.Views;
using Windows.Storage;
using Windows.UI;

namespace People.Services;

public sealed partial class NotificationService : INotificationService
{
    private const string ReplyInputId = "replyBox";
    private const int MaxTitleLength = 120;
    private const int MaxBodyLength = 300;
    private const int MaxReplyLength = 4096;

    private static readonly object _registrationLock = new();
    private static bool _isRegistered;
    private static NotificationService? _activeInstance;
    private static AppNotificationActivatedEventArgs? _pendingInvocation;

    private readonly ISettingsService _settingsService;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<NotificationService>? _logger;
    private readonly IThemeService? _themeService;

    public NotificationService(
        ISettingsService settingsService,
        IDispatcherService dispatcherService,
        ILogger<NotificationService>? logger = null,
        IThemeService? themeService = null)
    {
        _settingsService = settingsService;
        _dispatcherService = dispatcherService;
        _logger = logger;
        _themeService = themeService;
    }

    /// <summary>
    /// Subscribes NotificationInvoked and registers with AppNotificationManager before
    /// AppInstance.GetActivatedEventArgs() is queried during process startup.
    /// </summary>
    public static void EnsureEarlyRegistration()
    {
        lock (_registrationLock)
        {
            if (_isRegistered) return;
            try
            {
                AppNotificationManager.Default.NotificationInvoked += OnStaticNotificationInvoked;
                AppNotificationManager.Default.Register();
                _isRegistered = true;
            }
            catch
            {
                // Ignore if running elevated or without notification registration support
            }
        }
    }

    public void Initialize()
    {
        AppNotificationActivatedEventArgs? pending = null;
        lock (_registrationLock)
        {
            _activeInstance = this;
            if (!_isRegistered)
            {
                try
                {
                    AppNotificationManager.Default.NotificationInvoked += OnStaticNotificationInvoked;
                    AppNotificationManager.Default.Register();
                    _isRegistered = true;
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "AppNotificationManager registration failed.");
                }
            }

            pending = _pendingInvocation;
            _pendingInvocation = null;
        }

        if (pending != null)
        {
            HandleActivation(pending);
        }
    }

    public void Unregister()
    {
        lock (_registrationLock)
        {
            _activeInstance = null;
            if (!_isRegistered) return;
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnStaticNotificationInvoked;
                AppNotificationManager.Default.Unregister();
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "AppNotificationManager unregister failed.");
            }
            finally
            {
                _isRegistered = false;
            }
        }
    }

    public void ShowToast(string title, string content, string? payload = null)
    {
        var safeTitle = SanitizeText(title, MaxTitleLength);
        var safeContent = SanitizeText(content, MaxBodyLength);
        if (string.IsNullOrEmpty(safeTitle) && string.IsNullOrEmpty(safeContent)) return;

        try
        {
            EnsureEarlyRegistration();

            var builder = new AppNotificationBuilder()
                .AddArgument("action", string.IsNullOrWhiteSpace(payload) ? "openApp" : "payload")
                .AddText(safeTitle)
                .AddText(safeContent);

            if (!string.IsNullOrWhiteSpace(payload))
            {
                builder.AddArgument("payload", SanitizeText(payload, 256));
            }

            if (TryGetAppIconUri(out var appIconUri))
            {
                builder.SetAppLogoOverride(appIconUri, AppNotificationImageCrop.Default);
            }

            var notification = builder.BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to display toast notification.");
        }
    }

    public void ShowMessageNotification(
        string chatId,
        string platformId,
        string senderTitle,
        string messagePreview,
        string? groupTitle = null,
        string? avatarPath = null,
        string? messageId = null)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return;
        if (!_settingsService.GetValue<bool>("NotificationsEnabled", true)) return;
        if (IsChatActiveInForeground(chatId)) return;

        var cleanPlatform = string.IsNullOrWhiteSpace(platformId) ? "WhatsApp" : SanitizeText(platformId, 32);
        var cleanSender = SanitizeText(senderTitle, MaxTitleLength);
        if (string.IsNullOrEmpty(cleanSender)) cleanSender = "New message";

        var cleanPreview = SanitizeText(messagePreview, MaxBodyLength);
        if (string.IsNullOrEmpty(cleanPreview)) cleanPreview = "Sent you a message";

        string titleLine;
        string bodyLine;
        if (!string.IsNullOrWhiteSpace(groupTitle))
        {
            titleLine = SanitizeText(groupTitle, MaxTitleLength);
            bodyLine = cleanSender == titleLine ? cleanPreview : $"{cleanSender}: {cleanPreview}";
        }
        else
        {
            titleLine = cleanSender;
            bodyLine = cleanPreview;
        }

        // By ID as well: a chat that isn't in the list yet comes without its group title.
        bool isGroup = !string.IsNullOrWhiteSpace(groupTitle) ||
            chatId.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);

        // Read here, on the UI thread: IsDarkTheme looks at the window, and the avatar lookup
        // below continues on a background thread (ARCH-THREAD-03).
        _ = ShowMessageNotificationAsync(
            chatId,
            cleanPlatform,
            titleLine,
            bodyLine,
            avatarPath,
            messageId,
            isGroup,
            IsDarkThemeActive());
    }

    private async Task ShowMessageNotificationAsync(
        string chatId,
        string cleanPlatform,
        string titleLine,
        string bodyLine,
        string? initialAvatarPath,
        string? messageId,
        bool isGroup,
        bool isDarkTheme)
    {
        try
        {
            EnsureEarlyRegistration();

            // The picture is decoration: without one, the notification still shows, with the app icon.
            Uri? logoUri = null;
            try
            {
                logoUri = await ResolveAndStageNotificationLogoAsync(
                    chatId,
                    cleanPlatform,
                    titleLine,
                    initialAvatarPath,
                    isGroup,
                    isDarkTheme).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "No picture for a message notification in chat {ChatId}; showing it with the app icon.", chatId);
            }

            var builder = new AppNotificationBuilder()
                .AddArgument("action", "openChat")
                .AddArgument("chatId", chatId)
                .AddArgument("platformId", cleanPlatform)
                .SetAttributionText(cleanPlatform)
                .AddText(titleLine)
                .AddText(bodyLine)
                .AddTextBox(ReplyInputId, "Type a reply...", string.Empty)
                .AddButton(new AppNotificationButton("Send")
                    .AddArgument("action", "reply")
                    .AddArgument("chatId", chatId)
                    .AddArgument("platformId", cleanPlatform)
                    .SetInputId(ReplyInputId))
                .AddButton(new AppNotificationButton("Mark as read")
                    .AddArgument("action", "markRead")
                    .AddArgument("chatId", chatId)
                    .AddArgument("platformId", cleanPlatform)
                    .AddArgument("messageId", messageId ?? string.Empty));

            if (logoUri != null)
            {
                builder.SetAppLogoOverride(logoUri, AppNotificationImageCrop.Circle);
            }
            else if (TryGetAppIconUri(out var appIconUri))
            {
                builder.SetAppLogoOverride(appIconUri, AppNotificationImageCrop.Default);
            }

            var notification = builder.BuildNotification();
            notification.Group = ComputeStableKey(chatId);
            notification.Tag = ComputeStableKey(!string.IsNullOrEmpty(messageId) ? messageId : $"{chatId}_{DateTimeOffset.UtcNow.Ticks}");

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to display message notification for chat {ChatId}.", chatId);
        }
    }

    public void ClearChatNotifications(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return;
        try
        {
            var groupKey = ComputeStableKey(chatId);
            _ = AppNotificationManager.Default.RemoveByGroupAsync(groupKey);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to clear notifications for chat {ChatId}.", chatId);
        }
    }

    public bool AreNotificationsBlockedBySystem
    {
        get
        {
            try
            {
                // "Unsupported" (5) is not a user choice the bar could help with.
                return AppNotificationManager.Default.Setting is AppNotificationSetting.DisabledForApplication
                    or AppNotificationSetting.DisabledForUser
                    or AppNotificationSetting.DisabledByGroupPolicy
                    or AppNotificationSetting.DisabledByManifest;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Reading the Windows notification setting failed.");
                return false;
            }
        }
    }

    public void ClearNotifications()
    {
        try
        {
            _ = AppNotificationManager.Default.RemoveAllAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to clear all notifications.");
        }
    }

    private static void OnStaticNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        NotificationService? instance;
        lock (_registrationLock)
        {
            instance = _activeInstance;
            if (instance == null)
            {
                _pendingInvocation = args;
                return;
            }
        }

        instance.HandleActivation(args);
    }

    private void HandleActivation(AppNotificationActivatedEventArgs args)
    {
        var arguments = args.Arguments;
        if (HandleEngineActivation(arguments, args.UserInput)) return;
        var action = arguments != null && arguments.TryGetValue("action", out var actVal) ? actVal : "openApp";
        var chatId = arguments != null && arguments.TryGetValue("chatId", out var chatVal) ? chatVal : string.Empty;
        var platformId = arguments != null && arguments.TryGetValue("platformId", out var platVal) ? platVal : "WhatsApp";
        var messageId = arguments != null && arguments.TryGetValue("messageId", out var msgVal) ? msgVal : string.Empty;

        switch (action)
        {
            case "reply":
                if (args.UserInput != null && args.UserInput.TryGetValue(ReplyInputId, out var replyText))
                {
                    _ = HandleInlineReplyAsync(chatId, replyText);
                }
                break;

            case "markRead":
                _ = HandleMarkAsReadAsync(chatId, messageId);
                break;

            case "openChat":
                OpenChatInForeground(chatId, platformId);
                break;

            default:
                _dispatcherService.Enqueue(() =>
                {
                    if (App.Current.MainWindow is MainWindow mw)
                    {
                        App.Current.Services.GetService<ITrayIconService>()?.HideFlyout();
                        mw.BringToFront();
                    }
                    else
                    {
                        App.Current.BringToForeground();
                    }
                });
                break;
        }
    }

    private void OpenChatInForeground(string chatId, string platformId)
    {
        _dispatcherService.Enqueue(async () =>
        {
            App.Current.Services.GetService<ITrayIconService>()?.HideFlyout();

            if (App.Current.MainWindow is not MainWindow mw)
            {
                App.Current.BringToForeground();
                return;
            }

            mw.BringToFront();

            if (string.IsNullOrWhiteSpace(chatId))
            {
                mw.OpenPlatform(string.IsNullOrWhiteSpace(platformId) ? "WhatsApp" : platformId);
                return;
            }

            var chat = await ResolveChatAsync(chatId);
            if (chat != null)
            {
                ClearChatNotifications(chat.Id);
                mw.OpenChat(chat);
            }
            else
            {
                mw.OpenPlatform(string.IsNullOrWhiteSpace(platformId) ? "WhatsApp" : platformId);
            }
        });
    }

    private async Task HandleInlineReplyAsync(string chatId, string? replyText)
    {
        if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(replyText)) return;

        var trimmed = replyText.Trim();
        if (trimmed.Length == 0) return;
        if (trimmed.Length > MaxReplyLength)
        {
            trimmed = trimmed[..MaxReplyLength];
        }

        try
        {
            var chat = await ResolveChatAsync(chatId);
            var targetChatId = chat?.Id ?? chatId;

            var providerManager = App.Current.Services.GetService<ProviderManager>();
            var provider = (!string.IsNullOrEmpty(chat?.PlatformId) ? providerManager?.GetProvider(chat.PlatformId) : null)
                ?? App.Current.Services.GetService<IMessagingProvider>();

            if (provider == null) return;

            await provider.SendMessageAsync(targetChatId, new MessageContent
            {
                Type = MessageContentType.Text,
                Text = trimmed
            });

            await HandleMarkAsReadAsync(targetChatId, string.Empty);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Inline notification reply failed for chat {ChatId}.", chatId);
        }
    }

    private async Task HandleMarkAsReadAsync(string chatId, string messageId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return;

        try
        {
            var chat = await ResolveChatAsync(chatId);
            var targetChatId = chat?.Id ?? chatId;

            _dispatcherService.Enqueue(() =>
            {
                var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
                chatListVm?.MarkChatReadLocally(targetChatId);
            });

            var provider = App.Current.Services.GetService<IMessagingProvider>();
            if (provider is IWhatsAppProvider waProvider)
            {
                await waProvider.MarkChatAsReadAsync(targetChatId);
            }
            else if (provider != null && !string.IsNullOrEmpty(messageId))
            {
                await provider.MarkAsReadAsync(targetChatId, messageId);
            }

            ClearChatNotifications(targetChatId);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Mark-as-read from notification failed for chat {ChatId}.", chatId);
        }
    }

    private static async Task<Chat?> ResolveChatAsync(string chatId)
    {
        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        if (chatListVm != null)
        {
            var match = chatListVm.FindChatById(chatId);
            if (match != null) return match;
        }

        var chatRepo = App.Current.Services.GetService<IChatRepository>();
        if (chatRepo != null)
        {
            try
            {
                var all = await chatRepo.GetAllAsync();
                return all.FirstOrDefault(c => ConversationViewModel.ChatIdsMatch(c.Id, chatId));
            }
            catch { }
        }

        return null;
    }

    public bool IsChatActiveInForeground(string chatId) => IsChatActiveInForegroundInternal(chatId);

    private static bool IsChatActiveInForegroundInternal(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return false;

        IntPtr fgHwnd = GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero) return false;

        if (App.Current.MainWindow is MainWindow mw)
        {
            var mainHwnd = WinRT.Interop.WindowNative.GetWindowHandle(mw);
            if (fgHwnd == mainHwnd)
            {
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(mainHwnd);
                var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);
                if (appWindow?.IsVisible == true &&
                    appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p &&
                    p.State != Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                {
                    if (MainShellPage.Current?.ContentFrameContent is ChatListPage mainChatList &&
                        mainChatList.GetActiveConversation() is Chat activeMainChat &&
                        ConversationViewModel.ChatIdsMatch(activeMainChat.Id, chatId))
                    {
                        return true;
                    }
                }
            }
        }

        if (FlyoutWindow.CurrentFlyoutWindow is FlyoutWindow fw && fw.IsFlyoutVisible)
        {
            var flyoutHwnd = WinRT.Interop.WindowNative.GetWindowHandle(fw);
            if (fgHwnd == flyoutHwnd && fw.GetActiveConversation() is Chat activeFlyoutChat &&
                ConversationViewModel.ChatIdsMatch(activeFlyoutChat.Id, chatId))
            {
                return true;
            }
        }

        return false;
    }

    private static string SanitizeText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (char ch in value.Trim())
        {
            if (char.IsControl(ch) && ch != '\n' && ch != '\t') continue;
            sb.Append(ch);
            if (sb.Length >= maxLength) break;
        }
        return sb.ToString();
    }

    private static string ComputeStableKey(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private async Task<Uri?> ResolveAndStageNotificationLogoAsync(
        string chatId,
        string platformId,
        string titleLine,
        string? initialAvatarPath,
        bool isGroup,
        bool isDarkTheme)
    {
        if (TryGetSafeAvatarPath(initialAvatarPath, out var verifiedLocalPath))
        {
            var staged = StageAvatarFileToLocalFolder(chatId, verifiedLocalPath);
            if (staged != null) return staged;
        }

        // Fallback: query provider directly (checks disk avatar cache first, or fetches/downloads from WhatsApp)
        try
        {
            var providerManager = App.Current.Services.GetService<ProviderManager>();
            var provider = providerManager?.GetProvider(platformId)
                ?? App.Current.Services.GetService<IMessagingProvider>();

            if (provider is IWhatsAppProvider waProvider)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                var resolved = await waProvider.GetProfilePictureUrlAsync(chatId, cts.Token).ConfigureAwait(false);
                if (TryGetSafeAvatarPath(resolved, out verifiedLocalPath))
                {
                    var staged = StageAvatarFileToLocalFolder(chatId, verifiedLocalPath);
                    if (staged != null) return staged;
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Notification avatar lookup timed out or failed for chat {ChatId}.", chatId);
        }

        // If contact/group has no profile picture, draw what the chat list shows instead (UX-NOTIF-18)
        return await RenderPlaceholderAvatarAsync(chatId, titleLine, isGroup, isDarkTheme).ConfigureAwait(false);
    }

    /// <summary>UI thread only. A wrong guess only changes the colours of the initials.</summary>
    private bool IsDarkThemeActive()
    {
        try
        {
            return _themeService?.IsDarkTheme
                ?? Microsoft.UI.Xaml.Application.Current?.RequestedTheme == Microsoft.UI.Xaml.ApplicationTheme.Dark;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Theme not readable for a notification picture; using light colours.");
            return false;
        }
    }

    private static Uri? StageAvatarFileToLocalFolder(string chatId, string sourceFilePath)
    {
        try
        {
            var stageDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "NotificationAvatars");
            Directory.CreateDirectory(stageDir);

            var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif")
            {
                ext = ".jpg";
            }

            var fileHash = ComputeStableKey($"{chatId}|{sourceFilePath}|{new FileInfo(sourceFilePath).Length}");
            var fileName = $"{fileHash}{ext}";
            var destPath = Path.Combine(stageDir, fileName);

            if (!File.Exists(destPath) || new FileInfo(destPath).Length == 0)
            {
                var tmpPath = destPath + $".tmp.{Guid.NewGuid():N}";
                File.Copy(sourceFilePath, tmpPath, overwrite: true);
                File.Move(tmpPath, destPath, overwrite: true);
            }

            return new Uri($"ms-appdata:///local/NotificationAvatars/{fileName}");
        }
        catch
        {
            return null;
        }
    }

    private static async Task<Uri?> RenderPlaceholderAvatarAsync(string chatId, string titleLine, bool isGroup, bool isDarkTheme)
    {
        try
        {
            var (drawText, useGlyph) = People.Core.Helpers.AvatarPlaceholder.For(titleLine, isGroup);

            var stageDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "NotificationAvatars");
            Directory.CreateDirectory(stageDir);

            var colorSeed = !string.IsNullOrWhiteSpace(chatId) ? chatId : titleLine;
            var entry = People.Core.Helpers.ParticipantColorHelper.GetEntry(colorSeed, isDarkTheme);
            var bg = Color.FromArgb(255, entry.AvatarBackground.R, entry.AvatarBackground.G, entry.AvatarBackground.B);
            var fg = Color.FromArgb(255, entry.AvatarForeground.R, entry.AvatarForeground.G, entry.AvatarForeground.B);

            var modeTag = isDarkTheme ? "d" : "l";
            var key = ComputeStableKey($"fallback|{modeTag}|{drawText}|{bg.R:X2}{bg.G:X2}{bg.B:X2}|{fg.R:X2}{fg.G:X2}{fg.B:X2}");
            var fileName = $"init_{key}.png";
            var destPath = Path.Combine(stageDir, fileName);

            if (!File.Exists(destPath) || new FileInfo(destPath).Length == 0)
            {
                const int size = 96;
                var device = CanvasDevice.GetSharedDevice();
                using var target = new CanvasRenderTarget(device, size, size, 96f);
                using (var ds = target.CreateDrawingSession())
                {
                    ds.Clear(bg);
                    using var format = new CanvasTextFormat
                    {
                        FontFamily = useGlyph ? "Segoe Fluent Icons" : "Segoe UI Variable Display",
                        FontSize = useGlyph ? 42f : 38f,
                        FontWeight = useGlyph ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold,
                        HorizontalAlignment = CanvasHorizontalAlignment.Center,
                        VerticalAlignment = CanvasVerticalAlignment.Center
                    };
                    ds.DrawText(drawText, new Windows.Foundation.Rect(0, 0, size, size), fg, format);
                }

                var tmpPath = destPath + $".tmp.{Guid.NewGuid():N}";
                using (var fs = File.Create(tmpPath))
                using (var ras = fs.AsRandomAccessStream())
                {
                    await target.SaveAsync(ras, CanvasBitmapFileFormat.Png).AsTask().ConfigureAwait(false);
                }
                File.Move(tmpPath, destPath, overwrite: true);
            }

            return new Uri($"ms-appdata:///local/NotificationAvatars/{fileName}");
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetAppIconUri(out Uri uri)
    {
        uri = new Uri("ms-appx:///Assets/Icons/TrayIcons/TrayIcon_Color.png");
        return true;
    }

    private static bool TryGetSafeAvatarPath(string? avatarPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(avatarPath)) return false;

        try
        {
            if (!Path.IsPathRooted(avatarPath)) return false;
            var resolved = Path.GetFullPath(avatarPath);
            var ext = Path.GetExtension(resolved);
            if (!ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var fi = new FileInfo(resolved);
            if (!fi.Exists || fi.Length <= 0) return false;

            var localFolder = Path.GetFullPath(ApplicationData.Current.LocalFolder.Path);
            var avatarCacheDir = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "People",
                "Avatars"));
            var tempFolder = Path.GetFullPath(Path.GetTempPath());
            // The new core's photos are in the package's LocalCache (App: EngineAvatars). Without it every
            // engine notification fell back to the initials (d9 retest: no photo for contacts or groups).
            var localCache = Path.GetFullPath(ApplicationData.Current.LocalCacheFolder.Path);
            var baseDir = Path.GetFullPath(AppContext.BaseDirectory);

            bool isUnderAllowedRoot =
                resolved.StartsWith(localFolder, StringComparison.OrdinalIgnoreCase) ||
                resolved.StartsWith(localCache, StringComparison.OrdinalIgnoreCase) ||
                resolved.StartsWith(avatarCacheDir, StringComparison.OrdinalIgnoreCase) ||
                resolved.StartsWith(tempFolder, StringComparison.OrdinalIgnoreCase) ||
                resolved.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase);

            if (!isUnderAllowedRoot) return false;

            fullPath = resolved;
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
