using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using People.Core.Interfaces;
using People.Core.Models;
using People.ViewModels;
using People.Views.Dialogs;

namespace People.Views;

public sealed partial class ConversationPage : Page
{
    public ConversationViewModel ViewModel { get; }
    private readonly DispatcherTimer _pillHideTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _isPillVisible;

    private Flyout? _quickReactionFlyout;
    private Flyout? _fullEmojiPickerFlyout;
    private Flyout? _reactionDetailsFlyout;
    private People.Controls.QuickReactionPicker? _quickReactionPicker;
    private People.Controls.EmojiReactionPicker? _fullEmojiPicker;
    private People.Controls.ReactionDetailsControl? _reactionDetailsControl;
    private Message? _activeReactionMessage;
    private FrameworkElement? _activeReactionButton;

    private MenuFlyout? _textContextMenu;
    private MenuFlyout? _mediaContextMenu;
    private MenuFlyout? _documentContextMenu;
    private MenuFlyout? _revokedContextMenu;
    private Message? _contextMenuTargetMessage;

    private static readonly SvgImageSource _lightDoodleSource = new(new Uri("ms-appx:///Assets/Background/whatsapp_doodle_light.svg"));
    private static readonly SvgImageSource _darkDoodleSource = new(new Uri("ms-appx:///Assets/Background/whatsapp_doodle_dark.svg"));

    public ConversationPage()
    {
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        // Cached pages miss theme changes made while they are off screen (UX-COLOR-15).
        Helpers.CachedPageTheme.Follow(this);
        ViewModel = App.Current.Services.GetRequiredService<ConversationViewModel>();
        InitializeComponent();

        // Only pages in the visual tree answer a blocked-file request; the VM is shared with the flyout.
        Unloaded += (s, e) =>
        {
            ViewModel.DangerousFileBlocked -= OnDangerousFileBlocked;
            ViewModel.FileActionFailed -= OnFileActionFailed;
            ViewModel.MediaDownloadFailed -= OnMediaDownloadFailed;
            ViewModel.MediaDownloadStarted -= OnMediaDownloadStarted;
            CloseDownloadError();
        };

        Loaded += (s, e) =>
        {
            ViewModel.DangerousFileBlocked -= OnDangerousFileBlocked;
            ViewModel.DangerousFileBlocked += OnDangerousFileBlocked;
            ViewModel.FileActionFailed -= OnFileActionFailed;
            ViewModel.FileActionFailed += OnFileActionFailed;
            ViewModel.MediaDownloadFailed -= OnMediaDownloadFailed;
            ViewModel.MediaDownloadFailed += OnMediaDownloadFailed;
            ViewModel.MediaDownloadStarted -= OnMediaDownloadStarted;
            ViewModel.MediaDownloadStarted += OnMediaDownloadStarted;
            // WinUI raises the InfoBar's "opened" announcement only through an existing peer, so
            // the first error would be silent for Narrator without one (UX-CHAT-34).
            Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(DownloadErrorBar);
            UpdateBubbleMaxWidth(ActualWidth);
            if (this.XamlRoot != null && FlyoutWindow.CurrentFlyoutWindow != null && this.XamlRoot == FlyoutWindow.CurrentFlyoutWindow.Content?.XamlRoot)
            {
                ApplyFlyoutTheming(FlyoutWindow.CurrentFlyoutResources);
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                MessageInputBox?.Focus(FocusState.Programmatic);
            });
        };

        SizeChanged += (s, e) =>
        {
            UpdateBubbleMaxWidth(e.NewSize.Width);
        };

        ActualThemeChanged += (s, e) =>
        {
            if (DoodleCanvas != null)
            {
                UpdateDoodleTiles(DoodleCanvas.ActualWidth, DoodleCanvas.ActualHeight);
            }
            Bindings.Update();
        };

        _pillHideTimer.Tick += (s, e) =>
        {
            _pillHideTimer.Stop();
            HideFloatingDatePill();
        };

