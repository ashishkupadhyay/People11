using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.Helpers;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// A chat row's menu and the chat list's notice bar, the view's part (plan-09 E1). The menu is one
/// <see cref="MenuFlyout"/> for both lists (UX-CHAT-41, UX-CTRL-01), opened like the message menu:
/// right-click, Shift+F10 or the Menu key, at the pointer or at the row. "Mute notifications" holds
/// 8 hours, 1 week and Always; on a muted chat "Unmute notifications" takes its place. The bar says
/// what was done with Undo, or what couldn't be (UX-CTRL-08), and closes by itself.
/// </summary>
public sealed partial class EngineChatListPage
{
    /// <summary>The chat whose menu is open: the menu's items aren't in the list's tree.</summary>
    private ChatItemViewModel? _menuChat;

    private InfoBarAutoDismiss? _noticeBar;

    /// <summary>What the bar's Undo puts back.</summary>
    private ChatListNotice? _notice;

    private void Chats_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var container = ContainerOf(args.OriginalSource as DependencyObject);
        if (container is null) return;
        // From the keyboard there is no point: the menu opens at the row.
        args.Handled = ShowRowMenu(container, args.TryGetPosition(container, out var point) ? point : null);
    }

    /// <summary>
    /// Ctrl+Shift+M in either list (UX-KBD-04): the focused chat is unmuted at once; a chat that isn't
    /// muted gets its menu at the row, Mute first, for the length (as the phone asks for one).
    /// </summary>
    private void MuteKey_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var container = ContainerOf(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject);
        if (container?.Content is not ChatItemViewModel chat || !EngineChatListViewModel.CanMute(chat)) return;
        if (chat.IsMuted) _ = ViewModel.UnmuteAsync(chat);
        else ShowRowMenu(container, null);
        args.Handled = true;
    }

    /// <summary>Opens the row's menu at <paramref name="point"/>, or at the row. False when it has nothing for the chat.</summary>
    private bool ShowRowMenu(ListViewItem container, Windows.Foundation.Point? point)
    {
        if (container.Content is not ChatItemViewModel chat || Resources["ChatRowMenu"] is not MenuFlyout menu) return false;
        if (!EngineChatListViewModel.CanMute(chat)) return false;
        foreach (var item in menu.Items)
        {
            var id = AutomationProperties.GetAutomationId(item);
            if (id == "EngineChatMenuMute") item.Visibility = chat.IsMuted ? Visibility.Collapsed : Visibility.Visible;
            else if (id == "EngineChatMenuUnmute") item.Visibility = chat.IsMuted ? Visibility.Visible : Visibility.Collapsed;
            // The lengths are choices, not a state: none shows chosen when the menu opens.
            if (item is MenuFlyoutSubItem lengths)
            {
                foreach (var length in lengths.Items.OfType<RadioMenuFlyoutItem>()) length.IsChecked = false;
            }
        }
        _menuChat = chat;
        var options = new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard, Position = point };
        FlyoutWindow.ApplyMenuFlyoutTheming(menu, XamlRoot);
        menu.ShowAt(container, options);
        return true;
    }

    private ChatItemViewModel? TakeMenuChat()
    {
        var chat = _menuChat;
        _menuChat = null;
        return chat;
    }

    private void MenuMute_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuChat() is { } chat && sender is FrameworkElement { Tag: string tag } && Enum.TryParse<MuteLength>(tag, out var length))
        {
            _ = ViewModel.MuteAsync(chat, length);
        }
    }

    private void MenuUnmute_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuChat() is { } chat) _ = ViewModel.UnmuteAsync(chat);
    }

    /// <summary>New words close and open the bar, so Narrator reads them (UX-CTRL-08).</summary>
    private void OnNoticeShown(object? sender, ChatListNotice notice)
    {
        _noticeBar ??= new InfoBarAutoDismiss(ChatListNoticeBar, ChatListNoticeEntrance);
        _notice = notice.CanUndo ? notice : null;
        ChatListNoticeBar.Severity = notice.IsError ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        ChatListNoticeBar.Message = notice.Text;
        ChatListUndoButton.Visibility = notice.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        ChatListNoticeBar.ActionButton = notice.CanUndo ? ChatListUndoButton : null;
        if (ChatListNoticeBar.IsOpen) ChatListNoticeBar.IsOpen = false;
        _noticeBar.Open();
    }

    private void OnNoticeUndoClick(object sender, RoutedEventArgs e)
    {
        var notice = _notice;
        _notice = null;
        ChatListNoticeBar.IsOpen = false;
        if (notice is not null) _ = ViewModel.UndoMuteAsync(notice);
        FocusList();
    }

    private static ListViewItem? ContainerOf(DependencyObject? from)
    {
        while (from is not null and not ListViewItem) from = VisualTreeHelper.GetParent(from);
        return from as ListViewItem;
    }
}
