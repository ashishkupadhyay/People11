namespace People.Core.Interfaces;

public interface INotificationService
{
    void Initialize();
    void Unregister();
    void ShowToast(string title, string content, string? payload = null);
    void ShowMessageNotification(
        string chatId,
        string platformId,
        string senderTitle,
        string messagePreview,
        string? groupTitle = null,
        string? avatarPath = null,
        string? messageId = null);
    void ClearChatNotifications(string chatId);
    void ClearNotifications();
    bool IsChatActiveInForeground(string chatId);

    /// <summary>
    /// True when Windows blocks People's notifications (turned off for the app or for all apps,
    /// Group Policy). Read fresh each time; Windows raises no event when it changes (UX-NOTIF-16).
    /// </summary>
    bool AreNotificationsBlockedBySystem { get; }
}
