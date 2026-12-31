using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using People.Core.Engine;
using People.Helpers;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// Changes to a message, the view's part (plan-09 D2b): the menu's Edit, Star, Pin and Delete, the
/// scope dialog of a delete (UX-CTRL-04: "Delete for everyone" chosen when it is offered, Delete the
/// default, no "Are you sure" line), the pin's length (the phone's 24 hours and 7 days, 7 days
/// chosen; its Always waits for how WhatsApp sends it), and the fifth pin's warning in the same dialog, and the conversation bar after a change (UX-CTRL-08):
/// "Message deleted for you" with Undo for exactly 5 seconds, shown by a bar that runs down, or what
/// WhatsApp refused, for InfoBarAutoDismiss's usual time; when it closes without Undo the delete goes
/// to the phone at once (UX-CTRL-06).
/// </summary>
public sealed partial class EngineConversationView
{
    private InfoBarAutoDismiss? _changeBar;
    /// <summary>How long Undo is offered after a delete for me (Ashish, D2b test).</summary>
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(5);
    /// <summary>The messages whose delete for me the bar offers to undo (a grid's several); empty none.</summary>
    private IReadOnlyList<long> _undoMessages = [];
    /// <summary>One dialog at a time (UX-CTRL-04).</summary>
    private bool _changeDialogOpen;

    private void WatchChanges(bool on)
    {
        if (on) ViewModel.ChangeNoticed += OnChangeNoticed;
        else ViewModel.ChangeNoticed -= OnChangeNoticed;
    }

    /// <summary>The menu's item and its clear: the menu's items aren't in the list's tree.</summary>
    private MessageItemViewModel? TakeMenuItem()
    {
        var item = _menuItem;
        _menuItem = null;
        _menuSelection = null;
        return item;
    }

