using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using People.ViewModels;

namespace People.Views;

public sealed partial class MainShellPage : Page
{
    public static MainShellPage? Current { get; private set; }

    public MainWindowViewModel ViewModel { get; }
    public bool HasNavigatedContent => ContentFrame?.Content != null;
    public object? ContentFrameContent => ContentFrame?.Content;


    public MainShellPage()
    {
        Current = this;
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        // Cached pages miss theme changes made while they are off screen (UX-COLOR-15).
        Helpers.CachedPageTheme.Follow(this);
        ViewModel = App.Current.Services.GetRequiredService<MainWindowViewModel>();
        InitializeComponent();

        // Before the first navigation: the destination sets the platform accent (theme-system rules). Attached
        // after it, the first page never set it, so a fresh start showed the system accent until the user
        // went to another page and back (C3a test; the old list sets it itself).
        ContentFrame.Navigated += ContentFrame_Navigated;

        var navServiceCore = App.Current.Services.GetRequiredService<People.Core.Interfaces.INavigationService>();
        if (navServiceCore is People.Services.NavigationService navService)
        {
            navService.Initialize(ContentFrame);
            // Plan-09 C1: with the preview on, WhatsApp opens the new core's chat list.
            var core = App.Current.Services.GetRequiredService<People.Core.Engine.CoreChoice>();
            navService.Configure("Chats", core.UseEngine ? typeof(Views.EngineChatListPage) : typeof(Views.ChatListPage));
            navService.Configure("Conversation", typeof(Views.ConversationPage));
            navService.Configure("Settings", typeof(Views.SettingsPage));
            navService.Configure("ComingSoon", typeof(Views.ComingSoonPage));

            // Navigate ContentFrame immediately so ChatListPage is part of the initial visual tree
            if (ContentFrame.Content == null)
            {
                navService.NavigateTo("Chats", "WhatsApp");

                if (NavView.MenuItems.Count > 0)
                {
                    NavView.SelectedItem = NavView.MenuItems[0];
                }
            }
        }

        NavView.SizeChanged += NavView_SizeChanged;

        this.Loaded += MainShellPage_Loaded;
    }

    private void MainShellPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (App.Current.MainWindow is MainWindow mw)
        {
            mw.SetTitleBar(AppTitleBar);
        }

        if (ContentFrame.Content == null)
        {
            var navService = App.Current.Services.GetRequiredService<People.Core.Interfaces.INavigationService>();
            navService.NavigateTo("Chats", "WhatsApp");

            if (NavView.MenuItems.Count > 0)
            {
                NavView.SelectedItem = NavView.MenuItems[0];
            }
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (App.Current.MainWindow is MainWindow mw)
        {
            mw.SetTitleBar(AppTitleBar);
        }
    }

    public void OpenPlatform(string platform)
    {
        var navService = App.Current.Services.GetRequiredService<People.Core.Interfaces.INavigationService>();
        if (platform == "WhatsApp")
        {
            navService.NavigateTo("Chats", platform);
            if (NavView.MenuItems.Count > 0)
            {
                NavView.SelectedItem = NavView.MenuItems[0];
            }
        }
        else
        {
            navService.NavigateTo("ComingSoon", platform);
            foreach (var item in NavView.MenuItems)
            {
                if (item is NavigationViewItem nvi && (string)nvi.Tag == platform)
                {
                    NavView.SelectedItem = nvi;
                    break;
                }
            }
        }
    }

    public void OpenChat(People.Core.Models.Chat chat)
    {
        OpenPlatform(chat.PlatformId ?? "WhatsApp");
        if (ContentFrame.Content is Views.ChatListPage chatListPage)
        {
            chatListPage.OpenChatInDetail(chat);
        }
    }

    public void CloseActiveConversation()
    {
        // The new core's chat, also while another page is in front (its page is cached): the window opens
        // again with no chat open (D2b test). Nothing to leave when that page was never shown.
        _engineChats?.ViewModel.LeaveForTray();
        if (ContentFrame.Content is Views.ChatListPage chatListPage)
        {
            chatListPage.CloseDetail();
        }
        else
        {
            var convVm = App.Current.Services.GetService<ConversationViewModel>();
            if (convVm != null)
            {
                convVm.CancelLoading();
                convVm.ClearUnreadSeparators();
                convVm.CurrentChat = null;
                convVm.Messages.Clear();
            }
        }
    }

    private void NavView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width < 1007)
        {
            NavView.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftMinimal;
        }
        else
        {
            NavView.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftCompact;
        }
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        var navService = App.Current.Services.GetRequiredService<People.Core.Interfaces.INavigationService>();

        if (args.IsSettingsInvoked)
        {
            navService.NavigateTo("Settings");
        }
        else
        {
            var tag = args.InvokedItemContainer?.Tag?.ToString();
            if (tag != null)
            {
                if (tag == "WhatsApp")
                {
                    navService.NavigateTo("Chats", tag);
                }
                else
                {
                    navService.NavigateTo("ComingSoon", tag);
                }
            }
        }
    }

    private void AppTitleBar_BackRequested(TitleBar sender, object args)
    {
        HandleBackRequest();
    }

    private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    public void HandleBackRequest()
    {
        if (ContentFrame.Content is Views.ChatListPage chatList && chatList.IsDetailVisibleInNarrowMode())
        {
            chatList.CloseDetail();
            return;
        }

        if (ContentFrame.Content is Views.EngineChatListPage engineList && engineList.TryGoBack())
        {
            return;
        }

        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
        }
    }

    private void NavView_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
    }

    /// <summary>The new core's chat list, once shown: its page stays cached, and with it the open chat.</summary>
    private EngineChatListPage? _engineChats;

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        ViewModel.IsBackEnabled = ContentFrame.CanGoBack;
        if (e.Content is EngineChatListPage engineChats) _engineChats = engineChats;

        var themeService = App.Current.Services.GetRequiredService<People.Core.Interfaces.IThemeService>();
        if (ContentFrame.Content is Views.SettingsPage)
        {
            themeService.ClearActivePlatform();
        }
        else if (ContentFrame.Content is Views.ConversationPage convPage)
        {
            themeService.SetActivePlatform(convPage.ViewModel.CurrentChat?.PlatformId);
        }
        else if (ContentFrame.Content is Views.EngineChatListPage)
        {
            themeService.SetActivePlatform("WhatsApp");
        }
        else if (ContentFrame.Content is not Views.ChatListPage)
        {
            themeService.ClearActivePlatform();
        }
    }

}
