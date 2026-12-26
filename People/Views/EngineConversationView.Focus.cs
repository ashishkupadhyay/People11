using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.Core.Engine;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// Where the keyboard enters the messages (UX-KBD-11, D2 test): Tab or Shift+Tab from outside the list
/// lands on the message focused last, while it is still made, or else on the newest message in view,
/// never on a day line (it landed on the top one, scrolled and ended on the jump button). The arrow
/// keys go on from there as the list has them.
/// </summary>
public sealed partial class EngineConversationView
{
    private MessageItemViewModel? _lastFocused;

    private void MessagesList_GotFocus(object sender, RoutedEventArgs e)
    {
        if (ContainerOf(e.OriginalSource as DependencyObject)?.Content is MessageItemViewModel { Kind: EntryKind.Message } item) _lastFocused = item;
    }

    private void MessagesList_GettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.InputDevice is not (FocusInputDeviceKind.Keyboard or FocusInputDeviceKind.GameController) || InList(args.OldFocusedElement)) return;
        if (EntryContainer() is { } entry && !ReferenceEquals(entry, args.NewFocusedElement) && args.TrySetNewFocusedElement(entry)) args.Handled = true;
    }

    /// <summary>The message the keyboard enters on, if its bubble is made.</summary>
    private ListViewItem? EntryContainer()
    {
        var items = ViewModel.Items;
        if (_lastFocused is { } last && items.Contains(last) && MessagesList.ContainerFromItem(last) is ListViewItem lastContainer) return lastContainer;
        if (MessagesList.ItemsPanelRoot is not ItemsStackPanel { LastVisibleIndex: >= 0 } panel) return null;
        for (var i = System.Math.Min(panel.LastVisibleIndex, items.Count - 1); i >= panel.FirstVisibleIndex && i >= 0; i--)
        {
            if (items[i].Kind == EntryKind.Message && MessagesList.ContainerFromIndex(i) is ListViewItem container) return container;
        }
        return null;
    }

    private bool InList(DependencyObject? element)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, MessagesList)) return true;
        }
        return false;
    }
}