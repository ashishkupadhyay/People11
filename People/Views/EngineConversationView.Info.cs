using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace People.Views;

/// <summary>
/// The message info pane (UX-CHAT-115, plan-09 D3): where it sits and where focus goes. Beside the
/// chat while the chat keeps room for its bubbles, else over it; keyboard focus moves to its Close
/// button when it opens and back to the message when it closes, by Close or Esc (UX-KBD-01).
/// </summary>
public sealed partial class EngineConversationView
{
    /// <summary>The pane's width beside the chat; narrower than twice that, it covers the chat.</summary>
    private const double InfoWidth = 360;

    private void MenuInfo_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is not { } item) return;
        ViewModel.ShowInfo(item);
        // Open already for another message: Loaded doesn't come again.
        InfoClose?.Focus(FocusState.Programmatic);
    }

    private void InfoPane_Loaded(object sender, RoutedEventArgs e)
    {
        PlaceInfo();
        InfoClose?.Focus(FocusState.Programmatic);
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceInfo();

    private void PlaceInfo()
    {
        if (InfoPane is null) return;
        var over = ActualWidth < 2 * InfoWidth;
        Grid.SetColumn(InfoPane, over ? 0 : 1);
        Grid.SetColumnSpan(InfoPane, over ? 2 : 1);
        InfoPane.Width = over ? double.NaN : InfoWidth;
        if (InfoUnder is not null) InfoUnder.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InfoClose_Click(object sender, RoutedEventArgs e) => CloseInfo();

    private void InfoPane_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        CloseInfo();
    }

    private void CloseInfo()
    {
        var item = ViewModel.Info?.Item;
        ViewModel.CloseInfo();
        if (item is not null && MessagesList.ContainerFromItem(ViewModel.ShownItemOf(item) ?? item) is Control container)
        {
            container.Focus(FocusState.Programmatic);
        }
    }
}