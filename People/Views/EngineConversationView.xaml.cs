using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// An open chat of the new core (plan-09 C2). View-only code: it tells the view model whether the
/// newest message is in view and whether the window is active (UX-CHAT-13), reads older pages near
/// the top (UX-CHAT-11), scrolls when a chat opens, and passes new messages to Narrator (UX-A11Y-06).
/// </summary>
public sealed partial class EngineConversationView : UserControl
{
    /// <summary>Within this of the end, the newest message counts as in view.</summary>
    private const double BottomSlack = 24;
    /// <summary>Read older messages when fewer than this many screens are left above.</summary>
    private const double ScreensLeftToLoad = 1;

    private ScrollViewer? _scroller;
    private InputActivationListener? _activation;

    public EngineConversationView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Set by the page before the control loads.</summary>
    public EngineConversationViewModel ViewModel { get; set; } = null!;

    /// <summary>Back in a narrow window.</summary>
    public event EventHandler? BackRequested;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ScrollRequested += OnScrollRequested;
        ViewModel.Announced += OnAnnounced;
        EnsureScroller();
        WatchWindow();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ScrollRequested -= OnScrollRequested;
        ViewModel.Announced -= OnAnnounced;
        if (_activation is not null)
        {
            _activation.InputActivationChanged -= OnActivationChanged;
            _activation = null;
        }
    }

    /// <summary>The window this view is in, found from its XamlRoot (as InfoBarAutoDismiss does).</summary>
    private void WatchWindow()
    {
        if (_activation is not null) return;
        try
        {
            if (XamlRoot?.ContentIslandEnvironment is not { } environment) return;
            _activation = InputActivationListener.GetForWindowId(environment.AppWindowId);
            _activation.InputActivationChanged += OnActivationChanged;
            ViewModel.SetWindowActive(_activation.State != InputActivationState.Deactivated);
        }
        catch (COMException)
        {
            _activation = null;
        }
    }

    private void OnActivationChanged(InputActivationListener sender, InputActivationListenerActivationChangedEventArgs args)
    {
        var active = sender.State != InputActivationState.Deactivated;
        DispatcherQueue.TryEnqueue(() => ViewModel.SetWindowActive(active));
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_scroller is null) return;
        UpdateAtBottom();
        if (!e.IsIntermediate && _scroller.VerticalOffset < _scroller.ViewportHeight * ScreensLeftToLoad)
        {
            _ = ViewModel.LoadOlderAsync();
        }
    }

    /// <summary>After a chat opens: the unread line at the top, or else the newest at the bottom.</summary>
    private void OnScrollRequested(object? sender, MessageItemViewModel? item)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            var items = ViewModel.Items;
            if (items.Count == 0) return;
            if (item is not null && items.Contains(item))
            {
                MessagesList.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
            }
            else
            {
                MessagesList.ScrollIntoView(items[^1], ScrollIntoViewAlignment.Leading);
            }
            // A chat that fits on screen doesn't scroll, so look once the list has settled.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateAtBottom);
        });
    }

    /// <summary>The list's ScrollViewer exists once the list has been shown, which may be after Loaded.</summary>
    private void EnsureScroller()
    {
        if (_scroller is not null || FindScrollViewer(MessagesList) is not { } scroller) return;
        _scroller = scroller;
        _scroller.ViewChanged += OnViewChanged;
    }

    private void UpdateAtBottom()
    {
        EnsureScroller();
        if (_scroller is not null) ViewModel.IsAtBottom = _scroller.ScrollableHeight - _scroller.VerticalOffset <= BottomSlack;
    }

    private void Jump_Click(object sender, RoutedEventArgs e)
    {
        var items = ViewModel.Items;
        if (items.Count == 0) return;
        if (_scroller is not null)
        {
            _scroller.ChangeView(null, _scroller.ScrollableHeight, null, disableAnimation: false);
        }
        else
        {
            MessagesList.ScrollIntoView(items[^1]);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>A small picture is read when its bubble first shows (plan C2 decision 3).</summary>
    private void MessagesList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is MessageItemViewModel item) item.ShowPicture();
    }

    private void OnAnnounced(object? sender, string words)
    {
        Announcer.Text = words;
        (FrameworkElementAutomationPeer.FromElement(Announcer) ?? FrameworkElementAutomationPeer.CreatePeerForElement(Announcer))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroller) return scroller;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }
}
