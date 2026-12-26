using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using People.Core.Engine;
using People.ViewModels.Engine;
using Windows.ApplicationModel.DataTransfer;

namespace People.Views;

/// <summary>
/// Mentions and phone numbers in a bubble's words (plan-09 C4 item 5, UX-CHAT-76). A mention opens the
/// person's chat in this chat's place, as a contact card's "Message" does. A number opens a menu at
/// itself: "Chat with" when People has a chat with it (only the store is asked, never WhatsApp,
/// plan C4 decision 4), and "Copy number", which keeps it out of the clipboard's history.
/// </summary>
public sealed partial class EngineConversationView
{
    internal void SpanTarget_Click(RichTextBlock block, Hyperlink link, SpanTarget target, string written)
    {
        if (target.Kind == SpanTargetKind.Mention)
        {
            if (target.Chat is { } chat) ((IMessageItemHost)ViewModel).OpenChat(chat);
            return;
        }
        if (target.Kind != SpanTargetKind.Number) return;
        // A menu in its own window, as WinUI opens one by default: below and right of the number, also past the
        // window's edge, which Ashish likes (UX-CTRL-11, C5 retest 2).
        var menu = new MenuFlyout();
        if (target.Chat is { } numberChat)
        {
            var chatWith = new MenuFlyoutItem { Text = Helpers.AppStrings.Format("EngineNumberChatWith", written), Icon = new FontIcon { Glyph = "\uE8BD" } };
            chatWith.Click += (_, _) => ((IMessageItemHost)ViewModel).OpenChat(numberChat);
            menu.Items.Add(chatWith);
        }
        var copy = new MenuFlyoutItem { Text = Helpers.AppStrings.Get("EngineNumberCopy"), Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => CopyNumber(written);
        menu.Items.Add(copy);
        // At the number itself, below its line; without a point the menu would open at the whole block.
        var at = link.ContentStart.GetCharacterRect(Microsoft.UI.Xaml.Documents.LogicalDirection.Forward);
        menu.ShowAt(block, new FlyoutShowOptions { Position = new Windows.Foundation.Point(at.X, at.Bottom), Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }

    private static void CopyNumber(string written)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(written);
            Clipboard.SetContentWithOptions(package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        }
        catch (COMException)
        {
            // Another app holds the clipboard for a moment: the menu can be opened again.
        }
    }
}
