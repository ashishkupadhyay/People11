using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using People.Views.Dialogs;

namespace People.Views;

/// <summary>
/// Message info (UX-CHAT-115, plan-09 D3): a ContentDialog (joined-build test, Ashish: "a simple content
/// dialog since it doesn't carry enough info for it to have a whole pane"). It closes by Close or Esc, and
/// by itself when the view model closes the info (another chat, the message deleted); keyboard focus then
/// goes back to the message (UX-KBD-01).
/// </summary>
public sealed partial class EngineConversationView
{
    private EngineMessageInfoDialog? _infoDialog;

    private async void MenuInfo_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is not { } item || _infoDialog is not null || XamlRoot is null) return;
        ViewModel.ShowInfo(item);
        if (ViewModel.Info is not { } info) return;
        var dialog = new EngineMessageInfoDialog(info) { XamlRoot = XamlRoot, RequestedTheme = ActualTheme };
        _infoDialog = dialog;
        ViewModel.PropertyChanged += InfoClosedByModel;
        try
        {
            await dialog.ShowAsync();
        }
        catch (COMException)
        {
            // Another dialog is open on this window: no info this time.
        }
        finally
        {
            ViewModel.PropertyChanged -= InfoClosedByModel;
            _infoDialog = null;
            if (ReferenceEquals(ViewModel.Info, info)) ViewModel.CloseInfo();
            if (MessagesList.ContainerFromItem(ViewModel.ShownItemOf(item) ?? item) is Control container)
            {
                container.Focus(FocusState.Programmatic);
            }
        }
    }

    /// <summary>The view model closed the info (another chat, the message went): the dialog goes too.</summary>
    private void InfoClosedByModel(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.IsInfoOpen) && !ViewModel.IsInfoOpen) _infoDialog?.Hide();
    }
}
