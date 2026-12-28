using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using People.Core.Engine;
using People.Core.Interfaces;
using People.Helpers;

namespace People.Services;

/// <summary>
/// The new core's message notifications (plan-09 D5a): what <see cref="EngineNotifications"/> words,
/// shown with Windows App SDK notifications (UX-NOTIF-01), and what the user does in them handed back
/// to it. The arguments name the core's chat and message by number only, and are checked again when
/// they come back (SEC-IPC-01): a reply goes only to a chat of the store, as only typed text.
/// </summary>
public sealed partial class NotificationService : IMessageNotifier
{
    private const string EngineArg = "engine";
    private EngineNotifications? _engine;
    private Func<long, MessagePlace, Task>? _openEngineChat;

    /// <summary>
    /// The composition root hands over the new core's notifications and how to open one of its chats
    /// at a message, once both exist (ARCH-DI-02).
    /// </summary>
    public void UseEngine(EngineNotifications engine, Func<long, MessagePlace, Task> openChat)
    {
        _engine = engine;
        _openEngineChat = openChat;
    }

    void IMessageNotifier.Show(MessageNotice notice)
    {
        if (!_settingsService.GetValue<bool>("NotificationsEnabled", true)) return;
        // The theme is read on the UI thread (ARCH-THREAD-03); the picture is made off it.
        _dispatcherService.Enqueue(() => _ = ShowEngineAsync(notice, IsDarkThemeActive()));
    }

    void IMessageNotifier.ShowReplyFailed(long chat, string title)
    {
        try
        {
            EnsureEarlyRegistration();
            var builder = new AppNotificationBuilder()
                .AddArgument(EngineArg, "open")
                .AddArgument("chat", Number(chat))
                .AddText(SanitizeText(title, MaxTitleLength))
                .AddText(AppStrings.Get("EngineNotifyReplyFailed"))
                .AddButton(new AppNotificationButton(AppStrings.Get("EngineNotifyOpenChat"))
                    .AddArgument(EngineArg, "open")
                    .AddArgument("chat", Number(chat)));
            var notification = builder.BuildNotification();
            notification.Group = EngineGroup(chat);
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("The reply-failed notification didn't show: {Kind}", ex.GetType().Name);
        }
    }

    void IMessageNotifier.ClearMessage(long chat)
    {
        try
        {
            _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(EngineGroup(chat), EngineGroup(chat));
        }
        catch (Exception ex)
        {
            _logger?.LogDebug("A chat's message notification wasn't cleared: {Kind}", ex.GetType().Name);
        }
    }

    void IMessageNotifier.Clear(long chat)
    {
        try
        {
            _ = AppNotificationManager.Default.RemoveByGroupAsync(EngineGroup(chat));
        }
        catch (Exception ex)
        {
            _logger?.LogDebug("A chat's notifications weren't cleared: {Kind}", ex.GetType().Name);
        }
    }

    private async Task ShowEngineAsync(MessageNotice notice, bool isDarkTheme)
    {
        try
        {
            EnsureEarlyRegistration();
            var title = SanitizeText(notice.Title, MaxTitleLength);
            var body = SanitizeText(notice.Body, MaxBodyLength);
            Uri? logo = null;
            if (!notice.Locked)
            {
                try
                {
                    logo = notice.PicturePath is { } path && TryGetSafeAvatarPath(path, out var safe)
                        ? StageAvatarFileToLocalFolder("engine-" + Number(notice.Chat), safe)
                        : null;
                    logo ??= await RenderPlaceholderAvatarAsync(notice.ColorSeed, title, notice.IsGroup, isDarkTheme).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug("No picture for a notification; the app icon shows: {Kind}", ex.GetType().Name);
                }
            }

            var (chat, message, ts) = (Number(notice.Chat), Number(notice.Message), Number(notice.TsMs));
            var builder = new AppNotificationBuilder()
                .AddArgument(EngineArg, "open")
                .AddArgument("chat", chat)
                .AddArgument("msg", message)
                .AddArgument("ts", ts)
                .AddText(title)
                .AddText(body)
                .AddTextBox(ReplyInputId, AppStrings.Get("EngineNotifyReplyHint"), string.Empty)
                .AddButton(new AppNotificationButton(AppStrings.Get("EngineNotifySend"))
                    .AddArgument(EngineArg, "reply")
                    .AddArgument("chat", chat)
                    .SetInputId(ReplyInputId));
            // A reaction makes nothing unread: it has nothing to mark as read (UX-NOTIF-19).
            if (!notice.IsReaction)
            {
                builder.AddButton(new AppNotificationButton(AppStrings.Get("EngineNotifyMarkRead"))
                    .AddArgument(EngineArg, "read")
                    .AddArgument("chat", chat)
                    .AddArgument("msg", message)
                    .AddArgument("ts", ts));
            }
            if (logo is not null) builder.SetAppLogoOverride(logo, AppNotificationImageCrop.Circle);
            else if (TryGetAppIconUri(out var icon)) builder.SetAppLogoOverride(icon, AppNotificationImageCrop.Default);

            var notification = builder.BuildNotification();
            // One per chat for messages and one for reactions: a newer one replaces it (UX-NOTIF-06).
            notification.Group = EngineGroup(notice.Chat);
            notification.Tag = notice.IsReaction ? ComputeStableKey("engine|r|" + chat) : EngineGroup(notice.Chat);
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("A message notification didn't show: {Kind}", ex.GetType().Name);
        }
    }

    /// <summary>A click or button of a new core's notification. False when it isn't one.</summary>
    private bool HandleEngineActivation(IDictionary<string, string>? arguments, IDictionary<string, string>? input)
    {
        if (arguments is null || !arguments.TryGetValue(EngineArg, out var action)) return false;
        var chat = Read(arguments, "chat");
        var place = new MessagePlace(Read(arguments, "ts"), Read(arguments, "msg"));
        switch (action)
        {
            case "reply" when _engine is { } engine && input is not null && input.TryGetValue(ReplyInputId, out var text):
                _ = engine.ReplyAsync(chat, text);
                break;
            case "read" when _engine is { } engine:
                _ = engine.MarkReadAsync(chat, place);
                break;
            default:
                _dispatcherService.Enqueue(async () =>
                {
                    App.Current.Services.GetService<ITrayIconService>()?.HideFlyout();
                    if (App.Current.MainWindow is not MainWindow window)
                    {
                        App.Current.BringToForeground();
                        return;
                    }
                    window.BringToFront();
                    window.OpenPlatform("WhatsApp");
                    if (chat > 0 && _openEngineChat is { } open) await open(chat, place);
                });
                break;
        }
        return true;
    }

    private static string EngineGroup(long chat) => ComputeStableKey("engine|" + Number(chat));

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A positive number from the arguments, else 0: they are untrusted (SEC-IPC-01).</summary>
    private static long Read(IDictionary<string, string> arguments, string name) =>
        arguments.TryGetValue(name, out var text) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 0;
}
