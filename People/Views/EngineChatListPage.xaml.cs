using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// The new core's chat list (plan-09 C1) and its open chat (C2). View-only code: it activates the
/// view model, reads on when a list nears its end, opens the chat picked, and handles Back inside
/// the archive and from a chat shown alone in a narrow window (UX-SHELL-10).
/// </summary>
public sealed partial class EngineChatListPage : Page
{
    /// <summary>Read on when fewer than this many screens of rows are left below.</summary>
    private const double ScreensLeftToLoad = 2;

    public EngineChatListViewModel ViewModel { get; }

    public EngineChatListPage()
    {
        NavigationCacheMode = NavigationCacheMode.Required;
        // Cached pages miss theme changes made while they are off screen (UX-COLOR-15).
        Helpers.CachedPageTheme.Follow(this);
        ViewModel = App.Current.Services.GetRequiredService<EngineChatListViewModel>();
        InitializeComponent();
        ConversationView.ViewModel = ViewModel.Conversation;
        ConversationView.BackRequested += (_, _) => GoBack();
        ViewModel.Conversation.Moved += OnChatMoved;
        ViewModel.Conversation.OpenAsked += OnOpenAsked;
        // The archive opening or closing leaves the chat's viewer too (C3b retest: a video kept playing).
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(EngineChatListViewModel.IsShowingArchived)) ConversationView.CloseViewer();
        };
        LayoutStates.CurrentStateChanged += (_, args) => ViewModel.Conversation.ShowBack = args.NewState == NarrowState;
        Loaded += (_, _) => ViewModel.Conversation.ShowBack = LayoutStates.CurrentState == NarrowState;

        // A list gets its template when it is first shown, so look again when its size changes.
        ChatsList.SizeChanged += (_, _) => WatchScrolling(ChatsList);
        ArchivedList.SizeChanged += (_, _) => WatchScrolling(ArchivedList);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = ViewModel.ActivateAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // Another page (Settings, another network): no video plays on in the cached page.
        ConversationView.CloseViewer();
        base.OnNavigatedFrom(e);
    }

    /// <summary>Back inside the archive goes to the chats. False when there is nothing to go back to here.</summary>
    public bool TryGoBack()
    {
        if (ViewModel.Conversation.CanGoBackToChat)
        {
            GoBack();
            return true;
        }
        if (ViewModel.Conversation.HasChat && ViewModel.Conversation.ShowBack)
        {
            CloseChat();
            return true;
        }
        if (!ViewModel.IsShowingArchived) return false;
        ViewModel.CloseArchivedCommand.Execute(null);
        return true;
    }

    private void Chats_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView { SelectedItem: ChatItemViewModel chat }) _ = ViewModel.OpenChatAsync(chat);
    }

    /// <summary>The header's Back: to the chat a contact card's "Message" left, or out of the chat.</summary>
    private async void GoBack()
    {
        if (ViewModel.Conversation.CanGoBackToChat && await ViewModel.GoBackToChatAsync() is { } chat)
        {
            ShowPicked(chat);
            return;
        }
        CloseChat();
    }

    private void CloseChat()
    {
        ViewModel.ForgetTrail();
        ViewModel.Conversation.Close();
        ChatsList.SelectedItem = null;
        ArchivedList.SelectedItem = null;
    }

    /// <summary>The open chat became part of another: that one opens in its place.</summary>
    private void OnChatMoved(object? sender, long into)
    {
        if (ViewModel.FindChat(into) is not { } chat)
        {
            CloseChat();
            return;
        }
        var list = ViewModel.Archived.Contains(chat) ? ArchivedList : ChatsList;
        list.SelectedItem = chat; // opens it, through SelectionChanged
    }

    /// <summary>
    /// A contact card's "Message" (C3c): their chat opens, also an archived one or one the list hasn't read.
    /// The list stays where it is: the chat is picked in it only when it shows there.
    /// </summary>
    private async void OnOpenAsked(object? sender, long chat)
    {
        if (await ViewModel.OpenLinkedChatAsync(chat) is { } opened) ShowPicked(opened);
    }

    /// <summary>Marks the open chat in the list on screen, or nothing when it isn't there. Opens nothing.</summary>
    private void ShowPicked(ChatItemViewModel chat)
    {
        var (list, other, rows) = ViewModel.IsShowingArchived
            ? (ArchivedList, ChatsList, ViewModel.Archived)
            : (ChatsList, ArchivedList, ViewModel.Chats);
        other.SelectedItem = null;
        // SelectionChanged then finds the chat open already (OpenChatAsync), so the way back stays.
        list.SelectedItem = rows.Contains(chat) ? chat : null;
        if (list.SelectedItem is not null) list.ScrollIntoView(chat);
    }

    /// <summary>A row came on the screen: its profile photo is asked for when due (C3b).</summary>
    private void Chats_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ChatItemViewModel chat) chat.Shown();
    }

    private void WatchScrolling(ListView list)
    {
        if (FindScrollViewer(list) is not { } scroller || scroller.Tag is ListView) return;
        scroller.Tag = list;
        scroller.ViewChanged += (_, _) =>
        {
            if (scroller.ScrollableHeight - scroller.VerticalOffset < scroller.ViewportHeight * ScreensLeftToLoad)
            {
                _ = ViewModel.LoadMoreAsync();
            }
        };
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroller) return scroller;
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindScrollViewer(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }
}
