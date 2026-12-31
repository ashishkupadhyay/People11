using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.ViewModels.Engine;
using Windows.ApplicationModel.DataTransfer;

namespace People.Views;

/// <summary>
/// A message's menu (UX-CHAT-18, plan-09 D2 test): one menu for the whole chat, made once in the
/// view's resources, opened from anywhere on the bubble (its words, picture, quote, card, time) with a
/// right-click, Shift+F10 or the Menu key. The bubble's words have no menu of their own, so "Select
/// All" doesn't show; selecting part of them with the mouse and Ctrl+C still work. Each command shows
/// only where it fits the message: Reply, React, Copy, Edit, Star or Unstar, Keep or Unkeep on a
/// disappearing message (E2), Pin or Unpin, and Delete (D2b, UX-CHAT-18), Info on the user's own messages (D3, UX-CHAT-115), and Forward (D5c, UX-CHAT-42).
/// A grid's menu, from any of its tiles, acts on the whole album, as the phone's (joined-build test):
/// Reply, Forward, Star, Pin and Delete take all of it, Copy its caption, and Save all (a grid's only)
/// saves every photo and video in one step; React, Edit and Info, which act on one message, aren't
/// there. One photo is pinned or saved from the viewer.
/// It is a <see cref="MenuFlyout"/>: WinUI opens it with the menu slide, down or up by where it has
/// room, and the taskbar flyout themes it as its other menus. A CommandBarFlyout with
/// AlwaysExpanded only fades in, since its slide belongs to expanding from the icon row (D2 test).
/// </summary>
public sealed partial class EngineConversationView
{
    /// <summary>The message whose menu is open: the menu's items aren't in the list's tree.</summary>
    private MessageItemViewModel? _menuItem;

    /// <summary>The part of the words selected when the menu opened; Copy copies it instead of the whole.</summary>
    private string? _menuSelection;

    private void MessagesList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var container = ContainerOf(args.OriginalSource as DependencyObject);
        if (container?.Content is not MessageItemViewModel item || Resources["MessageMenu"] is not MenuFlyout menu) return;
        // In an album the menu is the whole grid's, from any tile or the keyboard (joined-build test; before,
        // the clicked tile's, plan D4a choice B).
        var grid = item.IsAlbum;
        var selection = SelectedWords(container);
        var canReply = ViewModel.CanReplyTo(item);
        var canCopy = selection is not null || item.CopyText is not null;
        var canStar = ViewModel.CanStar(item);
        var starred = EngineConversationViewModel.IsStarred(item);
        var canPin = ViewModel.CanPin(item);
        var pinned = ViewModel.IsPinned(item);
        // Not sent (a cancelled or failed upload too, d9 retest): Try again and Delete, no Reply (UX-CHAT-29).
        var notSent = EngineConversationViewModel.NotSent(item).Count > 0;
        var canDelete = notSent || ViewModel.CanDeleteForEveryone(item) || ViewModel.CanDeleteForMe(item);
        var shown = new Dictionary<string, bool>
        {
            ["EngineMenuTryAgain"] = notSent,
            ["EngineMenuReply"] = canReply,
            ["EngineMenuReact"] = !grid && ViewModel.CanReactTo(item),
            ["EngineMenuForward"] = ViewModel.CanForward(item),
            ["EngineMenuSave"] = grid && ViewModel.CanSaveAll(item),
            ["EngineMenuCopy"] = canCopy,
            ["EngineMenuEdit"] = !grid && ViewModel.CanEdit(item),
            ["EngineMenuStar"] = canStar && !starred && !EngineConversationViewModel.Disappears(item),
            ["EngineMenuUnstar"] = canStar && starred,
            // In Star's place on a disappearing message, as the phone has it (E2).
            ["EngineMenuKeep"] = ViewModel.CanKeep(item),
            ["EngineMenuUnkeep"] = ViewModel.CanUnkeep(item),
            ["EngineMenuPin"] = canPin && !pinned,
            ["EngineMenuUnpin"] = canPin && pinned,
            ["EngineMenuInfo"] = !grid && ViewModel.CanShowInfo(item),
            ["EngineMenuDeleteLine"] = canDelete,
            ["EngineMenuDelete"] = canDelete,
        };
        if (!shown.ContainsValue(true)) return;
        foreach (var command in menu.Items)
        {
            if (shown.TryGetValue(AutomationProperties.GetAutomationId(command), out var show)) command.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        _menuItem = item;
        _menuSelection = selection;
        var options = new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard };
        // From the keyboard there is no point: the menu opens at the message.
        if (args.TryGetPosition(container, out var point)) options.Position = point;
        FlyoutWindow.ApplyMenuFlyoutTheming(menu, XamlRoot);
        menu.ShowAt(container, options);
        args.Handled = true;
    }

    private void MenuCopy_Click(object sender, RoutedEventArgs e)
    {
        var words = _menuSelection ?? _menuItem?.CopyText;
        _menuItem = null;
        _menuSelection = null;
        if (string.IsNullOrEmpty(words)) return;
        try
        {
            var package = new DataPackage();
            package.SetText(words);
            Clipboard.SetContent(package);
        }
        catch (COMException)
        {
            // Another app holds the clipboard for a moment: the menu can be opened again.
        }
    }

    /// <summary>The words the user selected in this bubble, if any: only text the bubble shows is looked at.</summary>
    private static string? SelectedWords(DependencyObject bubble)
    {
        var count = VisualTreeHelper.GetChildrenCount(bubble);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(bubble, i);
            var selected = child switch
            {
                TextBlock { IsTextSelectionEnabled: true } block => block.SelectedText,
                RichTextBlock rich => rich.SelectedText,
                _ => null,
            };
            if (!string.IsNullOrEmpty(selected)) return selected;
            if (SelectedWords(child) is { } deeper) return deeper;
        }
        return null;
    }
}