        ViewModel.Messages.CollectionChanged += (s, e) =>
        {
            // Auto-scroll to bottom only for new bottom messages when already near bottom or when sending outgoing
            if (ViewModel.Messages.Count > 0 && e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
            {
                if (!ViewModel.IsLoading && !ViewModel.IsLoadingOlder &&
                    e.NewStartingIndex >= ViewModel.Messages.Count - (e.NewItems?.Count ?? 1))
                {
                    bool addedIsOutgoing = e.NewItems?.OfType<Message>().Any(m => m.IsOutgoing) == true;
                    bool isNearBottom = _messagesScrollViewer == null ||
                        (_messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset) <= 160;
                    if (isNearBottom || addedIsOutgoing)
                    {
                        MessagesListView.ScrollIntoView(ViewModel.Messages[^1]);
                    }
                }
            }
        };

        ViewModel.InitialMessagesLoaded += (s, e) =>
        {
            _initialLoadCts?.Cancel();
            _initialLoadCts?.Dispose();
            _initialLoadCts = new CancellationTokenSource();
            var token = _initialLoadCts.Token;

            _initialLoadComplete = false;
            _isRestoringScrollAnchor = false;

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                if (token.IsCancellationRequested) return;
                ScrollToTarget();
                _lastScrollVerticalOffset = _messagesScrollViewer?.VerticalOffset ?? 0;
                _initialLoadComplete = true;

                // Chat open ends once the scroll's layout has run (plan-09 A1).
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    People.Core.Diagnostics.PerfLog.EndChatOpen);
            });

            if (ViewModel.Messages.Any(m => m.ShowUnreadSeparator))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(75, token);
                        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            if (token.IsCancellationRequested) return;
                            ScrollToTarget();
                            _lastScrollVerticalOffset = _messagesScrollViewer?.VerticalOffset ?? 0;
                        });
                    }
                    catch (OperationCanceledException) { }
                }, token);
            }
        };

        ViewModel.OlderMessagesLoaded += (s, anchor) =>
        {
            if (anchor != null)
            {
                _isRestoringScrollAnchor = true;
                MessagesListView.ScrollIntoView(anchor, ScrollIntoViewAlignment.Leading);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try
                    {
                        EnsureContainerBelowHeader(anchor, 8);
                        _lastScrollVerticalOffset = _messagesScrollViewer?.VerticalOffset ?? 0;
                    }
                    finally
                    {
                        _isRestoringScrollAnchor = false;
                    }
                });
            }
        };

        ViewModel.ActiveVideoSourceChanged += (s, path) =>
        {
            // On the UI thread (closing the viewer) this runs at once, before x:Load unloads the
            // player; queued, it found the player already gone and never stopped it (2d retest 2).
            if (DispatcherQueue.HasThreadAccess) SetViewerVideo(path);
            else DispatcherQueue.TryEnqueue(() => SetViewerVideo(path));
        };

        void SetViewerVideo(string? path)
        {
            {
                if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                {
                    if (MediaViewerPlayer == null) FindName(nameof(MediaViewerOverlay));
                    if (MediaViewerPlayer != null)
                    {
                        var previous = MediaViewerPlayer.Source;
                        MediaViewerPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path));
                        (previous as IDisposable)?.Dispose();
                    }
                }
                else if (MediaViewerPlayer != null)
                {
                    // Pause, detach, then dispose the source, as Microsoft Learn's MediaPlayerElement
                    // page describes.
                    var player = MediaViewerPlayer.MediaPlayer;
                    var source = MediaViewerPlayer.Source;
                    if (player?.PlaybackSession?.CanPause == true)
                    {
                        player.Pause();
                    }
                    MediaViewerPlayer.Source = null;
                    (source as IDisposable)?.Dispose();
                }
            }
        }

        KeyDown += (s, e) =>
        {
            if (WhiteBoardOverlay?.Visibility == Visibility.Visible && e.Key == Windows.System.VirtualKey.Escape)
            {
                WhiteBoardOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        };

        // Esc closes the viewer (UX-CHAT-26). PreviewKeyDown reaches the page before anything
        // inside it, so it works wherever focus is in the page. After a click on the video, the key
        // stopped passing through the page at all (2d retests 3 and 4), so the viewer also has an
        // Esc accelerator (MediaViewerEscape_Invoked). WinUI 3's player has no full-window mode
        // (its template leaves the button out), so Esc is always the viewer's.
        PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && ViewModel.IsMediaViewerOpen)
            {
                ViewModel.CloseMediaViewer();
                e.Handled = true;
            }
        };

        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ConversationViewModel.IsMediaViewerOpen) && ViewModel.IsMediaViewerOpen)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        if (MediaViewerOverlay == null) FindName(nameof(MediaViewerOverlay));
                        LightboxEntranceStoryboard?.Begin();
                    }
                    catch { }
                });
            }
        };
    }

    /// <summary>
    /// The viewer's Esc for when the key doesn't pass through the page (see the PreviewKeyDown
    /// handler). The accelerator has no ScopeOwner, so WinUI invokes it wherever focus is once
    /// nothing on the focused element's path handled the key (Microsoft Learn, Keyboard
    /// accelerators, "Resolving accelerators"). It lives on the viewer, which is loaded only
    /// while open (x:Load). Needed because a click on the photo or the player leaves focus on a
    /// ScrollViewer outside the page (2d retest 5 log, 2026-12-15), so the key never reaches it.
    /// </summary>
    private void MediaViewerEscape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.IsMediaViewerOpen) return;
        ViewModel.CloseMediaViewer();
        args.Handled = true;
    }

    private ScrollViewer? _messagesScrollViewer;
    private bool _initialLoadComplete;
    private bool _isRestoringScrollAnchor;
    private double _lastScrollVerticalOffset;
    private CancellationTokenSource? _initialLoadCts;

    private void ScrollToTarget(bool forceBottom = false)
    {
        if (ViewModel == null || ViewModel.Messages.Count == 0) return;

        if (_messagesScrollViewer == null)
        {
            MessagesListView.UpdateLayout();
            _messagesScrollViewer = FindVisualChild<ScrollViewer>(MessagesListView);
        }

        var unreadTarget = forceBottom ? null : ViewModel.Messages.FirstOrDefault(m => m.ShowUnreadSeparator);
        if (unreadTarget != null)
        {
            MessagesListView.ScrollIntoView(unreadTarget, ScrollIntoViewAlignment.Leading);
            EnsureContainerBelowHeader(unreadTarget, 12);
        }
        else
        {
            if (_messagesScrollViewer != null && _messagesScrollViewer.ScrollableHeight > 0)
            {
                _messagesScrollViewer.ChangeView(null, _messagesScrollViewer.ScrollableHeight, null, disableAnimation: true);
            }
            MessagesListView.ScrollIntoView(ViewModel.Messages[^1], ScrollIntoViewAlignment.Default);
        }

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateScrollToBottomButton);
    }

    private void EnsureContainerBelowHeader(object targetItem, double extraGap)
    {
        MessagesListView.UpdateLayout();
        if (_messagesScrollViewer == null)
        {
            _messagesScrollViewer = FindVisualChild<ScrollViewer>(MessagesListView);
        }
        if (_messagesScrollViewer == null) return;

        double headerH = ConversationHeaderBorder?.ActualHeight ?? 0;
        if (headerH <= 0 && HeaderSpacer != null) headerH = HeaderSpacer.Height;
        if (headerH <= 0) headerH = 73;
        double desiredTop = headerH + extraGap;

        if (MessagesListView.ContainerFromItem(targetItem) is FrameworkElement container)
        {
            var topY = container.TransformToVisual(MessagesListView).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            if (topY < desiredTop)
            {
                double delta = desiredTop - topY;
                double targetOffset = Math.Max(0, _messagesScrollViewer.VerticalOffset - delta);
                _messagesScrollViewer.ChangeView(null, targetOffset, null, disableAnimation: true);
            }
        }
        else if (_messagesScrollViewer.VerticalOffset > 0)
        {
            double targetOffset = Math.Max(0, _messagesScrollViewer.VerticalOffset - desiredTop);
            _messagesScrollViewer.ChangeView(null, targetOffset, null, disableAnimation: true);
        }
    }

    private bool _isScrollToBottomVisible;

    private void ConversationHeaderBorder_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double headerH = e.NewSize.Height;
        if (headerH <= 0) return;

        if (HeaderSpacer != null)
        {
            HeaderSpacer.Height = headerH;
        }
        if (FloatingDatePill != null)
        {
            FloatingDatePill.Margin = new Thickness(0, headerH + 16, 0, 0);
        }
    }

    private void UpdateScrollToBottomButton()
    {
        if (ScrollToBottomContainer == null) return;

        bool shouldShow = _messagesScrollViewer != null
            && ViewModel != null
            && ViewModel.Messages.Count > 0
            && (_messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset) > 120;

        if (shouldShow == _isScrollToBottomVisible) return;
        _isScrollToBottomVisible = shouldShow;

        if (shouldShow)
        {
            ScrollToBottomContainer.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation { To = 1.0, Duration = TimeSpan.FromMilliseconds(160) };
            var sb = new Storyboard();
            Storyboard.SetTarget(anim, ScrollToBottomContainer);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
            sb.Begin();
        }
        else
        {
            var anim = new DoubleAnimation { To = 0.0, Duration = TimeSpan.FromMilliseconds(140) };
            var sb = new Storyboard();
            Storyboard.SetTarget(anim, ScrollToBottomContainer);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
            sb.Completed += (_, _) =>
            {
                if (!_isScrollToBottomVisible && ScrollToBottomContainer != null)
                {
                    ScrollToBottomContainer.Visibility = Visibility.Collapsed;
                }
            };
            sb.Begin();
        }
    }

    private void ScrollToBottomButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null || ViewModel.Messages.Count == 0) return;

        if (_messagesScrollViewer != null)
        {
            _messagesScrollViewer.ChangeView(null, _messagesScrollViewer.ScrollableHeight, null, disableAnimation: false);
        }
        else
        {
            MessagesListView.ScrollIntoView(ViewModel.Messages[^1], ScrollIntoViewAlignment.Default);
        }
    }

    private void MessagesListView_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _messagesScrollViewer = FindVisualChild<ScrollViewer>(MessagesListView);
        if (_messagesScrollViewer != null)
        {
            _messagesScrollViewer.ViewChanged += MessagesScrollViewer_ViewChanged;
        }
        MessagesListView.PointerWheelChanged += MessagesListView_PointerWheelChanged;
        UpdateBubbleMaxWidth(MessagesListView.ActualWidth > 0 ? MessagesListView.ActualWidth : ActualWidth);
        ScrollToTarget();
    }

    /// <summary>The focus move this page last redirected, so it never redirects one move twice.</summary>
    private Guid _redirectedFocusMove;

    /// <summary>
    /// Tab or Shift+Tab into the messages lands on the newest message, which sits right above the
    /// composer, instead of the last message that had focus (UX-KBD-09). Its Cancel or Retry is then
    /// one Tab away. Arrow keys still move between messages, and a click is left alone.
    /// Follows the GettingFocus sample in "Programmatic focus navigation" on Microsoft Learn: redirect
    /// only when focus comes from outside the list, and mark the event handled once redirected.
    /// The first version did neither, and every Shift+Tab into the list crashed the app (retest 3,
    /// 2026-12-12): the list moved focus back to the message it remembered, this handler moved it
    /// to the newest again, and so on. A target anywhere inside the newest message is now accepted,
    /// and each focus move is redirected at most once. Since retest 5 the move is cancelled and
    /// the newest focused after it, because the list overrides a changed target (see below).
    /// </summary>
    private void MessagesListView_GettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.FocusState != FocusState.Keyboard ||
            args.Direction is not (FocusNavigationDirection.Next or FocusNavigationDirection.Previous))
        {
            return;
        }
        if (args.OldFocusedElement is DependencyObject old && IsInside(old, MessagesListView)) return;
        if (args.CorrelationId != Guid.Empty && args.CorrelationId == _redirectedFocusMove) return;

        int count = MessagesListView.Items.Count;
        // Not realized when scrolled away from the bottom: the list's own choice stands.
        if (count == 0 || MessagesListView.ContainerFromIndex(count - 1) is not ListViewItem newest) return;
        // Shift+Tab may land on the newest message's own Cancel or React button: that is fine.
        if (args.NewFocusedElement is DependencyObject target && IsInside(target, newest)) return;

        // The list sends focus that enters it to the message it remembers and overrides a changed
        // target (the retest 3 loop), so a redirect here only worked while it remembered the newest
        // anyway: after a new video, Shift+Tab still landed on the one before (retest 5). The move
        // is cancelled instead, and the newest message is focused straight after the event, which
        // Microsoft Learn allows once the focus events have finished bubbling. That move has no
        // Tab direction, so this handler leaves it alone, and the list then remembers the newest.
        var from = args.OldFocusedElement;
        if (!args.TryCancel()) return;
        args.Handled = true;
        _redirectedFocusMove = args.CorrelationId;
        DispatcherQueue.TryEnqueue(() =>
        {
            // Only if nothing else moved focus meanwhile and the message is still the newest shown.
            if (newest.XamlRoot != null
                && ReferenceEquals(FocusManager.GetFocusedElement(newest.XamlRoot), from)
                && ReferenceEquals(newest, MessagesListView.ContainerFromIndex(MessagesListView.Items.Count - 1)))
            {
                newest.Focus(FocusState.Keyboard);
            }
        });
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private void UpdateBubbleMaxWidth(double availableWidth)
    {
        if (availableWidth <= 0) return;
        // ListView padding (16*2=32) + Reaction trigger button (28) + column spacing (6) + bubble tail margins (14) = 80
        double computedBubbleWidth = availableWidth - 80;
        double bubbleMax = Math.Clamp(computedBubbleWidth, 180, 480);
        double mediaMax = Math.Clamp(computedBubbleWidth - 38, 160, 320);

        People.Core.Models.Message.SharedMaxBubbleWidth = bubbleMax;
        People.Core.Models.Message.SharedMaxMediaWidth = mediaMax;
        ViewModel?.NotifyBubbleLayoutChanged();
    }

    private void MessagesListView_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (ViewModel == null || !_initialLoadComplete || _isRestoringScrollAnchor || ViewModel.IsLoadingOlder || !ViewModel.HasMoreOlderMessages || ViewModel.Messages.Count == 0) return;

        var pointerPoint = e.GetCurrentPoint(MessagesListView);
        int delta = pointerPoint.Properties.MouseWheelDelta;
        if (delta > 0) // Scrolling up
        {
            if (_messagesScrollViewer == null || _messagesScrollViewer.VerticalOffset <= 60)
            {
                _ = ViewModel.LoadOlderMessagesCommand.ExecuteAsync(null);
            }
        }
    }

    private void MessagesScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_messagesScrollViewer == null || ViewModel == null) return;

        double currentOffset = _messagesScrollViewer.VerticalOffset;
        bool scrolledUp = currentOffset < _lastScrollVerticalOffset;
        _lastScrollVerticalOffset = currentOffset;

        // Trigger older history load only on an active upward scroll near the top, never on anchor restore/layout collapse
        if (_initialLoadComplete && !_isRestoringScrollAnchor && scrolledUp &&
            _messagesScrollViewer.ScrollableHeight > 100 && currentOffset <= 60 &&
            !ViewModel.IsLoadingOlder && ViewModel.HasMoreOlderMessages && ViewModel.Messages.Count > 0)
        {
            _ = ViewModel.LoadOlderMessagesCommand.ExecuteAsync(null);
        }

        UpdateFloatingDatePill();
        UpdateScrollToBottomButton();
        People.Controls.MessageBubbleRowControl.ClearActiveHover();
        if (_initialLoadComplete)
        {
            ShowFloatingDatePill();
            _pillHideTimer.Stop();
            _pillHideTimer.Start();
        }
    }

    private void ShowFloatingDatePill()
    {
        if (_isPillVisible) return;
        _isPillVisible = true;
        AnimatePill(0, 1.0);
    }

    private void HideFloatingDatePill()
    {
        if (!_isPillVisible) return;
        _isPillVisible = false;
        AnimatePill(-50, 0.0);
    }

    private void AnimatePill(double targetY, double targetOpacity)
    {
        if (FloatingDatePill == null || PillTransform == null) return;
        var animY = new DoubleAnimation
        {
            To = targetY,
            Duration = TimeSpan.FromMilliseconds(250),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var animOp = new DoubleAnimation
        {
            To = targetOpacity,
            Duration = TimeSpan.FromMilliseconds(200)
        };
        var sb = new Storyboard();
        Storyboard.SetTarget(animY, PillTransform);
        Storyboard.SetTargetProperty(animY, "Y");
        Storyboard.SetTarget(animOp, FloatingDatePill);
        Storyboard.SetTargetProperty(animOp, "Opacity");
        sb.Children.Add(animY);
        sb.Children.Add(animOp);
        sb.Begin();
    }

    private void MessageInputBox_PreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        // D4 (UX-CHAT-23): Esc closes the reply strip; the text and the focus stay in the box.
        if (e.Key == Windows.System.VirtualKey.Escape && ViewModel.IsReplying)
        {
            e.Handled = true;
            ViewModel.CancelReply();
            return;
        }

        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            var settingsService = App.Current.Services.GetRequiredService<ISettingsService>();
            bool enterSendsMessage = settingsService.GetValue<bool>("EnterSendsMessage", true);

            if (enterSendsMessage)
            {
                var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
                bool isShiftDown = (shiftState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;

                if (!isShiftDown)
                {
                    e.Handled = true;
                    if (ViewModel.SendMessageCommand.CanExecute(null))
                    {
                        ViewModel.SendMessageCommand.Execute(null);
                    }
                }
            }
        }
    }

    private void UpdateFloatingDatePill()
    {
        if (_messagesScrollViewer == null || ViewModel == null || ViewModel.Messages.Count == 0) return;

        if (_messagesScrollViewer.VerticalOffset <= 10)
        {
            var first = ViewModel.Messages.FirstOrDefault();
            if (first != null)
            {
                ViewModel.CurrentChatDateString = ConversationViewModel.FormatChatDate(first.Timestamp);
                return;
            }
        }

        if (_messagesScrollViewer.VerticalOffset >= _messagesScrollViewer.ScrollableHeight - 10)
        {
            var last = ViewModel.Messages.LastOrDefault();
            if (last != null)
            {
                ViewModel.CurrentChatDateString = ConversationViewModel.FormatChatDate(last.Timestamp);
                return;
            }
        }

        if (MessagesListView.ItemsPanelRoot is ItemsStackPanel itemsPanel)
        {
            int idx = itemsPanel.FirstVisibleIndex;
            if (idx >= 0 && idx < ViewModel.Messages.Count)
            {
                if (idx + 1 < ViewModel.Messages.Count &&
                    MessagesListView.ContainerFromIndex(idx) is FrameworkElement container)
                {
                    double headerBottom = (ConversationHeaderBorder?.ActualHeight > 0 ? ConversationHeaderBorder.ActualHeight : 73) + 12;
                    var bottomPt = container.TransformToVisual(MessagesListView)
                        .TransformPoint(new Windows.Foundation.Point(0, container.ActualHeight));
                    if (bottomPt.Y < headerBottom)
                    {
                        idx++;
                    }
                }

                ViewModel.CurrentChatDateString = ConversationViewModel.FormatChatDate(ViewModel.Messages[idx].Timestamp);
            }
        }
    }

    private static T? FindVisualChild<T>(Microsoft.UI.Xaml.DependencyObject parent) where T : Microsoft.UI.Xaml.DependencyObject
    {
        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T typedChild)
            {
                return typedChild;
            }
            var nested = FindVisualChild<T>(child);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    private static T? FindParent<T>(Microsoft.UI.Xaml.DependencyObject child) where T : Microsoft.UI.Xaml.DependencyObject
    {
        var current = child;
        while (current != null)
        {
            if (current is T parent) return parent;
            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void DoodleCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDoodleTiles(e.NewSize.Width, e.NewSize.Height);
    }

    private void UpdateDoodleTiles(double width, double height)
    {
        if (width <= 0 || height <= 0 || DoodleCanvas == null) return;

        DoodleCanvas.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, width, height)
        };

        const double tileWidth = 300.0;
        const double tileHeight = 534.22;

        int cols = (int)Math.Ceiling(width / tileWidth);
        int rows = (int)Math.Ceiling(height / tileHeight);
        int totalNeeded = cols * rows;

        var isLight = ActualTheme == ElementTheme.Light;
        var currentSource = isLight ? _lightDoodleSource : _darkDoodleSource;

        while (DoodleCanvas.Children.Count < totalNeeded)
        {
            var img = new Image
            {
                Width = tileWidth,
                Height = tileHeight,
                Stretch = Stretch.Uniform,
                Source = currentSource,
                IsHitTestVisible = false
            };
            DoodleCanvas.Children.Add(img);
        }

        int idx = 0;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var img = (Image)DoodleCanvas.Children[idx++];
                img.Visibility = Visibility.Visible;
                img.Source = currentSource;
                Canvas.SetLeft(img, c * tileWidth);
                Canvas.SetTop(img, r * tileHeight);
            }
        }

        for (int i = idx; i < DoodleCanvas.Children.Count; i++)
        {
            DoodleCanvas.Children[i].Visibility = Visibility.Collapsed;
        }
    }

    private string? _loadedChatId;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // An error about another chat never shows here (UX-CHAT-34).
        CloseDownloadError();
        _initialLoadComplete = false;
        _isScrollToBottomVisible = false;
        _isPillVisible = false;
        _pillHideTimer.Stop();
        if (FloatingDatePill != null)
        {
            FloatingDatePill.Opacity = 0;
        }
        if (PillTransform != null)
        {
            PillTransform.Y = -50;
        }
        if (ScrollToBottomContainer != null)
        {
            ScrollToBottomContainer.Opacity = 0;
            ScrollToBottomContainer.Visibility = Visibility.Collapsed;
        }
        if (e.Parameter is Chat chat)
        {
            _loadedChatId = chat.Id;
            ViewModel.LoadChat(chat);
        }
        else
        {
            _loadedChatId = null;
        }
        base.OnNavigatedTo(e);

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            MessageInputBox?.Focus(FocusState.Programmatic);
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        var loadedId = _loadedChatId;
        _loadedChatId = null;
        CloseDownloadError();
        // Leaving the chat with the viewer open stops its video too.
        if (ViewModel.IsMediaViewerOpen) ViewModel.CloseMediaViewer();
        ViewModel.CancelLoading();
        ViewModel.ClearUnreadSeparators();

        if (!string.IsNullOrEmpty(loadedId))
        {
            bool openInOtherWindow = false;
            var mw = App.Current.MainWindow;
            if (mw?.Content is MainShellPage shell &&
                shell.ContentFrameContent is ChatListPage mainList &&
                this.XamlRoot != mw.Content?.XamlRoot &&
                mainList.GetActiveConversation() is { } mainChat &&
                ConversationViewModel.ChatIdsMatch(mainChat.Id, loadedId))
            {
                openInOtherWindow = true;
            }
            if (!openInOtherWindow &&
                FlyoutWindow.CurrentFlyoutWindow is { IsFlyoutVisible: true } fw &&
                this.XamlRoot != fw.Content?.XamlRoot &&
                fw.GetActiveConversation() is { } flyChat &&
                ConversationViewModel.ChatIdsMatch(flyChat.Id, loadedId))
            {
                openInOtherWindow = true;
            }
            if (!openInOtherWindow &&
                ViewModel.CurrentChat != null &&
                ConversationViewModel.ChatIdsMatch(ViewModel.CurrentChat.Id, loadedId))
            {
                ViewModel.CurrentChat = null;
                ViewModel.Messages.Clear();
            }
        }

        base.OnNavigatedFrom(e);
    }

    private void MediaAttachment_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement fe &&
            fe.Visibility == Visibility.Visible &&
            e.NewSize.Width > 0 &&
            fe.DataContext is Message msg)
        {
            msg.RenderedMediaWidth = Math.Ceiling(e.NewSize.Width);
        }
    }

    private void MediaBubble_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (e.Handled || IsFromInteractiveChild(e.OriginalSource, sender))
        {
            e.Handled = true;
            return;
        }
        if ((sender as FrameworkElement)?.DataContext is Message msg)
        {
            _ = ViewModel.OpenMediaViewerAsync(msg);
        }
    }

    /// <summary>Opens and closes the download error bar by itself (UX-CHAT-34).</summary>
    private Helpers.InfoBarAutoDismiss? _downloadErrorBarTimer;

    /// <summary>The message the download error bar is about, while it is open.</summary>
    private string? _downloadErrorMessageId;

    private void OnMediaDownloadFailed(object? sender, MediaDownloadFailedEventArgs e)
    {
        // Only for the chat on screen; the bubble already shows its download button again.
        if (e.Message.ChatId == _loadedChatId && XamlRoot != null
            && Helpers.MediaDownloadText.TextFor(e.Message, e.Failure) is { } text)
        {
            ShowDownloadError(e.Message.Id, Helpers.MediaDownloadText.UnavailableTitle, text);
        }
    }

    /// <summary>A new try of the file the bar is about closes the bar (UX-CHAT-34).</summary>
    private void OnMediaDownloadStarted(object? sender, Message msg)
    {
        if (DownloadErrorBar.IsOpen && msg.Id == _downloadErrorMessageId)
        {
            DownloadErrorBar.IsOpen = false;
        }
    }

    /// <summary>
    /// "Couldn't download / This photo is no longer available. Ask Sam to send it again." in the
    /// Error InfoBar above the message box (UX-CHAT-34; Ashish chose it on 2026-12-14 over the
    /// centred flyout, which looked out of place). It opens without taking focus, and the InfoBar
    /// tells Narrator what it says.
    /// </summary>
    private void ShowDownloadError(string messageId, string title, string text)
    {
        _downloadErrorBarTimer ??= new Helpers.InfoBarAutoDismiss(DownloadErrorBar, DownloadErrorBarEntrance);

        if (DownloadErrorBar.IsOpen && DownloadErrorBar.Title == title && DownloadErrorBar.Message == text)
        {
            // Already saying this: it doesn't open again, so it doesn't flash (InfoBar guidance).
            // The full time starts again and Narrator hears the answer to the new try.
            _downloadErrorMessageId = messageId;
            _downloadErrorBarTimer.RestartCountdown();
            AnnounceDownloadErrorAgain(title, text);
            return;
        }

        // New text while open: close and open again, which is how Microsoft Learn says to make
        // Narrator read an InfoBar's new text.
        if (DownloadErrorBar.IsOpen) DownloadErrorBar.IsOpen = false;
        DownloadErrorBar.Title = title;
        DownloadErrorBar.Message = text;
        _downloadErrorMessageId = messageId;

        // The bar takes room from the bottom of the list: at the bottom, the latest message stays in view.
        bool atBottom = _messagesScrollViewer is { } viewer && viewer.ScrollableHeight - viewer.VerticalOffset < 1;
        _downloadErrorBarTimer.Open();
        if (atBottom && _messagesScrollViewer != null)
        {
            UpdateLayout();
            _messagesScrollViewer.ChangeView(null, _messagesScrollViewer.ScrollableHeight, null, disableAnimation: true);
        }
    }

    private void AnnounceDownloadErrorAgain(string title, string text)
    {
        try
        {
            Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(DownloadErrorBar)?.RaiseNotificationEvent(
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
                $"{title} {text}",
                "PeopleDownloadError");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Download error announcement failed: {ex.Message}");
        }
    }

    private void CloseDownloadError()
    {
        if (DownloadErrorBar.IsOpen) DownloadErrorBar.IsOpen = false;
    }

    private void DownloadErrorBar_Closing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        // Closed with its button from the keyboard: focus goes to the message box rather than
        // nowhere when the button disappears.
        if (args.Reason == InfoBarCloseReason.CloseButton && _downloadErrorBarTimer?.ContainsFocus() == true)
        {
            MessageInputBox?.Focus(FocusState.Programmatic);
        }
    }

    private void DownloadErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _downloadErrorMessageId = null;
    }

    private void OpenMediaInApp_Click(object sender, RoutedEventArgs e)
    {
        if (GetMessageFromSender(sender) is Message msg)
        {
            _ = ViewModel.OpenMediaViewerAsync(msg);
        }
    }

    private void OpenMediaDefaultApp_Click(object sender, RoutedEventArgs e)
    {
        if (GetMessageFromSender(sender) is Message msg)
        {
            NoteOpenRequest();
            _ = ViewModel.OpenMessageInDefaultAppAsync(msg);
        }
    }

    private void DocumentCard_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (e.Handled || IsFromInteractiveChild(e.OriginalSource, sender))
        {
            e.Handled = true;
            return;
        }
        if (GetMessageFromSender(sender) is Message msg)
        {
            NoteOpenRequest();
            _ = ViewModel.DownloadAndOpenDocumentAsync(msg);
        }
    }

    private void DocumentButton_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private static bool IsFromInteractiveChild(object? originalSource, object container)
    {
        DependencyObject? current = originalSource as DependencyObject;
        DependencyObject? stopAt = container as DependencyObject;
        while (current != null && !ReferenceEquals(current, stopAt))
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void OpenDocumentDefaultApp_Click(object sender, RoutedEventArgs e)
    {
        if (GetMessageFromSender(sender) is Message msg)
        {
            NoteOpenRequest();
            _ = ViewModel.DownloadAndOpenDocumentAsync(msg);
        }
    }

    private void SaveMediaAs_Click(object sender, RoutedEventArgs e)
    {
        if (GetMessageFromSender(sender) is Message msg)
        {
            NoteOpenRequest();
            _ = ViewModel.SaveMediaAsAsync(msg);
        }
    }

    private Message? GetMessageFromSender(object sender)
    {
        if (sender is FrameworkElement fe)
        {
            if (fe.DataContext is Message directMsg)
                return directMsg;
            DependencyObject? current = fe;
            while (current != null)
            {
                if (current is FrameworkElement elem && elem.DataContext is Message msg)
                    return msg;
                current = VisualTreeHelper.GetParent(current);
            }
        }
        return _contextMenuTargetMessage;
    }

    private void MenuFlyout_Opening(object sender, object e)
    {
        if (sender is MenuFlyout menu)
        {
            FlyoutWindow.ApplyMenuFlyoutTheming(menu, this.XamlRoot);
        }
    }

    private void MessageBubble_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (args.Handled) return;

        if (sender is FrameworkElement fe && fe.DataContext is Message msg)
        {
            _contextMenuTargetMessage = msg;
            MenuFlyout flyout;
            if (msg.IsRevoked)
            {
                flyout = GetOrCreateRevokedContextMenu();
            }
            else if (msg.Content?.IsImage == true || msg.Content?.IsVideo == true)
            {
                flyout = GetOrCreateMediaContextMenu();
            }
            else if (msg.Content?.IsDocument == true || msg.Content?.IsAudio == true)
            {
                flyout = GetOrCreateDocumentContextMenu();
            }
            else
            {
                flyout = GetOrCreateTextContextMenu();
            }

            if (!msg.IsRevoked)
            {
                EnsureRetryItem(flyout);
                ShowRetryItemFor(flyout, msg);
            }

            args.Handled = true;
            if (args.TryGetPosition(fe, out var pt))
            {
                flyout.ShowAt(fe, new FlyoutShowOptions { Position = pt });
            }
            else
            {
                flyout.ShowAt(fe);
            }
        }
    }

    // UX-CHAT-29: Retry heads the menu of a message that wasn't sent, and is hidden otherwise.
    // The menus are shared by every bubble, so the item is added once and toggled per opening.
    private const string RetryMenuTag = "retry";

    private void EnsureRetryItem(MenuFlyout menu)
    {
        if (menu.Items.Any(i => RetryMenuTag.Equals(i.Tag)))
        {
            return;
        }

        var retryItem = new MenuFlyoutItem
        {
            Text = s_strings.Value.GetString("MessageRetryMenuItem"),
            Icon = new FontIcon { Glyph = "" },
            Tag = RetryMenuTag,
        };
        retryItem.Click += MessageRetry_Click;
        menu.Items.Insert(0, retryItem);
        menu.Items.Insert(1, new MenuFlyoutSeparator { Tag = RetryMenuTag });
    }

    private static void ShowRetryItemFor(MenuFlyout menu, Message msg)
    {
        var visibility = msg.IsNotSent ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in menu.Items)
        {
            if (RetryMenuTag.Equals(item.Tag))
            {
                item.Visibility = visibility;
            }
        }
    }

    private void MessageRetry_Click(object sender, RoutedEventArgs e)
    {
        if (GetMessageFromSender(sender) is Message msg && msg.IsNotSent)
        {
            ViewModel.RetryMessageCommand.Execute(msg);
        }
    }

    private MenuFlyout GetOrCreateRevokedContextMenu()
    {
        if (_revokedContextMenu == null)
        {
            _revokedContextMenu = new MenuFlyout();

            var deleteItem = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
            deleteItem.Click += MessageDelete_Click;
            _revokedContextMenu.Items.Add(deleteItem);

            var infoItem = new MenuFlyoutItem { Text = "Info", Icon = new FontIcon { Glyph = "\uE946" } };
            infoItem.Click += MessageInfo_Click;
            _revokedContextMenu.Items.Add(infoItem);
        }
        return _revokedContextMenu;
    }

    private MenuFlyout GetOrCreateTextContextMenu()
    {
        if (_textContextMenu == null)
        {
            _textContextMenu = new MenuFlyout();

            var replyItem = new MenuFlyoutItem { Text = "Reply", Icon = new FontIcon { Glyph = "\uE97A" } };
            replyItem.Click += MessageReply_Click;
            _textContextMenu.Items.Add(replyItem);

            var forwardItem = new MenuFlyoutItem { Text = "Forward", Icon = new FontIcon { Glyph = "\uEE35" } };
            forwardItem.Click += MessageForward_Click;
            _textContextMenu.Items.Add(forwardItem);

            var copyItem = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "\uE8C8" } };
            copyItem.Click += MessageCopy_Click;
            _textContextMenu.Items.Add(copyItem);

            var deleteItem = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
            deleteItem.Click += MessageDelete_Click;
            _textContextMenu.Items.Add(deleteItem);

            var infoItem = new MenuFlyoutItem { Text = "Info", Icon = new FontIcon { Glyph = "\uE946" } };
            infoItem.Click += MessageInfo_Click;
            _textContextMenu.Items.Add(infoItem);
        }
        return _textContextMenu;
    }

    private MenuFlyout GetOrCreateMediaContextMenu()
    {
        if (_mediaContextMenu == null)
        {
            _mediaContextMenu = new MenuFlyout();

            var replyItem = new MenuFlyoutItem { Text = "Reply", Icon = new FontIcon { Glyph = "\uE97A" } };
            replyItem.Click += MessageReply_Click;
            _mediaContextMenu.Items.Add(replyItem);

            var openItem = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\uE93A" } };
            openItem.Click += OpenMediaInApp_Click;
            _mediaContextMenu.Items.Add(openItem);

            var openDefaultItem = new MenuFlyoutItem { Text = "Open with default app", Icon = new FontIcon { Glyph = "\uE7AC" } };
            openDefaultItem.Click += OpenMediaDefaultApp_Click;
            _mediaContextMenu.Items.Add(openDefaultItem);

            var saveAsItem = new MenuFlyoutItem { Text = "Save as", Icon = new FontIcon { Glyph = "\uE74E" } };
            saveAsItem.Click += SaveMediaAs_Click;
            _mediaContextMenu.Items.Add(saveAsItem);

            var forwardItem = new MenuFlyoutItem { Text = "Forward", Icon = new FontIcon { Glyph = "\uEE35" } };
            forwardItem.Click += MessageForward_Click;
            _mediaContextMenu.Items.Add(forwardItem);

            var shareItem = new MenuFlyoutItem { Text = "Share", Icon = new FontIcon { Glyph = "\uE72D" } };
            shareItem.Click += MessageShare_Click;
            _mediaContextMenu.Items.Add(shareItem);

            var copyItem = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "\uE8C8" } };
            copyItem.Click += MessageCopy_Click;
            _mediaContextMenu.Items.Add(copyItem);

            var deleteItem = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
            deleteItem.Click += MessageDelete_Click;
            _mediaContextMenu.Items.Add(deleteItem);

            var infoItem = new MenuFlyoutItem { Text = "Info", Icon = new FontIcon { Glyph = "\uE946" } };
            infoItem.Click += MessageInfo_Click;
            _mediaContextMenu.Items.Add(infoItem);
        }
        return _mediaContextMenu;
    }

    private MenuFlyout GetOrCreateDocumentContextMenu()
    {
        if (_documentContextMenu == null)
        {
            _documentContextMenu = new MenuFlyout();

            var replyItem = new MenuFlyoutItem { Text = "Reply", Icon = new FontIcon { Glyph = "\uE97A" } };
            replyItem.Click += MessageReply_Click;
            _documentContextMenu.Items.Add(replyItem);

            var openDefaultItem = new MenuFlyoutItem { Text = "Open with default app", Icon = new FontIcon { Glyph = "\uE7AC" } };
            openDefaultItem.Click += OpenDocumentDefaultApp_Click;
            _documentContextMenu.Items.Add(openDefaultItem);

            var saveAsItem = new MenuFlyoutItem { Text = "Save as", Icon = new FontIcon { Glyph = "\uE74E" } };
            saveAsItem.Click += SaveMediaAs_Click;
            _documentContextMenu.Items.Add(saveAsItem);

            var forwardItem = new MenuFlyoutItem { Text = "Forward", Icon = new FontIcon { Glyph = "\uEE35" } };
            forwardItem.Click += MessageForward_Click;
            _documentContextMenu.Items.Add(forwardItem);

            var shareItem = new MenuFlyoutItem { Text = "Share", Icon = new FontIcon { Glyph = "\uE72D" } };
            shareItem.Click += MessageShare_Click;
            _documentContextMenu.Items.Add(shareItem);

            var copyItem = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "\uE8C8" } };
            copyItem.Click += MessageCopy_Click;
            _documentContextMenu.Items.Add(copyItem);

            var deleteItem = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
            deleteItem.Click += MessageDelete_Click;
            _documentContextMenu.Items.Add(deleteItem);

            var infoItem = new MenuFlyoutItem { Text = "Info", Icon = new FontIcon { Glyph = "\uE946" } };
            infoItem.Click += MessageInfo_Click;
            _documentContextMenu.Items.Add(infoItem);
        }
        return _documentContextMenu;
    }

    private void MessageReply_Click(object sender, RoutedEventArgs e)
    {
        var msg = GetMessageFromSender(sender);
        if (msg == null) return;

        ViewModel.SetReplyingTo(msg);
        MessageInputBox?.Focus(FocusState.Programmatic);
    }

    private void MessageCopy_Click(object sender, RoutedEventArgs e)
    {
        var msg = GetMessageFromSender(sender);
        if (msg == null) return;

        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;

            string textToCopy = msg.Content?.DisplayCaptionOrText ?? msg.Content?.Text ?? string.Empty;

            string? filePath = msg.Content?.LocalFilePath ?? msg.Content?.EffectiveImagePath;
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                try
                {
                    var fileTask = Windows.Storage.StorageFile.GetFileFromPathAsync(filePath).AsTask();
                    fileTask.Wait(500);
                    if (fileTask.IsCompletedSuccessfully && fileTask.Result != null)
                    {
                        package.SetStorageItems(new[] { fileTask.Result });
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(textToCopy) && msg.Content != null)
            {
                if (msg.Content.IsImage) textToCopy = "Photo";
                else if (msg.Content.IsVideo) textToCopy = "Video";
                else if (msg.Content.IsAudio) textToCopy = "Audio";
                else if (msg.Content.IsDocument) textToCopy = msg.Content.DisplayName ?? "Document";
            }

            package.SetText(textToCopy);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"MessageCopy_Click error: {ex.Message}");
        }
    }

    private void ApplyDialogTheme(ContentDialog dialog)
    {
        bool inFlyout = FlyoutWindow.IsHostedInFlyout(this.XamlRoot);
        bool inFlyoutTaskbarAccent = inFlyout && FlyoutAcrylicBackdrop.IsTaskbarAccentColorEnabled();

        dialog.RequestedTheme = inFlyoutTaskbarAccent
            ? (FlyoutAcrylicBackdrop.IsTaskbarLightTheme() ? ElementTheme.Light : ElementTheme.Dark)
            : this.ActualTheme;

        // Apply active platform accent (or system accent fallback) to dialog's scoped resources
        var themeService = App.Current.Services.GetService<People.Core.Interfaces.IThemeService>();
        var platformId = ViewModel?.CurrentChat?.PlatformId ?? "WhatsApp";
        themeService?.ApplyAccentToResourceDictionary(dialog.Resources, platformId);

        if (inFlyoutTaskbarAccent)
        {
            FlyoutWindow.ApplySurfaceAccentToResources(dialog.Resources);
            if (FlyoutWindow.TryCreateTaskbarSurfaceBrush(out var tbAcrylic, out var tbBorder, 0.84))
            {
                dialog.Background = tbAcrylic!;
                dialog.BorderBrush = tbBorder!;
            }
        }
    }

    // The page that last asked to open a file answers if the type is blocked, so the main
    // window and the flyout don't both show the dialog.
    private static WeakReference<ConversationPage>? s_lastOpenRequester;
    private static bool s_blockedDialogOpen;
    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    /// <summary>
    /// The window this page is in: the taskbar flyout or the main window. Pickers, the camera and
    /// Share take it as their owner, so in the flyout they open over it and the flyout stays open
    /// (UX-CTRL-09 item 4; notices report 2026-12-15, section 6).
    /// </summary>
    private IntPtr OwnerWindowHandle()
    {
        if (FlyoutWindow.IsHostedInFlyout(XamlRoot) && FlyoutWindow.CurrentFlyoutWindow is { } flyout)
        {
            return WinRT.Interop.WindowNative.GetWindowHandle(flyout);
        }
        return App.Current.MainWindow != null
            ? WinRT.Interop.WindowNative.GetWindowHandle(App.Current.MainWindow)
            : IntPtr.Zero;
    }
    private void NoteOpenRequest() => s_lastOpenRequester = new WeakReference<ConversationPage>(this);

    private bool IsOpenRequester()
    {
        if (s_lastOpenRequester != null && s_lastOpenRequester.TryGetTarget(out var requester) && requester.IsLoaded)
        {
            return ReferenceEquals(requester, this);
        }
        return true; // Opened from a command (media viewer): any loaded page may answer, guarded below.
    }

    /// <summary>SEC-FILE-03: a received file that can run code is never opened; offer "Show in folder" only.</summary>
    private async void OnDangerousFileBlocked(object? sender, string filePath)
    {
        if (this.XamlRoot == null || !IsOpenRequester() || s_blockedDialogOpen) return;
        s_blockedDialogOpen = true;
        try
        {
            var fileName = People.Core.Helpers.ReceivedFilePolicy.GetDisplayName(Path.GetFileName(filePath));
            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = s_strings.Value.GetString("BlockedFileDialogTitle"),
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = fileName,
                            Style = Application.Current.Resources["BodyStrongTextBlockStyle"] as Style,
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true,
                        },
                        new TextBlock
                        {
                            Text = s_strings.Value.GetString("BlockedFileDialogBody"),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
                PrimaryButtonText = s_strings.Value.GetString("BlockedFileDialogShowInFolder"),
                CloseButtonText = s_strings.Value.GetString("BlockedFileDialogClose"),
                DefaultButton = ContentDialogButton.Close,
            };
            ApplyDialogTheme(dialog);

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.ShowFileInFolderAsync(filePath);
            }
        }
        catch (COMException)
        {
            // Another ContentDialog is already open on this window; the file stays unopened.
        }
        finally
        {
            s_blockedDialogOpen = false;
        }
    }

    /// <summary>
    /// A3, A4 (UI/UX audit 2026-12-15): Save as or Open failed right after the user asked, so a
    /// one-button dialog says what happened and what to do (UX-CTRL-08, UX-LOC-13).
    /// </summary>
    private async void OnFileActionFailed(object? sender, People.Core.Helpers.FileActionFailedEventArgs e)
    {
        if (this.XamlRoot == null || !IsOpenRequester() || s_blockedDialogOpen) return;
        s_blockedDialogOpen = true;
        try
        {
            var kind = s_strings.Value.GetString(People.Core.Helpers.MediaDownloadStrings.KindKey(e.Message?.Content?.Type ?? MessageContentType.Document));
            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = string.Format(s_strings.Value.GetString(People.Core.Helpers.FileFailureCauses.TitleKey(e.Action)), kind),
                Content = new TextBlock
                {
                    Text = s_strings.Value.GetString(People.Core.Helpers.FileFailureCauses.TextKey(e.Action, e.Cause)),
                    TextWrapping = TextWrapping.Wrap,
                },
                CloseButtonText = s_strings.Value.GetString("DialogClose"),
                DefaultButton = ContentDialogButton.Close,
            };
            ApplyDialogTheme(dialog);
            await dialog.ShowAsync();
        }
        catch (COMException)
        {
            // Another ContentDialog is already open on this window.
        }
        finally
        {
            s_blockedDialogOpen = false;
        }
    }

    private async void MessageDelete_Click(object sender, RoutedEventArgs e)
    {
        var msg = GetMessageFromSender(sender);
        if (msg == null || this.XamlRoot == null) return;

        // WhatsApp Delete Eligibility:
        // "Delete for everyone" is allowed for non-revoked outgoing messages within 60 hours (~2.5 days) that are not sending/failed.
        bool canDeleteForEveryone = !msg.IsRevoked &&
                                    msg.IsOutgoing &&
                                    msg.Status != MessageStatus.Sending &&
                                    msg.Status != MessageStatus.Failed &&
                                    (DateTimeOffset.UtcNow - msg.Timestamp).TotalHours <= 60.0;

        // B1 (Ashish, 2026-12-15): only the scope is asked, as in WhatsApp Web; no "Are you sure"
        // line. "Delete for everyone" preselected and Delete as the default button are his choice,
        // a recorded exception to UX-CTRL-04.
        RadioButtons? scopeRadioButtons = null;
        if (canDeleteForEveryone)
        {
            scopeRadioButtons = new RadioButtons
            {
                SelectedIndex = 0,
                Items =
                {
                    new RadioButton { Content = Helpers.AppStrings.Get("DeleteDialogForEveryone") },
                    new RadioButton { Content = Helpers.AppStrings.Get("DeleteDialogForMe") }
                }
            };
        }

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            Title = Helpers.AppStrings.Get("DeleteDialogTitle"),
            Content = scopeRadioButtons,
            PrimaryButtonText = Helpers.AppStrings.Get(canDeleteForEveryone ? "DeleteDialogDelete" : "DeleteDialogForMe"),
            CloseButtonText = Helpers.AppStrings.Get("DialogCancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        ApplyDialogTheme(dialog);

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            bool forEveryone = canDeleteForEveryone && scopeRadioButtons?.SelectedIndex == 0;
            await ViewModel.DeleteMessageAsync(msg, forEveryone: forEveryone);
        }
    }

    private async void MessageInfo_Click(object sender, RoutedEventArgs e)
    {
        var msg = GetMessageFromSender(sender);
        if (msg == null || this.XamlRoot == null) return;

        var dialog = new MessageInfoDialog(msg)
        {
            XamlRoot = this.XamlRoot
        };
        ApplyDialogTheme(dialog);

        await dialog.ShowAsync();
    }

    private async void MessageForward_Click(object sender, RoutedEventArgs e)
    {
        var msg = GetMessageFromSender(sender);
        if (msg == null || this.XamlRoot == null) return;

        var chatListVm = App.Current.Services.GetService<ChatListViewModel>();
        var targetChats = new List<Chat>();
        var seenChatIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Gather all active conversations
        if (chatListVm?.Chats != null)
        {
            foreach (var chat in chatListVm.Chats)
            {
                if (chat != null && !string.IsNullOrEmpty(chat.Id) && seenChatIds.Add(chat.Id))
                {
                    targetChats.Add(chat);
                }
            }
        }

        // 2. Also gather contacts without an active conversation
        if (chatListVm?.FilteredContacts != null)
        {
            foreach (var contact in chatListVm.FilteredContacts)
            {
                if (contact != null && !string.IsNullOrEmpty(contact.Id) && !seenChatIds.Contains(contact.Id))
                {
                    var chat = chatListVm.GetOrCreateChatForContact(contact);
                    if (chat != null && seenChatIds.Add(chat.Id))
                    {
                        targetChats.Add(chat);
                    }
                }
            }
        }

        if (targetChats.Count == 0)
        {
            var noChatsDialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Forward message",
                Content = "No conversations or contacts available to forward this message to.",
                CloseButtonText = "Close"
            };
            ApplyDialogTheme(noChatsDialog);
            await noChatsDialog.ShowAsync();
            return;
        }

        double dlgWidth = (ActualWidth > 0 && ActualWidth < 430) ? Math.Clamp(ActualWidth - 64, 240, 360) : 360;
        var dialog = new ForwardMessageDialog(targetChats, dlgWidth)
        {
            XamlRoot = this.XamlRoot
        };
        ApplyDialogTheme(dialog);

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && dialog.SelectedChat is Chat targetChat)
        {
            await ViewModel.ForwardMessageAsync(msg, targetChat);
        }
    }

    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow([In] IntPtr appWindow, [In] ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    private static readonly Guid _dtm_iid = new Guid(0xa5caee9b, 0x8708, 0x49d1, 0x8d, 0x36, 0x67, 0xd2, 0x5a, 0x8d, 0xa0, 0x0c);

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    private static Windows.ApplicationModel.DataTransfer.DataTransferManager? _dataTransferManager;
    private static IntPtr _lastDataTransferManagerHwnd = IntPtr.Zero;
    private static Message? _currentSharingMessage;

    private void EnsureDataTransferManager(IntPtr hWnd)
    {
        if (_dataTransferManager == null || _lastDataTransferManagerHwnd != hWnd)
        {
            var interop = Windows.ApplicationModel.DataTransfer.DataTransferManager.As<IDataTransferManagerInterop>();
            IntPtr result = interop.GetForWindow(hWnd, _dtm_iid);
            _dataTransferManager = WinRT.MarshalInterface<Windows.ApplicationModel.DataTransfer.DataTransferManager>.FromAbi(result);
            _lastDataTransferManagerHwnd = hWnd;
            _dataTransferManager.DataRequested += DataTransferManager_DataRequested;
        }
    }

    private async void DataTransferManager_DataRequested(Windows.ApplicationModel.DataTransfer.DataTransferManager sender, Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs args)
    {
        var deferral = args.Request.GetDeferral();
        try
        {
            var msg = _currentSharingMessage;
            if (msg == null)
            {
                args.Request.FailWithDisplayText("No content to share.");
                return;
            }

            string? filePath = msg.Content?.LocalFilePath ?? msg.Content?.EffectiveImagePath;
            string? text = msg.Content?.DisplayCaptionOrText;
            bool hasFile = !string.IsNullOrEmpty(filePath) && File.Exists(filePath);
            bool hasText = !string.IsNullOrWhiteSpace(text);

            if (!hasFile && !hasText)
            {
                args.Request.FailWithDisplayText("This media file is not downloaded yet. Please download it first to share.");
                return;
            }

            string title = !string.IsNullOrWhiteSpace(msg.Content?.DisplayName)
                ? msg.Content.DisplayName
                : (msg.Content?.IsImage == true ? "Photo" : (msg.Content?.IsVideo == true ? "Video" : (msg.Content?.IsDocument == true ? "Document" : "Shared message")));

            args.Request.Data.Properties.Title = title;
            args.Request.Data.Properties.Description = "Shared from People";

            if (hasFile)
            {
                try
                {
                    // Copy to user Temp directory so all external share targets have unrestricted read access across sandbox boundaries
                    string shareFilePath = filePath!;
                    try
                    {
                        var tempDir = Path.Combine(Path.GetTempPath(), "People", "Share");
                        Directory.CreateDirectory(tempDir);
                        var tempPath = Path.Combine(tempDir, Path.GetFileName(filePath!));
                        if (!File.Exists(tempPath) || new FileInfo(tempPath).Length != new FileInfo(filePath!).Length)
                        {
                            File.Copy(filePath!, tempPath, true);
                        }
                        shareFilePath = tempPath;
                    }
                    catch { }

                    var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(shareFilePath);
                    args.Request.Data.SetStorageItems(new[] { storageFile });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to load StorageFile for share: {ex.Message}");
                }
            }

            if (hasText && !string.IsNullOrWhiteSpace(text))
            {
                args.Request.Data.SetText(text);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DataRequested error: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void MessageShare_Click(object sender, RoutedEventArgs e)
    {
        var msg = GetMessageFromSender(sender);
        if (msg == null) return;

        // If the message contains media or document that is not downloaded, download it first!
        if (msg.Content != null && (msg.Content.IsImage || msg.Content.IsVideo || msg.Content.IsAudio || msg.Content.IsDocument))
        {
            var downloadedPath = await ViewModel.EnsureMediaDownloadedAsync(msg);
            if (string.IsNullOrEmpty(downloadedPath) || !File.Exists(downloadedPath))
            {
                // Download was not completed or failed; avoid showing empty share sheet
                return;
            }
        }

        IntPtr hWnd = OwnerWindowHandle();
        if (hWnd == IntPtr.Zero)
        {
            hWnd = GetActiveWindow();
        }
        if (hWnd == IntPtr.Zero) return;

        _currentSharingMessage = msg;
        EnsureDataTransferManager(hWnd);

        try
        {
            var interop = Windows.ApplicationModel.DataTransfer.DataTransferManager.As<IDataTransferManagerInterop>();
            interop.ShowShareUIForWindow(hWnd);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ShowShareUIForWindow failed: {ex.Message}");
        }
    }

    private void DownloadMedia_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Message msg)
        {
            _ = ViewModel.DownloadMediaAsync(msg);
        }
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Message msg)
        {
            ViewModel.CancelDownload(msg);
        }
    }

    private void CancelUpload_Click(object sender, RoutedEventArgs e)
    {
        if (GetMessageFromSender(sender) is Message msg)
        {
            ViewModel.CancelUploadCommand.Execute(msg);
        }
    }

    private void PlayAudio_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Message msg)
        {
            _ = ViewModel.PlayAudioAsync(msg);
        }
    }

    private void AudioWaveform_SeekRequested(object sender, double newValue)
    {
        if (sender is FrameworkElement fe && fe.DataContext is Message msg && msg.Content != null)
        {
            ViewModel.SeekAudio(msg.Content, newValue);
        }
    }

    /// <summary>
    /// UX-CHAT-33: checks an attached file against WhatsApp's size limits before anything is sent.
    /// Returns the type to send it as (the requested type, or a document if the user agreed), or
    /// <see langword="null"/> when the user cancelled or the file can't be sent at all.
    /// </summary>
    private async Task<MessageContentType?> ResolveAttachmentTypeAsync(string filePath, MessageContentType requested)
    {
        var (check, fileBytes, limitBytes) = await ViewModel.CheckAttachmentSizeAsync(filePath, requested);
        if (check == AttachmentSizeCheck.Fits) return requested;
        if (this.XamlRoot == null) return null;

        var strings = s_strings.Value;
        ContentDialog dialog;
        if (check == AttachmentSizeCheck.SendAsDocument)
        {
            var (titleKey, bodyKey) = requested switch
            {
                MessageContentType.Video => ("AttachmentVideoTooLargeTitle", "AttachmentSendAsDocumentPlayBody"),
                MessageContentType.Audio => ("AttachmentAudioTooLargeTitle", "AttachmentSendAsDocumentPlayBody"),
                _ => ("AttachmentPhotoTooLargeTitle", "AttachmentSendAsDocumentShowBody"),
            };
            dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = strings.GetString(titleKey),
                Content = new TextBlock
                {
                    Text = string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        strings.GetString(bodyKey),
                        MediaSizeLimits.FormatSize(limitBytes)),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = strings.GetString("AttachmentSendAsDocumentButton"),
                CloseButtonText = strings.GetString("AttachmentCancelButton"),
                DefaultButton = ContentDialogButton.Primary,
            };
        }
        else
        {
            dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = strings.GetString("AttachmentFileTooLargeTitle"),
                Content = new TextBlock
                {
                    Text = string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        strings.GetString("AttachmentFileTooLargeBody"),
                        MediaSizeLimits.FormatSize(limitBytes),
                        MediaSizeLimits.FormatSize(fileBytes)),
                    TextWrapping = TextWrapping.Wrap,
                },
                CloseButtonText = strings.GetString("AttachmentOkButton"),
                DefaultButton = ContentDialogButton.Close,
            };
        }
        ApplyDialogTheme(dialog);

        try
        {
            var result = await dialog.ShowAsync();
            return check == AttachmentSizeCheck.SendAsDocument && result == ContentDialogResult.Primary
                ? MessageContentType.Document
                : null;
        }
        catch (COMException)
        {
            // Another ContentDialog is already open on this window; nothing is sent.
            return null;
        }
    }

    /// <summary>Sends a picked photo, video or audio file as itself, or as a document if it's over its limit and the user agrees.</summary>
    private async Task SendAttachmentAsync(string filePath, MessageContentType requested)
    {
        var sendAs = await ResolveAttachmentTypeAsync(filePath, requested);
        switch (sendAs)
        {
            case null:
                return;
            case MessageContentType.Document:
                await ViewModel.SendDocumentFileAsync(filePath);
                break;
            case MessageContentType.Audio:
                await ViewModel.SendAudioFileAsync(filePath);
                break;
            default:
                await ViewModel.SendMediaFileAsync(filePath);
                break;
        }
    }

    private async void AttachDocument_Click(object sender, RoutedEventArgs e)
    {
        AttachFlyout?.Hide();
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.ViewMode = Windows.Storage.Pickers.PickerViewMode.List;
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add("*");

            var hwnd = OwnerWindowHandle();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null && await ResolveAttachmentTypeAsync(file.Path, MessageContentType.Document) != null)
            {
                await ViewModel.SendDocumentFileAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AttachDocument_Click failed: {ex.Message}");
        }
    }

    private async void AttachMedia_Click(object sender, RoutedEventArgs e)
    {
        AttachFlyout?.Hide();
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail;
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary;
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".gif");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".mp4");
            picker.FileTypeFilter.Add(".mov");
            picker.FileTypeFilter.Add(".mkv");

            var hwnd = OwnerWindowHandle();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                await SendAttachmentAsync(file.Path, ConversationViewModel.MediaTypeForFile(file.Path));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AttachMedia_Click failed: {ex.Message}");
        }
    }

    private async void AttachCamera_Click(object sender, RoutedEventArgs e)
    {
        AttachFlyout?.Hide();
        try
        {
            var captureUI = new Windows.Media.Capture.CameraCaptureUI();
            captureUI.PhotoSettings.Format = Windows.Media.Capture.CameraCaptureUIPhotoFormat.Jpeg;
            var hwnd = OwnerWindowHandle();
            WinRT.Interop.InitializeWithWindow.Initialize(captureUI, hwnd);

            var file = await captureUI.CaptureFileAsync(Windows.Media.Capture.CameraCaptureUIMode.PhotoOrVideo);
            if (file != null)
            {
                await SendAttachmentAsync(file.Path, ConversationViewModel.MediaTypeForFile(file.Path));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AttachCamera_Click failed: {ex.Message}");
        }
    }

    private async void AttachAudio_Click(object sender, RoutedEventArgs e)
    {
        AttachFlyout?.Hide();
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.ViewMode = Windows.Storage.Pickers.PickerViewMode.List;
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary;
            picker.FileTypeFilter.Add(".mp3");
            picker.FileTypeFilter.Add(".m4a");
            picker.FileTypeFilter.Add(".wav");
            picker.FileTypeFilter.Add(".ogg");
            picker.FileTypeFilter.Add(".opus");
            picker.FileTypeFilter.Add(".flac");

            var hwnd = OwnerWindowHandle();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                await SendAttachmentAsync(file.Path, MessageContentType.Audio);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AttachAudio_Click failed: {ex.Message}");
        }
    }

    private void AttachWhiteBoard_Click(object sender, RoutedEventArgs e)
    {
        AttachFlyout?.Hide();
        if (WhiteBoardOverlay == null) FindName(nameof(WhiteBoardOverlay));
        WhiteBoard?.Reset();
        if (WhiteBoardOverlay != null)
        {
            WhiteBoardOverlay.Visibility = Visibility.Visible;
        }
    }

    private void WhiteBoard_CancelClicked(object sender, EventArgs e)
    {
        WhiteBoardOverlay.Visibility = Visibility.Collapsed;
    }

    private async void WhiteBoard_SendImageClicked(object sender, (string ImagePath, string? Caption) result)
    {
        WhiteBoardOverlay.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrEmpty(result.ImagePath) && File.Exists(result.ImagePath))
        {
            await ViewModel.SendMediaFileAsync(result.ImagePath, result.Caption);
        }
    }

    private void ReactionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && GetMessageFromSender(fe) is Message targetMsg)
        {
            _activeReactionMessage = targetMsg;
            _activeReactionButton = fe;
            GetOrCreateQuickReactionFlyout().ShowAt(fe);
        }
    }

    private void ReactionPill_Click(object sender, RoutedEventArgs e)
    {
        Message? targetMsg = sender is People.Controls.ReactionPillControl pill
            ? pill.Message
            : GetMessageFromSender(sender);

        if (targetMsg != null && targetMsg.HasReactions && sender is FrameworkElement anchor)
        {
            var detailsFlyout = GetOrCreateReactionDetailsFlyout();
            SyncPopupControlTheming(_reactionDetailsControl);
            _reactionDetailsControl?.SetMessage(targetMsg);
            detailsFlyout.ShowAt(anchor);
        }
    }

    private void SyncPopupControlTheming(FrameworkElement? popupControl)
    {
        if (popupControl == null) return;
        if (!FlyoutWindow.IsHostedInFlyout(this.XamlRoot)) return;

        FlyoutWindow.ApplySurfaceAccentToResources(popupControl.Resources);
        bool hasTaskbarAccent = FlyoutWindow.TryCreateTaskbarSurfaceBrush(out var bgBrush, out var borderBrush, 0.86);
        popupControl.RequestedTheme = hasTaskbarAccent
            ? (FlyoutAcrylicBackdrop.IsTaskbarLightTheme() ? ElementTheme.Light : ElementTheme.Dark)
            : this.ActualTheme;

        switch (popupControl)
        {
            case People.Controls.QuickReactionPicker quick:
                quick.ApplySurfaceBrushes(hasTaskbarAccent ? bgBrush : null, hasTaskbarAccent ? borderBrush : null);
                break;
            case People.Controls.EmojiReactionPicker emoji:
                emoji.ApplySurfaceBrushes(hasTaskbarAccent ? bgBrush : null, hasTaskbarAccent ? borderBrush : null);
                break;
            case People.Controls.ReactionDetailsControl details:
                details.ApplySurfaceBrushes(hasTaskbarAccent ? bgBrush : null, hasTaskbarAccent ? borderBrush : null);
                break;
        }
    }

    private Flyout GetOrCreateQuickReactionFlyout()
    {
        if (_quickReactionFlyout == null)
        {
            _quickReactionPicker = new People.Controls.QuickReactionPicker();
            _quickReactionPicker.EmojiSelected += (s, emoji) =>
            {
                _quickReactionFlyout?.Hide();
                if (_activeReactionMessage != null)
                {
                    _ = ViewModel.ReactToMessageAsync(_activeReactionMessage, emoji);
                }
            };
            _quickReactionPicker.ExpandRequested += (s, e) =>
            {
                _quickReactionFlyout?.Hide();
                var fullFlyout = GetOrCreateFullEmojiPickerFlyout();
                SyncPopupControlTheming(_fullEmojiPicker);
                _fullEmojiPicker?.Reset();
                if (_activeReactionButton != null)
                {
                    fullFlyout.ShowAt(_activeReactionButton);
                }
            };

            var quickFlyoutStyle = new Style(typeof(FlyoutPresenter));
            quickFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(0)));
            quickFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(22)));
            quickFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            quickFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, new Thickness(0)));

            _quickReactionFlyout = new Flyout
            {
                Content = _quickReactionPicker,
                Placement = FlyoutPlacementMode.Top,
                FlyoutPresenterStyle = quickFlyoutStyle
            };
        }
        SyncPopupControlTheming(_quickReactionPicker);
        return _quickReactionFlyout;
    }

    private Flyout GetOrCreateFullEmojiPickerFlyout()
    {
        if (_fullEmojiPickerFlyout == null)
        {
            _fullEmojiPicker = new People.Controls.EmojiReactionPicker();
            _fullEmojiPicker.EmojiSelected += (s, emoji) =>
            {
                _fullEmojiPickerFlyout?.Hide();
                if (_activeReactionMessage != null)
                {
                    _ = ViewModel.ReactToMessageAsync(_activeReactionMessage, emoji);
                }
            };
            _fullEmojiPicker.BackRequested += (s, e) =>
            {
                _fullEmojiPickerFlyout?.Hide();
                if (_activeReactionButton != null)
                {
                    GetOrCreateQuickReactionFlyout().ShowAt(_activeReactionButton);
                }
            };

            var fullFlyoutStyle = new Style(typeof(FlyoutPresenter));
            fullFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(0)));
            fullFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8)));
            fullFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            fullFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, new Thickness(0)));

            _fullEmojiPickerFlyout = new Flyout
            {
                Content = _fullEmojiPicker,
                Placement = FlyoutPlacementMode.Top,
                FlyoutPresenterStyle = fullFlyoutStyle
            };
        }
        SyncPopupControlTheming(_fullEmojiPicker);
        return _fullEmojiPickerFlyout;
    }

    private Flyout GetOrCreateReactionDetailsFlyout()
    {
        if (_reactionDetailsFlyout == null)
        {
            _reactionDetailsControl = new People.Controls.ReactionDetailsControl();
            _reactionDetailsControl.ReactionClicked += (s, reaction) =>
            {
                if (reaction.IsFromMe && _reactionDetailsControl.CurrentMessage is Message msg)
                {
                    _reactionDetailsFlyout?.Hide();
                    _ = ViewModel.ReactToMessageAsync(msg, reaction.Emoji);
                }
            };

            var detailsFlyoutStyle = new Style(typeof(FlyoutPresenter));
            detailsFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(0)));
            detailsFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8)));
            detailsFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            detailsFlyoutStyle.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, new Thickness(0)));

            _reactionDetailsFlyout = new Flyout
            {
                Content = _reactionDetailsControl,
                Placement = FlyoutPlacementMode.Top,
                FlyoutPresenterStyle = detailsFlyoutStyle
            };
        }
        SyncPopupControlTheming(_reactionDetailsControl);
        return _reactionDetailsFlyout;
    }

    public void ApplyFlyoutTheming(Microsoft.UI.Xaml.ResourceDictionary? dict = null)
    {
        bool isFlyout = (dict != null && ReferenceEquals(dict, FlyoutWindow.CurrentFlyoutResources))
            || (this.XamlRoot != null &&
                FlyoutWindow.CurrentFlyoutWindow != null &&
                this.XamlRoot == FlyoutWindow.CurrentFlyoutWindow.Content?.XamlRoot);
        if (isFlyout)
        {
            var transparentBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            this.Background = transparentBrush;
            FlyoutWindow.ApplySurfaceAccentToResources(this.Resources);
            if (ConversationHeaderBorder != null)
            {
                if (FlyoutWindow.TryCreateTaskbarSurfaceBrush(out var headerAcrylic, out _, 0.68))
                {
                    ConversationHeaderBorder.Background = headerAcrylic!;
                }
                else
                {
                    ConversationHeaderBorder.ClearValue(Border.BackgroundProperty);
                }
            }
            if (WhiteBoard != null)
            {
                FlyoutWindow.ApplySurfaceAccentToResources(WhiteBoard.Resources);
            }
            if (WhiteBoardOverlay != null)
            {
                if (FlyoutWindow.TryCreateTaskbarSurfaceBrush(out var wbBrush, out _, 0.72))
                {
                    WhiteBoardOverlay.Background = wbBrush!;
                }
                else if (Resources.TryGetValue("WhiteBoardBackdropAcrylicBrush", out var defaultWb) && defaultWb is Brush defaultBrush)
                {
                    WhiteBoardOverlay.Background = defaultBrush;
                }
            }
            SyncPopupControlTheming(_quickReactionPicker);
            SyncPopupControlTheming(_fullEmojiPicker);
            SyncPopupControlTheming(_reactionDetailsControl);
        }

        var targetDict = dict ?? FlyoutWindow.CurrentFlyoutResources;
        if (targetDict == null) return;

        foreach (var key in Resources.Keys)
        {
            if (Resources[key] is Converters.IScopedResourceConverter conv)
            {
                conv.ScopedResources = targetDict;
            }
        }

        if (targetDict.TryGetValue("TextControlBorderBrushFocused", out var focusBrush) && focusBrush is Microsoft.UI.Xaml.Media.Brush b)
        {
            Resources["TextControlBorderBrushFocused"] = b;
            Resources["TextControlBorderThemeThicknessFocused"] = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 2);
            if (MessageInputBox != null)
            {
                MessageInputBox.Resources["TextControlBorderBrushFocused"] = b;
                MessageInputBox.Resources["TextControlBorderThemeThicknessFocused"] = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 2);
            }
        }
    }
}
