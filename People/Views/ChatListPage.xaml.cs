using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using People.ViewModels;

namespace People.Views;

public sealed partial class ChatListPage : Page
{
    public ChatListViewModel ViewModel { get; }

    private bool _isFlyout = false;
    private static int s_firstRenderMeasured;

    private static readonly Microsoft.UI.Xaml.Media.Imaging.SvgImageSource _lightDoodleSource = new(new Uri("ms-appx:///Assets/Background/whatsapp_doodle_light.svg"));
    private static readonly Microsoft.UI.Xaml.Media.Imaging.SvgImageSource _darkDoodleSource = new(new Uri("ms-appx:///Assets/Background/whatsapp_doodle_dark.svg"));

    public event EventHandler<People.Core.Models.Chat>? ConversationOpened;
    public event EventHandler? ConversationClosed;

    public ChatListPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<ChatListViewModel>();
        InitializeComponent();
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        // Cached pages miss theme changes made while they are off screen (UX-COLOR-15).
        Helpers.CachedPageTheme.Follow(this);
        
        DetailFrame.Navigated += DetailFrame_Navigated;
        this.SizeChanged += ChatListPage_SizeChanged;
        this.Loaded += (s, e) =>
        {
            UpdateEmptyStateAnimation(_platformId);
            // WinUI announces an InfoBar's opening only through an existing peer (as UX-CHAT-34 found).
            Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(OfflineBar);
            if (this.XamlRoot != null && FlyoutWindow.CurrentFlyoutWindow != null && this.XamlRoot == FlyoutWindow.CurrentFlyoutWindow.Content?.XamlRoot)
            {
                _isFlyout = true;
                ApplyFlyoutTheming(FlyoutWindow.CurrentFlyoutResources);
            }
            UpdateAdaptiveLayout(this.ActualWidth > 0 ? this.ActualWidth : 800);
        };
        this.ActualThemeChanged += (s, e) =>
        {
            UpdateEmptyStateAnimation(_platformId);
            if (OnboardingDoodleCanvas != null)
            {
                UpdateOnboardingDoodleTiles(OnboardingDoodleCanvas.ActualWidth, OnboardingDoodleCanvas.ActualHeight);
            }
        };

        ViewModel.RequestSlideToQr += (s, e) => PlaySlideToQrAnimation();
        ViewModel.RequestDrillInToSync += (s, e) => PlayDrillInToSyncAnimation();
        ViewModel.RequestDrillInToMain += (s, e) => PlayDrillInToMainAnimation();
        ViewModel.RequestCloseDetail += (s, e) => CloseDetail();
        ViewModel.ChatsReordering += (s, e) => RememberSelectionAndFocus(e);
        ViewModel.ChatsReordered += (s, e) => RestoreSelectionAndFocus();

