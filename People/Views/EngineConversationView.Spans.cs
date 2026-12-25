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
        // Inside the window, so WinUI moves it left of the number when the number is near the right edge (C5
        // retest: the menu ran past the window's edge). A menu opened at a point in the words is small, and
        // it fits the narrowest window (UX-CTRL-11).
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = true };
        if (target.Chat is { } numberChat)
        {
            var chatWith = new MenuFlyoutItem { Text = Helpers.AppStrings.Format("EngineNumberChatWith", written), Icon = new FontIcon { Glyph = "\uE8BD" } };
            chatWith.Click += (_, _) => ((IMessageItemHost)ViewModel).OpenChat(numberChat);
            menu.Items.Add(chatWith);
        }
        var copy = new MenuFlyoutItem { Text = Helpers.AppStrings.Get("EngineNumberCopy"), Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => CopyNumber(written);
        menu.Items.Add(copy);
        // At the number itself: the text's place in the block, below its line.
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
