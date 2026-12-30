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

        ViewModel.Conversation.Moved += OnChatMoved;
        ViewModel.Conversation.OpenAsked += OnOpenAsked;
        ViewModel.NoticeShown += OnNoticeShown;
        // The archive opening or closing leaves the chat's viewer too (C3b retest: a video kept playing).
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(EngineChatListViewModel.IsShowingArchived)) return;
            ConversationView.CloseViewer();
            FollowOpenChat();
            CanGoBackChanged?.Invoke(this, EventArgs.Empty);
        };
        ViewModel.Conversation.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(EngineConversationViewModel.HasChat) or nameof(EngineConversationViewModel.ShowBack)
                or nameof(EngineConversationViewModel.CanGoBackToChat))
            {
                CanGoBackChanged?.Invoke(this, EventArgs.Empty);
            }
            if (args.PropertyName == nameof(EngineConversationViewModel.ChatId))
            {
                FollowOpenChat();
                StagedOpen();
            }
            else if (args.PropertyName == nameof(EngineConversationViewModel.FirstScreenShown) && ViewModel.Conversation.FirstScreenShown)
            {
                DrillIn();
            }
        };
        // The open chat moving into the list on screen (unarchived on the phone) is picked there too.
        ChatsList.Items.VectorChanged += (_, args) => FollowInsertedChat(args.CollectionChange);
        ArchivedList.Items.VectorChanged += (_, args) => FollowInsertedChat(args.CollectionChange);
        LayoutStates.CurrentStateChanged += (_, args) =>
        {
            // Wide or narrow again: whatever a drill left half done or faded is shown as it is (C5 test).
            EndDrill();
            ViewModel.Conversation.ShowBack = args.NewState == NarrowState;
        };
        Loaded += (_, _) => ViewModel.Conversation.ShowBack = LayoutStates.CurrentState == NarrowState;

        // A press on a row starts reading its chat; the list selects on the release (C5 follow-up).
        // Handled events too: the row's ListViewItem marks the press handled.
        ChatsList.AddHandler(PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(Chats_PointerPressed), true);
        ArchivedList.AddHandler(PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(Chats_PointerPressed), true);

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

    /// <summary>
    /// There is somewhere to go back to in this page: the chat a contact card's "Message" left, out of
    /// a chat shown alone in a narrow window, or out of the archive. The title bar's Back shows while
    /// there is, and is the only Back (UX-SHELL-10, d8 retest: the chat's header and the archive had
    /// their own as well).
    /// </summary>
    public bool CanGoBack =>
        ViewModel.Conversation.CanGoBackToChat || (ViewModel.Conversation.HasChat && ViewModel.Conversation.ShowBack) || ViewModel.IsShowingArchived;

    /// <summary>The chat's media viewer is open: Back closes it.</summary>
    public bool IsViewerOpen => ConversationView.IsViewerOpen;

    /// <summary><see cref="CanGoBack"/> may have changed.</summary>
    public event EventHandler? CanGoBackChanged;

    /// <summary>Back: the viewer closes first, then as <see cref="CanGoBack"/> says. False when there is nothing to go back to here.</summary>
    public bool TryGoBack()
    {
        if (ConversationView.IsViewerOpen)
        {
            ConversationView.CloseViewer();
            return true;
        }
        if (ViewModel.Conversation.CanGoBackToChat)
        {
            GoBack();
            return true;
        }
        if (ViewModel.Conversation.HasChat && ViewModel.Conversation.ShowBack)
        {
            CloseChat();
            FocusList();
            return true;
        }
        if (!ViewModel.IsShowingArchived) return false;
        ViewModel.CloseArchivedCommand.Execute(null);
        FocusList();
        return true;
    }

    /// <summary>
    /// After Back, keyboard focus goes to the list on screen: the title bar's Back it was on may have
    /// gone with nowhere left to go back to (UX-KBD-01).
    /// </summary>
    private void FocusList() =>
        DispatcherQueue.TryEnqueue(() => (ViewModel.IsShowingArchived ? ArchivedList : ChatsList).Focus(FocusState.Programmatic));

    private void Chats_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView { SelectedItem: ChatItemViewModel chat }) _ = ViewModel.OpenChatAsync(chat);
    }

    /// <summary>
    /// The left button or a pen's tip on a row. Not touch: there a press mostly starts a pan of the list,
    /// and each would read a chat for nothing.
    /// </summary>
    private void Chats_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch || sender is not UIElement list) return;
        if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is ChatItemViewModel chat)
        {
            ViewModel.PrepareChat(chat);
            // Picked with the mouse or a pen: the message box takes focus once it opens (D1).
            ConversationView.FocusBoxOnOpen(chat.Id);
        }
    }

    /// <summary>Back from a chat: to the chat a contact card's "Message" left, or out of the chat.</summary>
    private async void GoBack()
    {
        if (ViewModel.Conversation.CanGoBackToChat && await ViewModel.GoBackToChatAsync() is not null)
        {
            ShowPicked();
            return;
        }
        CloseChat();
    }

    private void CloseChat()
    {
        ViewModel.ForgetTrail();
        ViewModel.Conversation.Close();
        FollowOpenChat();
    }

    /// <summary>
    /// The list on screen picks the open chat, or nothing when it isn't there; the other list picks
    /// nothing (C4 retest: back from the archive, the list kept an older chat picked while another
    /// was open, and a click on it did nothing, as a picked row raises no SelectionChanged). Picking
    /// the open chat opens nothing again (OpenChatAsync). UX-CHAT-71.
    /// </summary>
    private void FollowOpenChat()
    {
        var (shown, hidden, rows) = ViewModel.IsShowingArchived
            ? (ArchivedList, ChatsList, ViewModel.Archived)
            : (ChatsList, ArchivedList, ViewModel.Chats);
        hidden.SelectedItem = null;
        var open = ViewModel.Conversation.ChatId;
        var chat = open == 0 ? null : rows.FirstOrDefault(row => row.Id == open);
        if (!ReferenceEquals(shown.SelectedItem, chat)) shown.SelectedItem = chat;
    }

    private void FollowInsertedChat(Windows.Foundation.Collections.CollectionChange change)
    {
        if (change is Windows.Foundation.Collections.CollectionChange.ItemInserted or Windows.Foundation.Collections.CollectionChange.Reset) FollowOpenChat();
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
        if (await ViewModel.OpenLinkedChatAsync(chat) is not null) ShowPicked();
    }

    /// <summary>Marks the open chat in the list on screen, or nothing when it isn't there, and shows its row. Opens nothing.</summary>
    private void ShowPicked()
    {
        // SelectionChanged then finds the chat open already (OpenChatAsync), so the way back stays.
        FollowOpenChat();
        var list = ViewModel.IsShowingArchived ? ArchivedList : ChatsList;
        if (list.SelectedItem is not null) list.ScrollIntoView(list.SelectedItem);
    }

    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    /// <summary>The chat waits unseen over the list for its first screen, to drill in (UX-MOTION-02).</summary>
    private bool _drillWaiting;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _drill;

    /// <summary>
    /// Alone in a narrow window (now, and the taskbar flyout later) a chat is another page: it drills in
    /// from the list and drills out back to it, with WinUI's own drill animations (UX-MOTION-02). The list
    /// stays on screen until the chat's first screen is drawn, so the whole chat comes in at once. Both
    /// targets are set: with the entering one alone the animation moves nothing (C4 retest 3, measured in
    /// a test app: the page just appeared; with both it fades and grows in over about 400 ms).
    /// Beside the list, the chat's messages slide up instead (UX-MOTION-07, in the chat's view).
    /// </summary>
    private void StagedOpen()
    {
        var conversation = ViewModel.Conversation;
        var animate = _uiSettings.AnimationsEnabled && conversation.ShowBack;
        if (conversation.HasNoChat)
        {
            ShowDetailNow();
            if (animate) Drill(new Microsoft.UI.Xaml.Media.Animation.DrillOutThemeAnimation { EntranceTarget = ListGrid, ExitTarget = DetailGrid });
            return;
        }
        if (!animate || conversation.FirstScreenShown) return;
        _drillWaiting = true;
        DetailGrid.Opacity = 0;
        DetailGrid.IsHitTestVisible = false;
    }

    private void DrillIn()
    {
        if (!_drillWaiting) return;
        ShowDetailNow();
        Drill(new Microsoft.UI.Xaml.Media.Animation.DrillInThemeAnimation { EntranceTarget = DetailGrid, ExitTarget = ListGrid });
    }

    private void ShowDetailNow()
    {
        _drillWaiting = false;
        DetailGrid.Opacity = 1;
        DetailGrid.IsHitTestVisible = true;
    }

    /// <summary>
    /// A drill's end values hold until its storyboard stops: drilled out, the chat's side stayed faded out,
    /// so a narrow window widened afterwards showed nothing there, also for a chat picked then (C5 test).
    /// So it stops once it has played, when the side it faded out is hidden anyway, and on a change of
    /// width; stopped, both sides are back at their own opacity.
    /// </summary>
    private void Drill(Microsoft.UI.Xaml.Media.Animation.Timeline animation)
    {
        _drill?.Stop();
        var drill = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        drill.Children.Add(animation);
        drill.Completed += (_, _) =>
        {
            if (!ReferenceEquals(drill, _drill)) return;
            drill.Stop();
            _drill = null;
        };
        _drill = drill;
        drill.Begin();
    }

    private void EndDrill()
    {
        _drill?.Stop();
        _drill = null;
        ShowDetailNow();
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