    private void MenuEdit_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is { } item && ViewModel.StartEdit(item))
        {
            MessageBox.Focus(FocusState.Programmatic);
            MessageBox.SelectionStart = MessageBox.Text.Length;
        }
    }

    private void OnEditCloseClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Composer.CancelEdit();
        MessageBox.Focus(FocusState.Programmatic);
    }

    private void MenuStar_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is { } item) _ = ViewModel.StarAsync(item);
    }

    /// <summary>Keep or Unkeep (E2): which one, by the item's automation ID.</summary>
    private void MenuKeep_Click(object sender, RoutedEventArgs e)
    {
        var kept = Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId((DependencyObject)sender) == "EngineMenuKeep";
        if (TakeMenuItem() is { } item) _ = ViewModel.KeepAsync(item, kept);
    }

    private void MenuUnpin_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is { } item) _ = ViewModel.UnpinAsync(item);
    }

    private void MenuPin_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is { } item) _ = PinAsync(item);
    }

    /// <summary>The viewer's Pin or Unpin: one photo or video, also one of an album (joined-build test).</summary>
    private void Viewer_PinClicked(object? sender, MessageItemViewModel item)
    {
        if (item.IsPinned) _ = ViewModel.UnpinAsync(item);
        else _ = PinAsync(item);
    }

    /// <summary>Pin, after the dialog for its length: from the menu (a grid's whole album) or the viewer (one photo).</summary>
    private async System.Threading.Tasks.Task PinAsync(MessageItemViewModel item)
    {
        if (_changeDialogOpen || XamlRoot is null) return;
        _changeDialogOpen = true;
        try
        {
            // A fifth pin takes the oldest one's place: first the phone's question, then the lengths
            // (UX-CHAT-107, D2b test).
            if (ViewModel.Pins.Count >= PinDurations.Most)
            {
                var replace = NewDialog(AppStrings.Get("EnginePinReplaceTitle"),
                    new TextBlock { Text = AppStrings.Get("EnginePinReplaces"), TextWrapping = TextWrapping.Wrap }, AppStrings.Get("EnginePinReplaceContinue"));
                replace.DefaultButton = ContentDialogButton.Primary;
                if (await replace.ShowAsync() != ContentDialogResult.Primary) return;
            }
            var lengths = new RadioButtons { SelectedIndex = 1 };
            AutomationNamed(lengths, AppStrings.Get("EnginePinDialogTitle"));
            // The phone's choices: 24 hours, 7 days and Always (D2b test), 7 days first chosen.
            foreach (var key in new[] { "EnginePinDay", "EnginePinWeek", "EnginePinAlways" }) lengths.Items.Add(AppStrings.Get(key));
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock { Text = AppStrings.Get("EnginePinDialogBody"), TextWrapping = TextWrapping.Wrap });
            content.Children.Add(lengths);
            var dialog = NewDialog(AppStrings.Get("EnginePinDialogTitle"), content, AppStrings.Get("EnginePinDialogPin"));
            dialog.DefaultButton = ContentDialogButton.Primary;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var length = lengths.SelectedIndex switch { 0 => PinDurations.Day, 2 => PinDurations.Always, _ => PinDurations.Week };
            await ViewModel.PinAsync(item, length);
        }
        catch (COMException)
        {
            // Another dialog is open on this window.
        }
        finally
        {
            _changeDialogOpen = false;
        }
    }

    /// <summary>The menu's Try again on a message, or a grid, that wasn't sent (UX-CHAT-29).</summary>
    private async void MenuTryAgain_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is { } item) await ViewModel.UnsentAllAsync(item, again: true);
    }

    /// <summary>
    /// The scope dialog (UX-CTRL-04, Ashish's B1 exception): "Delete for everyone" chosen when it is
    /// offered, else only "Delete for me"; Delete is the default button, as WhatsApp has it.
    /// </summary>
    private async void MenuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is not { } item || _changeDialogOpen || XamlRoot is null) return;
        // Not sent: off this PC at once, as the "Not sent" line's Delete for me (UX-CHAT-29).
        if (ViewModels.Engine.EngineConversationViewModel.NotSent(item).Count > 0)
        {
            await ViewModel.UnsentAllAsync(item, again: false);
            return;
        }
        var everyone = ViewModel.CanDeleteForEveryone(item);
        var forMe = ViewModel.CanDeleteForMe(item);
        if (!everyone && !forMe) return;
        _changeDialogOpen = true;
        try
        {
            var scopes = new RadioButtons();
            AutomationNamed(scopes, AppStrings.Get("EngineDeleteDialogTitle"));
            if (everyone) scopes.Items.Add(AppStrings.Get("EngineDeleteForEveryone"));
            if (forMe) scopes.Items.Add(AppStrings.Get("EngineDeleteForMe"));
            scopes.SelectedIndex = 0;
            var dialog = NewDialog(AppStrings.Get("EngineDeleteDialogTitle"), scopes, AppStrings.Get("EngineDeletePrimary"));
            dialog.DefaultButton = ContentDialogButton.Primary;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var scope = everyone && scopes.SelectedIndex == 0 ? DeleteScope.Everyone : DeleteScope.Me;
            // A delete for me that was waiting for its Undo goes now: the bar is for the new one.
            if (scope == DeleteScope.Me) CloseUndo();
            await ViewModel.DeleteAsync(item, scope);
        }
        catch (COMException)
        {
            // Another dialog is open on this window.
        }
        finally
        {
            _changeDialogOpen = false;
        }
    }

    /// <summary>
    /// Forward (D5c, UX-CHAT-42): the picker with the chats the user can write in, then the forward;
    /// the bar says where it went. The chats are read when it opens, so the list is the current one.
    /// A grid's menu forwards its whole album (fix 5).
    /// </summary>
    private async void MenuForward_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is not { } item || _changeDialogOpen || XamlRoot is null || !ViewModel.CanForward(item)) return;
        _changeDialogOpen = true;
        try
        {
            var chats = await ViewModel.ForwardTargetsAsync();
            if (XamlRoot is null) return;
            var dialog = new Dialogs.EngineForwardDialog(chats, EngineConversationViewModel.MostChatsFor(item))
            {
                XamlRoot = XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                RequestedTheme = ActualTheme,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.Chosen.Count == 0) return;
            await ViewModel.ForwardAsync(item, dialog.Chosen.ToList());
        }
        catch (COMException)
        {
            // Another dialog is open on this window.
        }
        finally
        {
            _changeDialogOpen = false;
        }
    }

    private ContentDialog NewDialog(string title, UIElement content, string primary) => new()
    {
        XamlRoot = XamlRoot,
        Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
        RequestedTheme = ActualTheme,
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = AppStrings.Get("EngineChangeCancel"),
    };

    private static void AutomationNamed(UIElement element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    /// <summary>
    /// The conversation bar after a change: Informational with Undo for a delete for me, Error for a
    /// refusal. New words close and open it, so Narrator reads them.
    /// </summary>
    private void OnChangeNoticed(object? sender, ChangeNotice notice)
    {
        _changeBar ??= new InfoBarAutoDismiss(ChangeBar, ChangeBarEntrance);
        // A bar that still offered Undo: that delete goes now, before the bar says something else.
        if (ChangeBar.IsOpen) CloseUndo();
        _undoMessages = notice.Undo ?? [];
        ChangeBar.Severity = notice.IsError ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        ChangeBar.Message = notice.Text;
        UndoButton.Visibility = notice.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        // After Save all: "Open folder" at the bar's right, showing the first saved file (d9 retest).
        _savedFile = notice.CanUndo ? null : notice.Saved;
        ChangeBar.ActionButton = notice.CanUndo ? UndoButton : _savedFile is null ? null : OpenFolderButton;
        // Undo has exactly its 5 seconds, shown running down (UX-CTRL-06); other words the usual time.
        if (notice.CanUndo) _changeBar.Open(UndoTime, UndoTimeBar);
        else _changeBar.Open();
    }

    private string? _savedFile;
    private Button? _openFolderButton;

    /// <summary>"Open folder", in Undo's place at the bar's right; made the first time Save all needs it.</summary>
    private Button OpenFolderButton
    {
        get
        {
            if (_openFolderButton is null)
            {
                _openFolderButton = new Button { Content = AppStrings.Get("EngineOpenFolder"), HorizontalAlignment = HorizontalAlignment.Right };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_openFolderButton, "EngineOpenFolder");
                _openFolderButton.Click += OnOpenFolderClick;
            }
            return _openFolderButton;
        }
    }

    /// <summary>The bar's "Open folder" after Save all: File Explorer on the folder, the file selected.</summary>
    private async void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (_savedFile is { } file) await Helpers.ReceivedFileLauncher.ShowInFolderAsync(file, null);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        var messages = _undoMessages;
        _undoMessages = [];
        ChangeBar.IsOpen = false;
        if (messages.Count > 0) _ = ViewModel.EndUndoAsync(messages, undo: true);
        // The bar goes: the focus goes to the list, where the message is back.
        MessagesList.Focus(FocusState.Programmatic);
    }

    /// <summary>Closed by its time, its close button, another notice or the chat going: the delete goes now.</summary>
    private void OnChangeBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => CloseUndo();

    private void CloseUndo()
    {
        var messages = _undoMessages;
        _undoMessages = [];
        if (ChangeBar.IsOpen) ChangeBar.IsOpen = false;
        if (messages.Count > 0) _ = ViewModel.EndUndoAsync(messages, undo: false);
    }
}
