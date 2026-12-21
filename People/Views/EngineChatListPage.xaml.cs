using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// The new core's chat list (plan-09 C1). View-only code: it activates the view model, reads on
/// when a list nears its end, and handles Back inside the archive.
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

        // A list gets its template when it is first shown, so look again when its size changes.
        ChatsList.SizeChanged += (_, _) => WatchScrolling(ChatsList);
        ArchivedList.SizeChanged += (_, _) => WatchScrolling(ArchivedList);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = ViewModel.ActivateAsync();
    }

    /// <summary>Back inside the archive goes to the chats. False when there is nothing to go back to here.</summary>
    public bool TryGoBack()
    {
        if (!ViewModel.IsShowingArchived) return false;
        ViewModel.CloseArchivedCommand.Execute(null);
        return true;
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
