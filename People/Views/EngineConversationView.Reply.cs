using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// Replies, the view's part (plan-09 D2, UX-CHAT-18 and 23): the message's menu, Ctrl+R on the
/// focused message, and the reply bar's close button. After Reply the box takes focus, to write the
/// answer. The view model decides which messages can be answered.
/// </summary>
public sealed partial class EngineConversationView
{
    /// <summary>The message whose menu is open: the menu's items aren't in the list's tree.</summary>
    private MessageItemViewModel? _menuItem;

    private void MessagesList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var container = ContainerOf(args.OriginalSource as DependencyObject);
        if (container?.Content is not MessageItemViewModel item || !ViewModel.CanReplyTo(item)) return;
        if (Resources["MessageMenu"] is not CommandBarFlyout menu) return;
        _menuItem = item;
        var options = new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard };
        // From the keyboard there is no point: the menu opens at the message.
        if (args.TryGetPosition(container, out var point)) options.Position = point;
        menu.ShowAt(container, options);
        args.Handled = true;
    }

    private void MenuReply_Click(object sender, RoutedEventArgs e)
    {
        var item = _menuItem;
        _menuItem = null;
        if (item is not null) Reply(item);
    }

    private void ReplyAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (XamlRoot is null) return;
        if (ContainerOf(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject)?.Content is MessageItemViewModel item) args.Handled = Reply(item);
    }

    private bool Reply(MessageItemViewModel item)
    {
        if (!ViewModel.ReplyTo(item)) return false;
        MessageBox.Focus(FocusState.Programmatic);
        return true;
    }

    private void OnReplyCloseClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Composer.CancelReply();
        // The button goes with the bar: the focus stays in the box, to write on.
        MessageBox.Focus(FocusState.Programmatic);
    }

    private static ListViewItem? ContainerOf(DependencyObject? from)
    {
        while (from is not null and not ListViewItem) from = VisualTreeHelper.GetParent(from);
        return from as ListViewItem;
    }
}