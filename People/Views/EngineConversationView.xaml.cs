using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using People.Helpers;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// An open chat of the new core (plan-09 C2). View-only code: it tells the view model whether the
/// newest message is in view and whether the window is active (UX-CHAT-13), reads older pages near
/// the top (UX-CHAT-11), scrolls when a chat opens, and passes new messages to Narrator (UX-A11Y-06).
/// Since C3a: photos and stickers download once they rest in view (plan C3 decision 1), the picture
/// button, links and places open, the error bar (UX-CHAT-34), and the viewer (UX-CHAT-26).
/// </summary>
public sealed partial class EngineConversationView : UserControl
{
    /// <summary>Within this of the end, the newest message counts as in view.</summary>
    private const double BottomSlack = 24;
    /// <summary>Read older messages when fewer than this many screens are left above.</summary>
    private const double ScreensLeftToLoad = 1;

    private ScrollViewer? _scroller;
    private InputActivationListener? _activation;
    private Microsoft.UI.Windowing.AppWindow? _appWindow;
    private Helpers.InfoBarAutoDismiss? _errorBar;
    private long _errorMessage;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    public EngineConversationView()
    {
        InitializeComponent();
        VerifiedBadge.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => FitTitle());
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>The verified badge's room after the title: its glyph and the gap (UX-CHAT-61).</summary>
    private const double BadgeRoom = 20;

    private void HeaderTitleArea_SizeChanged(object sender, SizeChangedEventArgs e) => FitTitle();

    /// <summary>A long title trims before the badge instead of pushing it out of the header.</summary>
    private void FitTitle()
    {
        var badge = VerifiedBadge.Visibility == Visibility.Visible ? BadgeRoom : 0;
        HeaderTitle.MaxWidth = Math.Max(0, HeaderTitleArea.ActualWidth - badge);
    }