        UpdateOverlayVisibilities();

        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ChatListViewModel.IsWelcomeVisible) ||
                e.PropertyName == nameof(ChatListViewModel.IsQrLinkVisible) ||
                e.PropertyName == nameof(ChatListViewModel.IsInitialSyncing))
            {
                UpdateOverlayVisibilities();
            }
        };

        NewChatFlyout.Opened += (s, e) =>
        {
            SearchContactsBox.Text = string.Empty;
            ViewModel.FilterContacts(string.Empty);
            _ = ViewModel.RebuildContactsAsync();
        };

        MeasureFirstChatListRender();
    }

    private object? _selectedBeforeReorder;
    private object? _focusedBeforeReorder;
    private bool _listHadFocusBeforeReorder;
    private Microsoft.UI.Xaml.FocusState _focusStateBeforeReorder;

    // A chat that changes place is taken out of the list and put back (ListReorder), which clears
    // its highlight and takes its keyboard focus. Both come back here, but only where that can't
    // scroll the list: WinUI scrolls to a focused row that is taken out of a scrolled list, and to
    // a SelectedItem set while the list has focus (UX-CHAT-46, measured 2026-12-18).
    private void RememberSelectionAndFocus(IReadOnlyList<People.Core.Models.Chat> newOrder)
    {
        _selectedBeforeReorder = ChatsListView.SelectedItem;
        _focusedBeforeReorder = null;
        _listHadFocusBeforeReorder = false;

        if (XamlRoot == null || ChatsListView.ItemsPanelRoot is not ItemsStackPanel panel ||
            Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem row ||
            ChatsListView.ItemFromContainer(row) is not People.Core.Models.Chat focused)
        {
            return;
        }

        _listHadFocusBeforeReorder = true;
        _focusStateBeforeReorder = row.FocusState;
        int first = panel.FirstVisibleIndex, last = panel.LastVisibleIndex;
        int from = ChatsListView.IndexFromContainer(row);
        int to = IndexIn(newOrder, focused);
        if (to == from) return;
        if (to >= first && to <= last)
        {
            _focusedBeforeReorder = focused;
            return;
        }

        // The focused chat leaves the view: the nearest chat that stays takes the focus first.
        var candidates = Enumerable.Range(from + 1, Math.Max(0, last - from))
            .Concat(Enumerable.Range(first, Math.Max(0, from - first)).Reverse());
        foreach (int i in candidates)
        {
            if (IndexIn(newOrder, ChatsListView.Items[i]) >= first &&
                ChatsListView.ContainerFromIndex(i) is ListViewItem neighbour)
            {
                neighbour.Focus(_focusStateBeforeReorder);
                return;
            }
        }
    }

    private void RestoreSelectionAndFocus()
    {
        var selected = _selectedBeforeReorder;
        var focused = _focusedBeforeReorder;
        _selectedBeforeReorder = null;
        _focusedBeforeReorder = null;

        if (_listHadFocusBeforeReorder) ChatsListView.UpdateLayout();

        if (selected != null && ChatsListView.SelectedItem == null &&
            (!_listHadFocusBeforeReorder || IsChatInView(selected)))
        {
            ChatsListView.SelectedItem = selected;
        }

        if (focused != null && IsChatInView(focused) &&
            ChatsListView.ContainerFromItem(focused) is ListViewItem { FocusState: Microsoft.UI.Xaml.FocusState.Unfocused } row)
        {
            row.Focus(_focusStateBeforeReorder);
        }
    }

    private bool IsChatInView(object chat)
    {
        int index = ChatsListView.Items.IndexOf(chat);
        return index >= 0 && ChatsListView.ItemsPanelRoot is ItemsStackPanel panel &&
            index >= panel.FirstVisibleIndex && index <= panel.LastVisibleIndex;
    }

    private static int IndexIn(IReadOnlyList<People.Core.Models.Chat> chats, object chat)
    {
        for (int i = 0; i < chats.Count; i++)
        {
            if (ReferenceEquals(chats[i], chat)) return i;
        }
        return -1;
    }
    /// <summary>
    /// Logs when the chat list first shows a row with a size, then, once the UI thread has
    /// nothing more urgent to do, "chatlist-idle" with a startup summary and memory snapshots
    /// (plan-09 A1). The handler removes itself after the first row.
    /// </summary>
    private void MeasureFirstChatListRender()
    {
        // Once per process: the taskbar flyout has its own ChatListPage.
        if (Volatile.Read(ref s_firstRenderMeasured) != 0) return;

        EventHandler<object>? onLayout = null;
        onLayout = (s, e) =>
        {
            if (Volatile.Read(ref s_firstRenderMeasured) != 0)
            {
                ChatsListView.LayoutUpdated -= onLayout;
                return;
            }
            if (ChatsListView.ContainerFromIndex(0) is not Microsoft.UI.Xaml.FrameworkElement { ActualHeight: > 0 })
            {
                return;
            }
            ChatsListView.LayoutUpdated -= onLayout;
            if (Interlocked.Exchange(ref s_firstRenderMeasured, 1) != 0) return;
            People.Core.Diagnostics.PerfLog.Milestone("chatlist-first-render", ViewModel.Chats.Count);

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                People.Core.Diagnostics.PerfLog.Milestone("chatlist-idle", ViewModel.Chats.Count);
                People.Core.Diagnostics.PerfLog.StartupSummary();
                _ = Task.Run(async () =>
                {
                    People.Core.Diagnostics.PerfLog.MemorySnapshot("after-chatlist-idle");
                    await Task.Delay(TimeSpan.FromSeconds(30));
                    People.Core.Diagnostics.PerfLog.MemorySnapshot("30s-after-chatlist-idle");
                });
            });
        };
        ChatsListView.LayoutUpdated += onLayout;
    }

    private void UpdateOverlayVisibilities()
    {
        if (ViewModel.IsWelcomeVisible || ViewModel.IsQrLinkVisible || ViewModel.IsInitialSyncing)
        {
            MainContentGrid.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            if (ViewModel.IsWelcomeVisible)
            {
                WelcomeOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                WelcomeOverlay.Opacity = 1.0;
                WelcomeTransform.TranslateX = 0;
            }
            else
            {
                WelcomeOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }

            if (ViewModel.IsQrLinkVisible)
            {
                QrLinkOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                QrLinkOverlay.Opacity = 1.0;
                QrLinkTransform.TranslateX = 0;
            }
            else
            {
                QrLinkOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }

            if (ViewModel.IsInitialSyncing)
            {
                SyncingOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            }
            else
            {
                SyncingOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }

            if (ViewModel.IsOnboardingActive)
            {
                OnboardingDoodleHost.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            }
            else
            {
                OnboardingDoodleHost.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }
            CloseDetail();
        }
        else
        {
            MainContentGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            MainContentGrid.Opacity = 1.0;
            MainLayoutTransform.ScaleX = 1.0;
            MainLayoutTransform.ScaleY = 1.0;
            WelcomeOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            QrLinkOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            SyncingOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            OnboardingDoodleHost.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            SchedulePrewarmDetailPage();
        }
    }

    private bool _isPrewarmingDetail;
    private bool _hasPrewarmedDetail;

    private void SchedulePrewarmDetailPage()
    {
        if (_hasPrewarmedDetail || DetailFrame.Content is ConversationPage) return;
        _hasPrewarmedDetail = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (DetailFrame.Content is ConversationPage ||
                ViewModel.IsWelcomeVisible ||
                ViewModel.IsQrLinkVisible ||
                ViewModel.IsInitialSyncing)
            {
                if (DetailFrame.Content is not ConversationPage)
                    _hasPrewarmedDetail = false;
                return;
            }

            _isPrewarmingDetail = true;
            try
            {
                DetailFrame.Navigate(
                    typeof(ConversationPage),
                    null,
                    new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
                DetailFrame.Navigate(
                    typeof(Page),
                    null,
                    new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            }
            catch { }
            finally
            {
                _isPrewarmingDetail = false;
            }

            DetailFrame.IsHitTestVisible = false;
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            DetailFrame.BackStack.Clear();
        });
    }

    private void ChatListPage_SizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e)
    {
        UpdateAdaptiveLayout(e.NewSize.Width);
    }

    private void DetailFrame_Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        if (_isPrewarmingDetail)
        {
            DetailFrame.IsHitTestVisible = false;
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            return;
        }

        bool hasConv = DetailFrame.Content is ConversationPage;
        if (!hasConv)
        {
            _isClosingDetail = false;
            if (_narrowSlideStoryboard == null)
            {
                DetailFrame.IsHitTestVisible = false;
                DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }
        }
        else if (_narrowSlideStoryboard == null)
        {
            DetailFrame.IsHitTestVisible = true;
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        }

        if (hasConv && DetailFrame.Content is ConversationPage convPage)
        {
            if (_isFlyout)
            {
                convPage.ApplyFlyoutTheming(FlyoutWindow.CurrentFlyoutResources);
            }

            // Keep only the root blank Page in BackStack so closing detail always returns to the chat list in one step
            for (int i = DetailFrame.BackStack.Count - 1; i >= 0; i--)
            {
                if (DetailFrame.BackStack[i].SourcePageType == typeof(ConversationPage))
                {
                    DetailFrame.BackStack.RemoveAt(i);
                }
            }
        }
        
        // If we navigated back to the blank page, clear the backstack so we don't build it up
        if (!hasConv && DetailFrame.CanGoBack)
        {
            DetailFrame.BackStack.Clear();
        }

        UpdateAdaptiveLayout(this.ActualWidth);
        UpdateAccentColor();

        if (!hasConv)
        {
            ConversationClosed?.Invoke(this, EventArgs.Empty);
        }
    }
    
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _narrowSlideStoryboard;
    private int _narrowNavGeneration;
    private bool _isClosingDetail;
    private Microsoft.UI.Xaml.Style? _baseNewChatFlyoutStyle;
    private string? _platformId = "WhatsApp";
    private string? _lastEmptyStateKey;
    
    public void UpdateAccentColor()
    {
        if (_isFlyout) return;

        var themeService = App.Current.Services.GetRequiredService<People.Core.Interfaces.IThemeService>();
        string? activePlatform = _platformId;

        if (DetailFrame.Content is ConversationPage convPage && convPage.ViewModel.CurrentChat != null)
        {
            var chat = convPage.ViewModel.CurrentChat;
            activePlatform = !string.IsNullOrWhiteSpace(chat.PlatformId)
                ? chat.PlatformId
                : chat.Id?.StartsWith("wa_") == true
                    ? "WhatsApp"
                    : chat.Id?.StartsWith("tg_") == true
                        ? "Telegram"
                        : _platformId;
        }

        themeService.SetActivePlatform(activePlatform);
        
        UpdateEmptyStateAnimation(activePlatform);
    }
    
    private void UpdateEmptyStateAnimation(string? platformId)
    {
        if (EmptyStatePlayer == null || PlaceholderGrid?.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;
        
        // Use App.Current.RequestedTheme as baseline, or the element theme if overridden
        bool isDark = App.Current.RequestedTheme == Microsoft.UI.Xaml.ApplicationTheme.Dark;
        if (this.ActualTheme != Microsoft.UI.Xaml.ElementTheme.Default)
        {
            isDark = this.ActualTheme == Microsoft.UI.Xaml.ElementTheme.Dark;
        }

        string themeSuffix = isDark ? "white" : "black";
        string prefix = (platformId ?? "sms").ToLower(); 
        string key = $"{prefix}_{themeSuffix}";

        if (_lastEmptyStateKey != key || EmptyStatePlayer.Source == null)
        {
            _lastEmptyStateKey = key;
            switch(prefix)
            {
                case "whatsapp": 
                    EmptyStatePlayer.Source = themeSuffix == "white" ? new AnimatedVisuals.Whatsapp_animated_reveal_white() : new AnimatedVisuals.Whatsapp_animated_reveal_black();
                    break;
                case "sms": 
                    EmptyStatePlayer.Source = themeSuffix == "white" ? new AnimatedVisuals.Chat_animated_white() : new AnimatedVisuals.Chat_animated_black();
                    break;
                case "telegram": 
                    EmptyStatePlayer.Source = themeSuffix == "white" ? new AnimatedVisuals.Telegram_animated_white() : new AnimatedVisuals.Telegram_animated_black();
                    break;
                case "signal": 
                    EmptyStatePlayer.Source = themeSuffix == "white" ? new AnimatedVisuals.Signal_animated_reveal_white() : new AnimatedVisuals.Signal_animated_reveal_black();
                    break;
                case "discord": 
                    EmptyStatePlayer.Source = themeSuffix == "white" ? new AnimatedVisuals.Discord_animated_reveal_filled_white() : new AnimatedVisuals.Discord_animated_reveal_filled_black();
                    break;
                default: 
                    EmptyStatePlayer.Source = themeSuffix == "white" ? new AnimatedVisuals.Chat_animated_white() : new AnimatedVisuals.Chat_animated_black();
                    break;
            }
        }

        // Explicitly play once with looped: false so it never loops when re-navigating to the page
        _ = EmptyStatePlayer.PlayAsync(0, 1, false);
    }
    
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is string param)
        {
            if (param == "Flyout")
            {
                _isFlyout = true;
                _platformId = "WhatsApp";
                ApplyFlyoutTheming(FlyoutWindow.CurrentFlyoutResources);
            }
            else
            {
                _platformId = param;
            }
        }
        
        if (DetailFrame.Content == null)
        {
            DetailFrame.Navigate(typeof(Page), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
        }

        bool hasConv = DetailFrame.Content is ConversationPage;
        bool isNarrow = (this.ActualWidth > 0 ? this.ActualWidth : 340) < 640;
        DetailFrame.IsHitTestVisible = hasConv;
        DetailFrame.Visibility = hasConv ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        if (ListGrid != null)
        {
            ListGrid.Visibility = (isNarrow && hasConv) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
            ListGrid.Opacity = 1.0;
        }
        if (ListTransform != null) ListTransform.X = 0;
        if (DetailTransform != null) DetailTransform.X = 0;
        DetailFrame.Opacity = 1.0;

        if (ViewModel.IsWelcomeVisible || ViewModel.IsQrLinkVisible || ViewModel.IsInitialSyncing)
        {
            MainContentGrid.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        else
        {
            MainContentGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            MainContentGrid.Opacity = 1.0;
            SchedulePrewarmDetailPage();
        }

        UpdateAccentColor();
    }

    private void UpdateAdaptiveLayout(double width)
    {
        var mainVm = App.Current.Services.GetRequiredService<MainWindowViewModel>();
        bool hasConversation = DetailFrame.Content is ConversationPage;

        if (width < 640)
        {
            bool showConv = hasConversation && !_isClosingDetail;
            mainVm.IsBackEnabled = showConv;
            PlaceholderGrid.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;

            if (_narrowSlideStoryboard == null)
            {
                if (ListGrid != null)
                {
                    ListGrid.Visibility = showConv ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
                    ListGrid.IsHitTestVisible = !showConv;
                    ListGrid.Opacity = 1.0;
                }
                if (ListTransform != null) ListTransform.X = 0;
                if (DetailTransform != null) DetailTransform.X = 0;
                DetailFrame.Visibility = showConv ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
                DetailFrame.IsHitTestVisible = showConv;
                DetailFrame.Opacity = 1.0;
            }
        }
        else
        {
            StopNarrowSlideAnimation();
            _isClosingDetail = false;

            if (ListGrid != null)
            {
                ListGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                ListGrid.IsHitTestVisible = true;
                ListGrid.Opacity = 1.0;
            }
            if (ListTransform != null) ListTransform.X = 0;
            if (DetailTransform != null) DetailTransform.X = 0;
            DetailFrame.Opacity = 1.0;
            DetailFrame.Visibility = hasConversation ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
            DetailFrame.IsHitTestVisible = hasConversation;

            // Wide State handled by VisualStateManager
            var navService = App.Current.Services.GetRequiredService<People.Core.Interfaces.INavigationService>();
            mainVm.IsBackEnabled = navService.CanGoBack;
            PlaceholderGrid.Visibility = hasConversation ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        }
    }

    private void ChatList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is People.Core.Models.Chat chat)
        {
            OpenChatInDetail(chat);
        }
    }

    private void StopNarrowSlideAnimation()
    {
        if (_narrowSlideStoryboard != null)
        {
            _narrowSlideStoryboard.Stop();
            _narrowSlideStoryboard = null;
        }
    }

    private void StartNarrowSlideAnimation(bool opening, double width, int gen, Action onCompleted)
    {
        StopNarrowSlideAnimation();

        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase
        {
            EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
        };
        var duration = TimeSpan.FromMilliseconds(220);

        double detailFrom = opening ? width : 0;
        double detailTo = opening ? 0 : width;
        double listFrom = opening ? 0 : -width * 0.25;
        double listTo = opening ? -width * 0.25 : 0;
        double listOpacityFrom = opening ? 1.0 : 0.0;
        double listOpacityTo = opening ? 0.0 : 1.0;

        DetailTransform.X = detailFrom;
        ListTransform.X = listFrom;
        ListGrid.Opacity = listOpacityFrom;

        var detailAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = detailFrom,
            To = detailTo,
            Duration = duration,
            EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(detailAnim, DetailTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(detailAnim, "X");

        var listSlideAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = listFrom,
            To = listTo,
            Duration = duration,
            EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(listSlideAnim, ListTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(listSlideAnim, "X");

        var listFadeAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = listOpacityFrom,
            To = listOpacityTo,
            Duration = duration,
            EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(listFadeAnim, ListGrid);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(listFadeAnim, "Opacity");

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(detailAnim);
        sb.Children.Add(listSlideAnim);
        sb.Children.Add(listFadeAnim);
        _narrowSlideStoryboard = sb;

        sb.Completed += (_, _) =>
        {
            if (_narrowNavGeneration != gen) return;
            _narrowSlideStoryboard = null;
            onCompleted();
        };
        sb.Begin();
    }

    private void StartWideSlideInAnimation(int gen)
    {
        StopNarrowSlideAnimation();

        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase
        {
            EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
        };
        var duration = TimeSpan.FromMilliseconds(190);

        DetailFrame.Opacity = 1.0;
        DetailTransform.X = 56;

        var slideAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 56,
            To = 0,
            Duration = duration,
            EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(slideAnim, DetailTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(slideAnim, "X");

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(slideAnim);
        _narrowSlideStoryboard = sb;

        sb.Completed += (_, _) =>
        {
            if (_narrowNavGeneration != gen) return;
            _narrowSlideStoryboard = null;
            DetailTransform.X = 0;
            DetailFrame.Opacity = 1.0;
            if (DetailFrame.Content is ConversationPage)
            {
                PlaceholderGrid.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }
        };
        sb.Begin();
    }

    public void OpenChatInDetail(People.Core.Models.Chat chat)
    {
        if (chat == null) return;
        People.Core.Diagnostics.PerfLog.NoteChatClick();

        double width = ActualWidth > 0 ? ActualWidth : 340;
        bool isNarrow = width < 640;

        if (DetailFrame.Content is ConversationPage existingConvPage &&
            existingConvPage.ViewModel.CurrentChat?.Id == chat.Id &&
            !_isClosingDetail)
        {
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            DetailFrame.IsHitTestVisible = true;
            DetailFrame.Opacity = 1.0;
            if (isNarrow && ListGrid != null)
            {
                ListGrid.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            }
            return;
        }

        if (isNarrow)
        {
            int gen = ++_narrowNavGeneration;
            _isClosingDetail = false;
            StopNarrowSlideAnimation();

            DetailFrame.Opacity = 1.0;
            ListGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            ListGrid.IsHitTestVisible = false;
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            DetailFrame.IsHitTestVisible = true;

            DetailFrame.Navigate(
                typeof(ConversationPage),
                chat,
                new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());

            ConversationOpened?.Invoke(this, chat);

            StartNarrowSlideAnimation(opening: true, width, gen, () =>
            {
                if ((ActualWidth > 0 ? ActualWidth : 340) < 640 &&
                    DetailFrame.Content is ConversationPage &&
                    !_isClosingDetail)
                {
                    ListGrid.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                }
                ListGrid.IsHitTestVisible = true;
                ListGrid.Opacity = 1.0;
                ListTransform.X = 0;
                DetailTransform.X = 0;
            });
            return;
        }

        int wideGen = ++_narrowNavGeneration;
        StopNarrowSlideAnimation();
        _isClosingDetail = false;
        ListGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        ListGrid.IsHitTestVisible = true;
        ListGrid.Opacity = 1.0;
        ListTransform.X = 0;
        DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        DetailFrame.IsHitTestVisible = true;

        DetailFrame.Navigate(
            typeof(ConversationPage),
            chat,
            new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());

        ConversationOpened?.Invoke(this, chat);
        StartWideSlideInAnimation(wideGen);
    }

    public People.Core.Models.Chat? GetActiveConversation()
    {
        if (DetailFrame.Content is ConversationPage convPage)
        {
            return convPage.ViewModel.CurrentChat;
        }
        return null;
    }

    private void SearchChatsBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ViewModel.FilterChats(sender.Text);
    }

    private void SearchContactsBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ViewModel.FilterContacts(sender.Text);
    }

    private void NewChatList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is People.Core.Models.Contact contact)
        {
            NewChatFlyout?.Hide();
            var chat = ViewModel.GetOrCreateChatForContact(contact);
            OpenChatInDetail(chat);
        }
    }

    private void NewChatFlyout_Opening(object sender, object e)
    {
        if (NewChatFlyoutPanel == null) return;
        double w = ActualWidth > 0 ? ActualWidth : 340;
        NewChatFlyoutPanel.Width = w < 400 ? Math.Clamp(w - 44, 210, 320) : 320;
        if (NewChatFlyout != null)
        {
            _baseNewChatFlyoutStyle ??= NewChatFlyout.FlyoutPresenterStyle;
            FlyoutWindow.ApplyFlyoutPresenterTheming(NewChatFlyout, this.XamlRoot, _baseNewChatFlyoutStyle);
        }
        if (_isFlyout || FlyoutWindow.IsHostedInFlyout(this.XamlRoot))
        {
            FlyoutWindow.ApplySurfaceAccentToResources(NewChatFlyoutPanel.Resources);
        }
    }

    public bool IsDetailVisibleInNarrowMode()
    {
        return this.ActualWidth < 640 && DetailFrame.Content is ConversationPage && !_isClosingDetail;
    }

    public void CloseDetail()
    {
        if (ChatsListView != null) ChatsListView.SelectedItem = null;

        double width = ActualWidth > 0 ? ActualWidth : 340;
        bool isNarrow = width < 640;

        if (!isNarrow)
        {
            _narrowNavGeneration++;
            StopNarrowSlideAnimation();
            _isClosingDetail = false;
            DetailFrame.IsHitTestVisible = false;
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ConversationClosed?.Invoke(this, EventArgs.Empty);
            if (DetailFrame.CanGoBack)
            {
                DetailFrame.GoBack(new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            }
            else
            {
                DetailFrame.Navigate(typeof(Page), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            }
            return;
        }

        if (DetailFrame.Content is not ConversationPage || _isClosingDetail)
        {
            return;
        }

        _isClosingDetail = true;
        int gen = ++_narrowNavGeneration;
        StopNarrowSlideAnimation();
        DetailFrame.IsHitTestVisible = false;
        ConversationClosed?.Invoke(this, EventArgs.Empty);

        ListGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        ListGrid.IsHitTestVisible = true;
        DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Visible;

        StartNarrowSlideAnimation(opening: false, width, gen, () =>
        {
            _isClosingDetail = false;
            DetailFrame.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            DetailTransform.X = 0;
            ListTransform.X = 0;
            ListGrid.Opacity = 1.0;

            if (DetailFrame.CanGoBack)
            {
                DetailFrame.GoBack(new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            }
            else
            {
                DetailFrame.Navigate(typeof(Page), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            }
        });
    }

    private void OnboardingDoodleCanvas_SizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e)
    {
        UpdateOnboardingDoodleTiles(e.NewSize.Width, e.NewSize.Height);
    }

    private void UpdateOnboardingDoodleTiles(double width, double height)
    {
        if (width <= 0 || height <= 0 || OnboardingDoodleCanvas == null) return;

        OnboardingDoodleCanvas.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, width, height)
        };

        const double tileWidth = 300.0;
        const double tileHeight = 534.22;

        int cols = (int)Math.Ceiling(width / tileWidth);
        int rows = (int)Math.Ceiling(height / tileHeight);
        int totalNeeded = cols * rows;

        bool isDark = App.Current.RequestedTheme == Microsoft.UI.Xaml.ApplicationTheme.Dark;
        if (this.ActualTheme != Microsoft.UI.Xaml.ElementTheme.Default)
        {
            isDark = this.ActualTheme == Microsoft.UI.Xaml.ElementTheme.Dark;
        }
        var currentSource = isDark ? _darkDoodleSource : _lightDoodleSource;

        while (OnboardingDoodleCanvas.Children.Count < totalNeeded)
        {
            var img = new Microsoft.UI.Xaml.Controls.Image
            {
                Width = tileWidth,
                Height = tileHeight,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                Source = currentSource,
                IsHitTestVisible = false
            };
            OnboardingDoodleCanvas.Children.Add(img);
        }

        int idx = 0;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var img = (Microsoft.UI.Xaml.Controls.Image)OnboardingDoodleCanvas.Children[idx++];
                img.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                img.Source = currentSource;
                Microsoft.UI.Xaml.Controls.Canvas.SetLeft(img, c * tileWidth);
                Microsoft.UI.Xaml.Controls.Canvas.SetTop(img, r * tileHeight);
            }
        }

        for (int i = idx; i < OnboardingDoodleCanvas.Children.Count; i++)
        {
            OnboardingDoodleCanvas.Children[i].Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
    }

    private void PlaySlideToQrAnimation()
    {
        QrLinkOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        double startX = this.ActualWidth > 0 ? this.ActualWidth : 800;
        QrLinkTransform.TranslateX = startX;
        QrLinkOverlay.Opacity = 0;

        var animSlideOut = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = -250,
            Duration = TimeSpan.FromMilliseconds(350),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSlideOut, WelcomeTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSlideOut, "TranslateX");

        var animFadeOut = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(250)
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animFadeOut, WelcomeOverlay);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animFadeOut, "Opacity");

        var animSlideIn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = 0,
            Duration = TimeSpan.FromMilliseconds(350),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSlideIn, QrLinkTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSlideIn, "TranslateX");

        var animFadeIn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(300)
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animFadeIn, QrLinkOverlay);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animFadeIn, "Opacity");

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(animSlideOut);
        sb.Children.Add(animFadeOut);
        sb.Children.Add(animSlideIn);
        sb.Children.Add(animFadeIn);
        sb.Completed += (s, e) =>
        {
            WelcomeOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        };
        sb.Begin();
    }

    private void PlayDrillInToSyncAnimation()
    {
        SyncingOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        SyncingTransform.ScaleX = 0.90;
        SyncingTransform.ScaleY = 0.90;
        SyncingTransform.CenterX = this.ActualWidth / 2;
        SyncingTransform.CenterY = this.ActualHeight / 2;
        SyncingOverlay.Opacity = 0;

        QrLinkTransform.CenterX = this.ActualWidth / 2;
        QrLinkTransform.CenterY = this.ActualHeight / 2;

        var animQrScaleX = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.08, Duration = TimeSpan.FromMilliseconds(300), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animQrScaleY = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.08, Duration = TimeSpan.FromMilliseconds(300), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animQrFade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 0.0, Duration = TimeSpan.FromMilliseconds(250) };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animQrScaleX, QrLinkTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animQrScaleX, "ScaleX");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animQrScaleY, QrLinkTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animQrScaleY, "ScaleY");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animQrFade, QrLinkOverlay);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animQrFade, "Opacity");

        var animSyncScaleX = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(350), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animSyncScaleY = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(350), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animSyncFade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(250) };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSyncScaleX, SyncingTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSyncScaleX, "ScaleX");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSyncScaleY, SyncingTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSyncScaleY, "ScaleY");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSyncFade, SyncingOverlay);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSyncFade, "Opacity");

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(animQrScaleX);
        sb.Children.Add(animQrScaleY);
        sb.Children.Add(animQrFade);
        sb.Children.Add(animSyncScaleX);
        sb.Children.Add(animSyncScaleY);
        sb.Children.Add(animSyncFade);
        sb.Completed += (s, e) =>
        {
            QrLinkOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            OnboardingDoodleHost.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        };
        sb.Begin();
    }

    private void PlayDrillInToMainAnimation()
    {
        MainContentGrid.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        MainLayoutTransform.ScaleX = 0.92;
        MainLayoutTransform.ScaleY = 0.92;
        MainLayoutTransform.CenterX = this.ActualWidth / 2;
        MainLayoutTransform.CenterY = this.ActualHeight / 2;
        MainContentGrid.Opacity = 0;

        SyncingTransform.CenterX = this.ActualWidth / 2;
        SyncingTransform.CenterY = this.ActualHeight / 2;

        var animSyncScaleX = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.08, Duration = TimeSpan.FromMilliseconds(300), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animSyncScaleY = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.08, Duration = TimeSpan.FromMilliseconds(300), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animSyncFade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 0.0, Duration = TimeSpan.FromMilliseconds(250) };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSyncScaleX, SyncingTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSyncScaleX, "ScaleX");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSyncScaleY, SyncingTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSyncScaleY, "ScaleY");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animSyncFade, SyncingOverlay);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animSyncFade, "Opacity");

        var animMainScaleX = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(350), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animMainScaleY = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(350), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
        var animMainFade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(250) };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animMainScaleX, MainLayoutTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animMainScaleX, "ScaleX");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animMainScaleY, MainLayoutTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animMainScaleY, "ScaleY");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animMainFade, MainContentGrid);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animMainFade, "Opacity");

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(animSyncScaleX);
        sb.Children.Add(animSyncScaleY);
        sb.Children.Add(animSyncFade);
        sb.Children.Add(animMainScaleX);
        sb.Children.Add(animMainScaleY);
        sb.Children.Add(animMainFade);
        sb.Completed += (s, e) =>
        {
            SyncingOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        };
        sb.Begin();
    }

    public void ApplyFlyoutTheming(Microsoft.UI.Xaml.ResourceDictionary? dict = null)
    {
        var targetDict = dict ?? FlyoutWindow.CurrentFlyoutResources;
        if (targetDict == null) return;
        foreach (var key in Resources.Keys)
        {
            if (Resources[key] is Converters.IScopedResourceConverter conv)
            {
                conv.ScopedResources = targetDict;
            }
        }
        FlyoutWindow.ApplySurfaceAccentToResources(Resources);
        if (NewChatFlyoutPanel != null)
        {
            FlyoutWindow.ApplySurfaceAccentToResources(NewChatFlyoutPanel.Resources);
        }
        if (NewChatFlyout != null)
        {
            _baseNewChatFlyoutStyle ??= NewChatFlyout.FlyoutPresenterStyle;
            FlyoutWindow.ApplyFlyoutPresenterTheming(NewChatFlyout, this.XamlRoot, _baseNewChatFlyoutStyle);
        }
        if (DetailFrame.Content is ConversationPage convPage)
        {
            convPage.ApplyFlyoutTheming(targetDict);
        }
        var transparentBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (SyncingOverlay != null) SyncingOverlay.Background = transparentBrush;
        if (ErrorOverlay != null) ErrorOverlay.Background = transparentBrush;
    }
}

