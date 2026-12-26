using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using People.Core.Engine;
using People.Helpers;
using Windows.System;
using Windows.UI.Core;

namespace People.Views;

/// <summary>
/// The message box's view-only part (plan-09 D1): Enter sends and Shift+Enter starts a line, but
/// never while an IME is composing (Enter there commits the composition); the box takes focus when a
/// chat was opened with the mouse or a pen, not while the keyboard walks the chat list; the chat
/// scrolls to the newest after a send; and the not-sent row's Try again and Delete.
/// </summary>
public sealed partial class EngineConversationView
{
    private bool _composing;
    private long _focusBoxOnOpen;

    /// <summary>Chat <paramref name="chat"/> was picked with the mouse or a pen: the box takes focus once it shows.</summary>
    public void FocusBoxOnOpen(long chat) => _focusBoxOnOpen = chat;

    // Instance methods: x:Bind calls them on the view.
    public string CantWriteText(ChatWriting writing) => writing switch
    {
        ChatWriting.AdminsOnly => AppStrings.Get("EngineCantWriteAdmins"),
        ChatWriting.NotMember => AppStrings.Get("EngineCantWriteLeft"),
        ChatWriting.Broadcast => AppStrings.Get("EngineCantWriteBroadcast"),
        _ => string.Empty,
    };

    /// <summary>Send, or Save with a check mark while a message is edited (UX-CHAT-43).</summary>
    public string SendGlyph(bool editing) => editing ? "\uE73E" : "\uE724";

    public string SendLabel(bool editing) => AppStrings.Get(editing ? "EngineSaveEdit" : "EngineSendLabel");

    public string ProblemText(EngineError? problem) => problem switch
    {
        null => string.Empty,
        EngineError.TooLong => AppStrings.Get("EngineSendTooLong"),
        EngineError.CantWrite => AppStrings.Get("EngineCantWriteAdmins"),
        _ => AppStrings.Get("EngineSendFailed"),
    };

    private void WatchComposer(bool on)
    {
        if (on) ViewModel.Composer.Sent += OnSent;
        else ViewModel.Composer.Sent -= OnSent;
        WatchLink(on);
    }

    /// <summary>After the chat opened (<see cref="OnScrollRequested"/>).</summary>
    private void FocusBoxIfAsked()
    {
        var asked = _focusBoxOnOpen == ViewModel.ChatId;
        _focusBoxOnOpen = 0;
        if (asked && ViewModel.Composer.CanWrite) MessageBox.Focus(FocusState.Programmatic);
    }

    private void OnMessageBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Esc ends an edit unsaved (UX-CHAT-43); the draft comes back.
        if (e.Key == VirtualKey.Escape && ViewModel.Composer.IsEditing && !_composing)
        {
            e.Handled = true;
            ViewModel.Composer.CancelEdit();
            return;
        }
        // Esc closes the reply bar (UX-CHAT-23); the text stays.
        if (e.Key == VirtualKey.Escape && ViewModel.Composer.IsReplying && !_composing)
        {
            e.Handled = true;
            ViewModel.Composer.CancelReply();
            return;
        }
        if (e.Key != VirtualKey.Enter || _composing || !ViewModel.EnterSends) return;
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        if ((shift & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down) return;
        // Enter never makes a line, also with nothing to send.
        e.Handled = true;
        _ = ViewModel.Composer.SendAsync();
    }

    private void OnMessageBoxCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _composing = true;

    private void OnMessageBoxCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _composing = false;

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        _ = ViewModel.Composer.SendAsync();
        // The button goes with the text: the focus stays in the box, to write on.
        MessageBox.Focus(FocusState.Programmatic);
    }

    /// <summary>The text is stored: the newest shows, and the new bubble comes in at the bottom (KeepLastItemInView).</summary>
    private void OnSent(object? sender, long message)
    {
        var items = ViewModel.Items;
        if (items.Count > 0 && !ViewModel.IsAtBottom) MessagesList.ScrollIntoView(items[^1], ScrollIntoViewAlignment.Leading);
    }

    /// <summary>The not-sent row's click or menu (UX-CHAT-29).</summary>
    internal void Unsent(object sender, bool again)
    {
        if ((sender as FrameworkElement)?.DataContext is ViewModels.Engine.MessageItemViewModel item) _ = ViewModel.UnsentAsync(item, again);
    }
}