    /// <summary>Set by the page before the control loads.</summary>
    public EngineConversationViewModel ViewModel { get; set; } = null!;


    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ScrollRequested += OnScrollRequested;
        ViewModel.Announced += OnAnnounced;
        ViewModel.DownloadNoticed += OnDownloadNoticed;
        ViewModel.ChatLeaving += OnChatLeaving;
        ViewModel.ItemsSynced += OnItemsSynced;
        ViewModel.MessageShown += OnMessageShown;
        ViewModel.UnreadLineMoved += OnUnreadLineMoved;
        WatchChanges(true);
        WatchComposer(true);
        EnsureScroller();
        WatchWindow();
    }

    /// <summary>Closes the photo or video shown over the chat and stops its playback (UX-CHAT-26).</summary>
    public void CloseViewer() => Viewer?.Dismiss();

    /// <summary>The media viewer is open over the chat: Back closes it first.</summary>
    public bool IsViewerOpen => Viewer is { IsOpen: true };

    private void OnChatLeaving(object? sender, EventArgs e)
    {
        CloseViewer();
        // The Undo is for the chat it was in: leaving it lets the delete go (UX-CTRL-06).
        CloseUndo();
    }

    /// <summary>
    /// A photo or video that left the chat (it disappeared, or was deleted) leaves the viewer (UX-CHAT-101).
    /// An album's photos are its members, not list items: passing only the list closed the viewer on an
    /// album's photo at the next sync (found with the d8 retest's fifth-photo fix).
    /// </summary>
    private void OnItemsSynced(object? sender, EventArgs e)
    {
        if (Viewer is { IsOpen: true } viewer) viewer.KeepOnly(ViewModel.Items.SelectMany(item => item.Members));
    }

    /// <summary>
    /// Hidden to the tray: nothing plays where nobody can see or stop it, and a voice note being recorded
    /// pauses and waits (D4b, UX-CHAT-116); the microphone isn't held for a window nobody sees.
    /// </summary>
    private void OnAppWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
    {
        if (!args.DidVisibilityChange || sender.IsVisible) return;
        CloseViewer();
        ViewModel.Composer.PauseVoice();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ScrollRequested -= OnScrollRequested;
        ViewModel.Announced -= OnAnnounced;
        ViewModel.DownloadNoticed -= OnDownloadNoticed;
        ViewModel.ChatLeaving -= OnChatLeaving;
        ViewModel.ItemsSynced -= OnItemsSynced;
        ViewModel.MessageShown -= OnMessageShown;
        ViewModel.UnreadLineMoved -= OnUnreadLineMoved;
        WatchChanges(false);
        // A delete for me waiting for its Undo goes now.
        CloseUndo();
        WatchComposer(false);
        // The panel's first caption goes back in the box, to be kept with the draft (D4b).
        ViewModel.Composer.CloseAttachments();
        // Another page: what was typed is kept (D1), and the chat list shows it (D2).
        _ = ViewModel.Composer.SaveNowAsync(leaving: true);
        // Another page: the viewer closes with the chat it was opened from.
        CloseViewer();
        if (_appWindow is not null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
            _appWindow = null;
        }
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
            if (_appWindow is null && Microsoft.UI.Windowing.AppWindow.GetFromWindowId(environment.AppWindowId) is { } window)
            {
                _appWindow = window;
                _appWindow.Changed += OnAppWindowChanged;
            }
            _activation = InputActivationListener.GetForWindowId(environment.AppWindowId);
            _activation.InputActivationChanged += OnActivationChanged;
            ViewModel.SetWindowActive(_activation.State != InputActivationState.Deactivated);
        }
        catch (COMException)
        {
            _activation = null;
        }
    }

    /// <summary>
    /// Back from the background with new messages (UX-CHAT-114): the unread line stands above them. When
    /// it is above the screen, the list goes to it, as an opening chat does; then the view model reads
    /// the chat if the newest shows.
    /// </summary>
    private void OnUnreadLineMoved(object? sender, MessageItemViewModel? line)
    {
        // Once the list has laid the line out where the new messages pushed it.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (line is not null && (MessagesList.ContainerFromItem(line) is not FrameworkElement container || !InView(container)))
            {
                MessagesList.ScrollIntoView(line, ScrollIntoViewAlignment.Leading);
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                UpdateAtBottom();
                ViewModel.MarkReadIfSeen();
            });
        });
    }

    /// <summary>Whether a container's top is on screen in the list.</summary>
    private bool InView(FrameworkElement container)
    {
        var top = container.TransformToVisual(MessagesList).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        return top >= 0 && top < MessagesList.ActualHeight;
    }

    private void OnActivationChanged(InputActivationListener sender, InputActivationListenerActivationChangedEventArgs args)
    {
        var active = sender.State != InputActivationState.Deactivated;
        DispatcherQueue.TryEnqueue(() => ViewModel.SetWindowActive(active));
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_scroller is null) return;
        _scrolling = e.IsIntermediate;
        UpdateAtBottom();
        if (!e.IsIntermediate) DownloadInView();
        if (!e.IsIntermediate) LoadOlderIfNear();
    }

    /// <summary>
    /// An opening chat's list starts at the top before it is scrolled to the newest message, which read
    /// an older page at every open and showed its ring at the top (C4 retest 2): older pages wait until
    /// the open has settled.
    /// </summary>
    private bool _opening;

    private void LoadOlderIfNear()
    {
        if (!_opening && !_jumping && _scroller is not null && _scroller.VerticalOffset < _scroller.ViewportHeight * ScreensLeftToLoad)
        {
            _ = ViewModel.LoadOlderAsync();
        }
    }

    /// <summary>
    /// After a chat opens: the unread line at the top, or else the newest at the bottom. Asked for in the
    /// same tick as the new items, so the first layout makes the bubbles that show, and not first the
    /// oldest screen and then the newest (C4 retest: chats took a few hundred ms to show). Asked again
    /// once that layout ran, in case the list couldn't place it before it.
    /// </summary>
    private void OnScrollRequested(object? sender, MessageItemViewModel? item)
    {
        _madeSinceOpen = 0;
        FocusBoxIfAsked();
        var target = ScrollToOpening(item);
        if (target is null)
        {
            // Nothing to scroll to: the jump button never shows in an empty chat (C5 retest 2: it showed in a
            // chat whose one notice People had no words for).
            ViewModel.IsAtBottom = true;
            ViewModel.FirstScreenShown = true;
            return;
        }
        _opening = true;
        HoldEntrance();
        WatchFirstFrame(target);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            ScrollToOpening(item);
            // A chat that fits on screen doesn't scroll, so look once the list has settled.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _opening = false;
                UpdateAtBottom();
                DownloadInView();
                LoadOlderIfNear();
                People.Core.Diagnostics.PerfProbe.ChatOpenSettled();
            });
        });
    }

    /// <summary>Scrolls to the unread line, or else the newest message; the one it scrolled to.</summary>
    private MessageItemViewModel? ScrollToOpening(MessageItemViewModel? item)
    {
        var items = ViewModel.Items;
        if (items.Count == 0) return null;
        var target = item is not null && items.Contains(item) ? item : items[^1];
        MessagesList.ScrollIntoView(target, ScrollIntoViewAlignment.Leading);
        return target;
    }

    /// <summary>Bubbles made since the chat opened, for the open's log line.</summary>
    private int _madeSinceOpen;
    private int _layoutsSinceOpen;
    private long _firstLayoutTicks;
    private long _firstMadeTicks;
    private EventHandler<object>? _firstFrame;
    /// <summary>The list's offset and height and the header's height at the last pass, and what changed before each later one.</summary>
    private (double Offset, double Extent, double Header) _lastPass;
    private readonly List<string> _passNotes = [];

    /// <summary>
    /// The list's cache of screens above and below, once the first screen is drawn (CacheLength 1 in the
    /// XAML). In the test app with People's bubbles, switching six made-up chats every 1.2 s: 1 instead of 2
    /// lowered the peak by about 8 MB, with the open and panning unchanged (C4 follow-up, PERF-MEM-03).
    /// </summary>
    private const double CacheScreens = 1;

    /// <summary>The chats left behind, collected while the user switches (PERF-MEM-03).</summary>
    private LeftChatCollector? _collector;

    /// <summary>Scrolling, by finger, wheel or scrollbar: no collection is asked for meanwhile.</summary>
    private bool _scrolling;

    private bool Busy() => _scrolling || Viewer is { IsOpen: true } || ViewModel.Voice is { IsPlaying: true };

    /// <summary>
    /// Until an opening chat's first screen is drawn, the list makes only the bubbles in view: in the test
    /// app with People's bubbles the first frame came 8 ms sooner (C4 retest 3). The screens above and
    /// below are made right after it, while the messages slide in on the compositor.
    /// </summary>
    private void CacheOnlyTheScreen(bool only)
    {
        if (MessagesList.ItemsPanelRoot is ItemsStackPanel panel) panel.CacheLength = only ? 0 : CacheScreens;
    }

    /// <summary>
    /// The open's time as the user sees it (C4 retest: the log said 65 ms, the eye a few hundred): from
    /// the click to the first frame drawn with the bubble scrolled to in place, and how many bubbles were
    /// made before it. Two seconds at most; a newer open replaces it.
    /// </summary>
    private void WatchFirstFrame(MessageItemViewModel target)
    {
        if (_firstFrame is not null) CompositionTarget.Rendered -= OnRendered;
        MessagesList.LayoutUpdated -= OnListLaidOut;
        var giveUp = System.Diagnostics.Stopwatch.GetTimestamp();
        _layoutsSinceOpen = 0;
        _firstLayoutTicks = 0;
        _firstMadeTicks = 0;
        _passNotes.Clear();
        People.Core.Diagnostics.PerfProbe.TakeLateWork();
        CacheOnlyTheScreen(true);
        var frames = 0;
        _firstFrame = (_, _) =>
        {
            var timedOut = System.Diagnostics.Stopwatch.GetElapsedTime(giveUp).TotalSeconds > 2;
            if (!timedOut && MessagesList.ContainerFromItem(target) is null)
            {
                frames++;
                return;
            }
            CompositionTarget.Rendered -= OnRendered;
            MessagesList.LayoutUpdated -= OnListLaidOut;
            _firstFrame = null;
            CacheOnlyTheScreen(false);
            (_collector ??= new LeftChatCollector(DispatcherQueue, Busy)).ChatShown();
            // The first screen is drawn in its final place: now it moves, as one surface (UX-MOTION-07).
            PlayEntrance();
            ViewModel.FirstScreenShown = true;
            if (timedOut) return;
            var firstLayout = _firstLayoutTicks == 0 ? -1 : (long)System.Diagnostics.Stopwatch.GetElapsedTime(giveUp, _firstLayoutTicks).TotalMilliseconds;
            var firstMade = _firstMadeTicks == 0 ? -1 : (long)System.Diagnostics.Stopwatch.GetElapsedTime(giveUp, _firstMadeTicks).TotalMilliseconds;
            People.Core.Diagnostics.PerfProbe.ChatOpenShown(_madeSinceOpen,
                (long)System.Diagnostics.Stopwatch.GetElapsedTime(giveUp).TotalMilliseconds, firstLayout, _layoutsSinceOpen, frames, firstMade);
            People.Core.Diagnostics.PerfProbe.ChatOpenPasses(_passNotes);
        };
        MessagesList.LayoutUpdated += OnListLaidOut;
        CompositionTarget.Rendered += OnRendered;
    }

    private void OnRendered(object? sender, RenderedEventArgs e) => _firstFrame?.Invoke(sender, e);

    private void OnListLaidOut(object? sender, object e)
    {
        _layoutsSinceOpen++;
        var now = (Offset: _scroller?.VerticalOffset ?? 0, Extent: _scroller?.ExtentHeight ?? 0, Header: HeaderTitleArea.ActualHeight);
        var work = People.Core.Diagnostics.PerfProbe.TakeLateWork();
        if (_firstLayoutTicks == 0)
        {
            _firstLayoutTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        else if (_passNotes.Count < 3)
        {
            // Measurements (PerfProbe): what changed before this pass, which the first frame waits for.
            var ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(_firstLayoutTicks).TotalMilliseconds;
            _passNotes.Add(People.Core.Diagnostics.PerfProbe.PassNote(_layoutsSinceOpen, ms, now.Offset - _lastPass.Offset, now.Extent - _lastPass.Extent, now.Header - _lastPass.Header, work));
        }
        _lastPass = now;
    }

    /// <summary>How far the messages slide up as a chat opens (UX-MOTION-07).</summary>
    private const float SlideFrom = 40;
    private Microsoft.UI.Composition.Visual? _listVisual;

    /// <summary>The longest the messages stay hidden for their entrance: then they show as they are.</summary>
    private static readonly TimeSpan LongestHold = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The entrance waits for the first screen (UX-MOTION-07): until it has been laid out and drawn in its
    /// final place, the messages stay where the entrance starts, unseen, so no bubble moves on its own while
    /// they slide (C4 retest 2: single messages dropped as the page slid up). Only beside the list: alone
    /// in a narrow window the page drills the whole chat in (UX-MOTION-02).
    /// </summary>
    private void HoldEntrance()
    {
        if (!_uiSettings.AnimationsEnabled || ViewModel.ShowBack) return;
        var visual = ListVisual();
        var compositor = visual.Compositor;
        // Should the first frame never come, the hold ends with the messages shown where they belong.
        var hold = compositor.CreateScalarKeyFrameAnimation();
        hold.InsertKeyFrame(0, 0);
        hold.InsertKeyFrame(0.99f, 0);
        hold.InsertKeyFrame(1, 1);
        hold.Duration = LongestHold;
        var place = compositor.CreateVector3KeyFrameAnimation();
        place.InsertKeyFrame(0, new System.Numerics.Vector3(0, SlideFrom, 0));
        place.InsertKeyFrame(0.99f, new System.Numerics.Vector3(0, SlideFrom, 0));
        place.InsertKeyFrame(1, System.Numerics.Vector3.Zero);
        place.Duration = LongestHold;
        visual.StartAnimation("Opacity", hold);
        visual.StartAnimation("Translation", place);
    }

    private Microsoft.UI.Composition.Visual ListVisual()
    {
        if (_listVisual is null)
        {
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(MessagesList, true);
            _listVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(MessagesList);
        }
        return _listVisual;
    }

    /// <summary>
    /// UX-MOTION-07, page refresh for the message area: the messages slide up 40 epx in 250 ms with the
    /// Fluent "fast in" curve and fade in over 83 ms, on the compositor, from the first frame that has them
    /// in place. A newer open restarts it; with Windows' animation effects off the messages just appear
    /// (UX-MOTION-05).
    /// </summary>
    private void PlayEntrance()
    {
        if (!_uiSettings.AnimationsEnabled || ViewModel.ShowBack)
        {
            _listVisual?.StopAnimation("Opacity");
            _listVisual?.StopAnimation("Translation");
            return;
        }
        var visual = ListVisual();
        var compositor = visual.Compositor;
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, new System.Numerics.Vector3(0, SlideFrom, 0));
        slide.InsertKeyFrame(1, System.Numerics.Vector3.Zero,
            compositor.CreateCubicBezierEasingFunction(System.Numerics.Vector2.Zero, new System.Numerics.Vector2(0, 1)));
        slide.Duration = ThemeDuration("ControlNormalAnimationDuration", 250);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, compositor.CreateLinearEasingFunction());
        fade.Duration = ThemeDuration("ControlFasterAnimationDuration", 83);
        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>A Fluent duration from WinUI's theme resources, as UX-MOTION-03 asks, or the same in ms.</summary>
    private static TimeSpan ThemeDuration(string key, double fallbackMs) =>
        Application.Current.Resources.TryGetValue(key, out var value) switch
        {
            true when value is Duration { HasTimeSpan: true } duration => duration.TimeSpan,
            true when value is TimeSpan span => span,
            true when value is string text && TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => TimeSpan.FromMilliseconds(fallbackMs),
        };

    /// <summary>The list's ScrollViewer exists once the list has been shown, which may be after Loaded.</summary>
    private void EnsureScroller()
    {
        if (_scroller is not null || FindScrollViewer(MessagesList) is not { } scroller) return;
        _scroller = scroller;
        _scroller.ViewChanged += OnViewChanged;
        // A short chat's messages sit at the bottom (the inverted list): its header, the older-messages pill, sits
        // right above them rather than at the top with the space between (d17 test; ListHeaderPlacementTests
        // measured the gap at 0, and a long chat's length unchanged).
        if (scroller.Content is ItemsPresenter presenter) presenter.VerticalAlignment = VerticalAlignment.Bottom;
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


    /// <summary>A small picture is read when its bubble first shows (plan C2 decision 3).</summary>
    private void MessagesList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            // A recycled container keeps no React button for a message it no longer shows (D2b).
            if (args.Item is MessageItemViewModel old) HideReact(old);
            if (args.ItemContainer is ListViewItem recycled) _flash?.Recycled(recycled);
            return;
        }
        if (args.Item is not MessageItemViewModel item) return;
        if (args.Phase == 0)
        {
            _madeSinceOpen++;
            if (args.ItemContainer is ListViewItem container) WatchForReact(container, null);
        }
        if (_firstMadeTicks == 0) _firstMadeTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        item.ShowPicture();
    }

    /// <summary>Photos and stickers that rest in view download by themselves (plan C3 decision 1).</summary>
    private void DownloadInView()
    {
        if (MessagesList.ItemsPanelRoot is not ItemsStackPanel { FirstVisibleIndex: >= 0 } panel) return;
        var items = ViewModel.Items;
        for (var i = panel.FirstVisibleIndex; i <= panel.LastVisibleIndex && i < items.Count; i++) items[i].CameIntoView();
    }

    private static MessageItemViewModel? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as MessageItemViewModel;

    /// <summary>The open chat a bubble's button is in: the templates live in their own dictionaries (plan-09 C4, item 9).</summary>
    internal static EngineConversationView? Of(object sender)
    {
        for (var at = sender as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is EngineConversationView view) return view;
        }
        return null;
    }

    internal void Picture_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item || !item.Activate()) return;
        // UX-CHAT-26: from the bubble into the viewer, unless Windows' animation effects are off (UX-MOTION-05).
        if (_uiSettings.AnimationsEnabled && sender is UIElement picture)
        {
            ConnectedAnimationService.GetForCurrentView().PrepareToAnimate(EngineMediaViewer.OpenAnimation, picture);
        }
        if (Viewer is null) FindName(nameof(Viewer));
        if (Viewer is not null && Viewer.AlbumPlace is null)
        {
            Viewer.AlbumPlace = ViewModel.AlbumPlaceOf;
            Viewer.CanPin = ViewModel.CanPin;
            Viewer.PinClicked += Viewer_PinClicked;
        }
        Viewer?.Open(ViewModel.ViewerItems(), item, sender as Control);
    }

    internal void CancelDownload_Click(object sender, RoutedEventArgs e) => ItemOf(sender)?.CancelDownload();

    internal void CancelHd_Click(object sender, RoutedEventArgs e) => ItemOf(sender)?.CancelHd();

    internal void SendAgain_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _ = ViewModel.SendAgainAsync(item);
    }

    internal void Voice_Click(object sender, RoutedEventArgs e) => ItemOf(sender)?.PlayVoice();

    internal void VoiceSpeed_Click(object sender, RoutedEventArgs e) => ItemOf(sender)?.NextVoiceSpeed();

    // voice-start was 380 to 1086 ms in the C3b retest, nearly all of it Windows opening the file.
    internal void Voice_Prepare(object sender, RoutedEventArgs e) => ItemOf(sender)?.PrepareVoice();

    /// <summary>
    /// A document's card (C3a test: nothing happened): it downloads, and once here it opens in its
    /// app through <see cref="Helpers.ReceivedFileLauncher"/>: Mark-of-the-Web, TreatAsUntrusted and
    /// never a dangerous type (SEC-FILE-01 to SEC-FILE-03).
    /// </summary>
    internal async void Document_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        if (item.DocumentToOpen is not { } file)
        {
            item.Download();
            return;
        }
        item.Opened();
        switch (await Helpers.ReceivedFileLauncher.LaunchAsync(file.Path, ViewModel.Logger, file.Name))
        {
            case Helpers.ReceivedFileLaunchResult.Blocked:
                await ShowBlockedAsync(file.Path, file.Name);
                break;
            case Helpers.ReceivedFileLaunchResult.Failed when item.Row is { } row:
                // Not NotOpened: that is "Open with" closed without an app, the user's own choice.
                OnDownloadNoticed(this, new DownloadNotice(row.Id,
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Helpers.AppStrings.Get("FileOpenFailedTitle"), Helpers.AppStrings.Get("MediaKindFile")),
                    Helpers.AppStrings.Get("FileFailedOther")));
                break;
        }
    }

    private bool _blockedOpen;

    /// <summary>A dangerous type is never opened; the user may find it in its folder (SEC-FILE-03), as in today's chat.</summary>
    private async System.Threading.Tasks.Task ShowBlockedAsync(string path, string? name)
    {
        if (_blockedOpen || XamlRoot is null) return;
        _blockedOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                RequestedTheme = ActualTheme,
                Title = Helpers.AppStrings.Get("BlockedFileDialogTitle"),
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = People.Core.Helpers.ReceivedFilePolicy.GetDisplayName(name ?? System.IO.Path.GetFileName(path)),
                            Style = Application.Current.Resources["BodyStrongTextBlockStyle"] as Style,
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true,
                        },
                        new TextBlock { Text = Helpers.AppStrings.Get("BlockedFileDialogBody"), TextWrapping = TextWrapping.Wrap },
                    },
                },
                PrimaryButtonText = Helpers.AppStrings.Get("BlockedFileDialogShowInFolder"),
                CloseButtonText = Helpers.AppStrings.Get("BlockedFileDialogClose"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Helpers.ReceivedFileLauncher.ShowInFolderAsync(path, ViewModel.Logger);
        }
        catch (COMException)
        {
            // Another dialog is open on this window; the file stays unopened.
        }
        finally
        {
            _blockedOpen = false;
        }
    }

    /// <summary>
    /// Free up space (UX-CHAT-52): a ContentDialog with what it frees and what it means; "Cancel" is
    /// the default, and "Free up space" isn't in the accent colour. The chat stays open.
    /// </summary>
    private async void FreeUpSpace_Click(object sender, RoutedEventArgs e)
    {
        if (_blockedOpen || XamlRoot is null || await ViewModel.ChatSizeAsync() is not { } size) return;
        _blockedOpen = true;
        try
        {
            var text = Helpers.AppStrings.Get;
            var nothing = size.Files == 0;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                RequestedTheme = ActualTheme,
                Title = text("EngineFreeUpSpaceTitle"),
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = nothing ? text("EngineFreeUpSpaceNothing") : Helpers.AppStrings.Format("EngineFreeUpSpaceFrees", People.Core.Engine.MessageText.Size(size.Bytes)),
                            Style = Application.Current.Resources["BodyStrongTextBlockStyle"] as Style,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        new TextBlock { Text = text("EngineFreeUpSpaceBody"), TextWrapping = TextWrapping.Wrap },
                    },
                },
                PrimaryButtonText = nothing ? string.Empty : text("EngineFreeUpSpacePrimary"),
                CloseButtonText = text(nothing ? "EngineFreeUpSpaceClose" : "EngineFreeUpSpaceCancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (await ViewModel.FreeUpSpaceAsync() is { } freed)
            {
                OnAnnounced(this, Helpers.AppStrings.Format("EngineFreeUpSpaceDone", People.Core.Engine.MessageText.Size(freed.Bytes)));
            }
        }
        catch (COMException)
        {
            // Another dialog is open on this window.
        }
        finally
        {
            _blockedOpen = false;
        }
    }

    /// <summary>A link's preview: only http and https got this far (SEC-FILE-05).</summary>
    internal async void Link_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.LinkUri is { Scheme: "http" or "https" } uri) await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// A business message's button (UX-CHAT-65): a link opens only http and https (SEC-FILE-05); a call's
    /// number or a code goes on the clipboard, kept out of its history, and the tooltip says "Copied".
    /// </summary>
    internal async void TemplateButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TemplateButtonItem item) return;
        if (MessageItemViewModel.TemplateLink(item.Button) is { } uri)
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
            return;
        }
        if (MessageItemViewModel.TemplateCopy(item.Button) is not { } words || sender is not Control button) return;
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(words);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(package,
                new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        }
        catch (COMException)
        {
            // Another app holds the clipboard for a moment: nothing is said, and the button can be pressed again.
            return;
        }
        var copied = Helpers.AppStrings.Get("EngineTemplateCopied");
        var tip = new ToolTip { Content = copied };
        tip.Closed += (_, _) => ToolTipService.SetToolTip(button, item.Tip);
        ToolTipService.SetToolTip(button, tip);
        tip.IsOpen = true;
        FrameworkElementAutomationPeer.FromElement(button)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, copied, "TemplateCopied");
    }

    /// <summary>A shared contact's "Message": the user's chat with them opens (C3c, UX-CHAT-60).</summary>
    internal void ContactMessage_Click(object sender, RoutedEventArgs e) => ItemOf(sender)?.MessageContact();

    /// <summary>"Add to group" on a shared contact (D6): the bar says what WhatsApp answered.</summary>
    internal void ContactAdd_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _ = ViewModel.AddContactAsync(item);
    }

    /// <summary>A shared place, on the map chosen in Settings (plan C3 decision 5).</summary>
    internal async void Place_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item && ViewModel.PlaceLink(item) is { } uri) await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// "Couldn't download" and why, in the Error InfoBar above the bottom bar (UX-CHAT-34). The same
    /// words again restart its time instead of flashing it; new words close and open it, so Narrator reads them.
    /// </summary>
    private void OnDownloadNoticed(object? sender, DownloadNotice notice)
    {
        if (notice.Title is null || notice.Text is null)
        {
            if (DownloadErrorBar.IsOpen && notice.Message == _errorMessage) DownloadErrorBar.IsOpen = false;
            return;
        }
        _errorBar ??= new Helpers.InfoBarAutoDismiss(DownloadErrorBar, DownloadErrorBarEntrance);
        _errorMessage = notice.Message;
        if (DownloadErrorBar.IsOpen && DownloadErrorBar.Title == notice.Title && DownloadErrorBar.Message == notice.Text)
        {
            _errorBar.RestartCountdown();
            return;
        }
        if (DownloadErrorBar.IsOpen) DownloadErrorBar.IsOpen = false;
        DownloadErrorBar.Title = notice.Title;
        DownloadErrorBar.Message = notice.Text;
        DownloadTryAgainButton.Visibility = notice.MayTryAgain ? Visibility.Visible : Visibility.Collapsed;
        _errorBar.Open();
    }

    private void OnDownloadTryAgain(object sender, RoutedEventArgs e)
    {
        DownloadErrorBar.IsOpen = false;
        ViewModel.TryDownloadAgain(_errorMessage);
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
