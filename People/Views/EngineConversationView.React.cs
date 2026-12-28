using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.Controls;
using People.ViewModels.Engine;
using Windows.Foundation;

namespace People.Views;

/// <summary>
/// Reactions, the view's part (plan-09 D2b, Ashish's choice B): a React button beside the bubble of the
/// message under the pointer, or with keyboard focus that came from the keyboard (UX-KBD-10), never on
/// two messages at once, and "React" in the menu. Both open the same picker, its own control apart from
/// where it opens (<see cref="QuickReactionPicker"/>, six emoji and "+" for <see cref="EmojiReactionPicker"/>).
/// Both pickers open next to the message inside the messages' area, placed here, and not at the button
/// (D2b test: the full picker closed at once when the button went, and showed over the chat list from
/// the menu). The user's own reaction again takes it away (the view model's).
/// </summary>
public sealed partial class EngineConversationView
{
    /// <summary>The gap between a picker and the message, and its least room from the area's edges.</summary>
    private const double PickerGap = 4;
    private const double PickerInset = 8;

    private Flyout? _quickFlyout;
    private Flyout? _allFlyout;
    private QuickReactionPicker? _quickPicker;
    private EmojiReactionPicker? _allPicker;
    /// <summary>Where the full panel's emoji pictures are drawn, off screen (EmojiImages).</summary>
    private Canvas? _emojiHost;
    /// <summary>The message the picker reacts to, and its bubble's place in the list when it opened.</summary>
    private MessageItemViewModel? _reactTo;
    private Rect _reactAt;
    // The full panel's open, by stage, for the log (PerfProbe.EmojiPanelShown; d8 retest: about 3 s).
    private long _panelAsked;
    private long _panelMadeMs;
    private long _panelOpening;
    private long _panelOpened;
    /// <summary>Read by the UI-thread watch from a pool thread while the panel is open.</summary>
    private volatile bool _panelOpen;
    /// <summary>"+" was clicked: the full picker opens once the quick one has closed.</summary>
    private bool _expanding;
    /// <summary>The one message that shows its React button.</summary>
    private MessageItemViewModel? _reactShown;
    /// <summary>The row under the pointer.</summary>
    private ListViewItem? _pointerOn;
    /// <summary>The containers that follow the pointer and focus for the React button.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListViewItem, object> _watched = new();

    /// <summary>Called as a container gets its message (ContainerContentChanging).</summary>
    private void WatchForReact(ListViewItem container, MessageItemViewModel? recycled)
    {
        if (recycled is not null) HideReact(recycled);
        if (_watched.TryGetValue(container, out _)) return;
        _watched.Add(container, new object());
        container.PointerEntered += (_, _) =>
        {
            _pointerOn = container;
            ShowReact(container, true);
        };
        container.PointerExited += (_, _) => PointerLeft(container);
        container.PointerCanceled += (_, _) => PointerLeft(container);
        // A click in the row's empty part focuses it too, but by pointer: only keyboard focus keeps the button.
        container.GotFocus += (_, _) => ShowReact(container, HasKeyboardFocus(container) || ReferenceEquals(_pointerOn, container));
        container.LostFocus += (_, _) => ShowReact(container, HasKeyboardFocus(container) || ReferenceEquals(_pointerOn, container));
    }

    private void PointerLeft(ListViewItem container)
    {
        if (ReferenceEquals(_pointerOn, container)) _pointerOn = null;
        ShowReact(container, HasKeyboardFocus(container));
    }

    private void ShowReact(ListViewItem container, bool show)
    {
        if (container.Content is not MessageItemViewModel item) return;
        // Not while a picker is open from it: the message keeps its button while the user picks.
        if (!show && ReferenceEquals(_reactTo, item) && PickerOpen()) return;
        show = show && ViewModel.CanReactTo(item);
        if (show && !ReferenceEquals(_reactShown, item) && _reactShown is { } other && !(ReferenceEquals(_reactTo, other) && PickerOpen()))
        {
            other.ShowsReactButton = false;
        }
        item.ShowsReactButton = show;
        if (show) _reactShown = item;
        else if (ReferenceEquals(_reactShown, item)) _reactShown = null;
    }

    internal void HideReact(MessageItemViewModel item)
    {
        item.ShowsReactButton = false;
        if (ReferenceEquals(_reactShown, item)) _reactShown = null;
    }

    private bool PickerOpen() => _quickFlyout?.IsOpen == true || _allFlyout?.IsOpen == true || _expanding;

    /// <summary>Focus inside the container that came by keyboard (Tab, arrows), not by a click.</summary>
    private bool HasKeyboardFocus(DependencyObject container)
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not UIElement focused) return false;
        if (focused.FocusState != FocusState.Keyboard) return false;
        for (DependencyObject? at = focused; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, container)) return true;
        }
        return false;
    }

    /// <summary>The React button beside a bubble.</summary>
    internal void React_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MessageItemViewModel item) OpenReactions(item);
    }

    /// <summary>"React" in the message's menu: the same picker, at the same place.</summary>
    private void MenuReact_Click(object sender, RoutedEventArgs e)
    {
        if (TakeMenuItem() is { } item) OpenReactions(item);
    }

    private void OpenReactions(MessageItemViewModel item)
    {
        if (!ViewModel.CanReactTo(item) || BubbleRect(item) is not { } at) return;
        _reactTo = item;
        _reactAt = at;
        ShowPicker(QuickFlyout(), _quickPicker!, item.IsMine);
        // The full panel's pictures load meanwhile (about 0.1 s, off the UI thread), if they were made.
        PrepareEmojiPictures(make: false);
    }

    /// <summary>
    /// Loads the full panel's emoji pictures, or makes them (after the panel was used without them: a
    /// one-time cost of about 30 s in the background, the emoji drawn two at a time between frames).
    /// </summary>
    private void PrepareEmojiPictures(bool make)
    {
        if (_emojiHost is null)
        {
            if (Content is not Panel root) return;
            _emojiHost = new Canvas { IsHitTestVisible = false };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_emojiHost, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            root.Children.Add(_emojiHost);
        }
        var theme = _allPicker?.ActualTheme ?? ActualTheme;
        _ = EmojiImages.PrepareAsync(_emojiHost, theme, make);
    }

    /// <summary>
    /// The bubble's place in the list: its template's root, which is the bubble with its sender column
    /// and its React button's room. Null when its container isn't made.
    /// </summary>
    private Rect? BubbleRect(MessageItemViewModel item)
    {
        // A tile of an album is in its album's bubble (UX-CHAT-44).
        if (MessagesList.ContainerFromItem(ViewModel.ShownItemOf(item) ?? item) is not ListViewItem { ContentTemplateRoot: FrameworkElement bubble }) return null;
        return bubble.TransformToVisual(MessagesList).TransformBounds(new Rect(0, 0, bubble.ActualWidth, bubble.ActualHeight));
    }

    /// <summary>
    /// Opens a picker next to the bubble, in the messages' area: above it where there is room, else
    /// below, else over it; level with its outer edge (the right one for the user's own messages).
    /// The list is the target, which stays while the bubble's button comes and goes.
    /// </summary>
    private void ShowPicker(Flyout flyout, FrameworkElement picker, bool mine)
    {
        var size = PickerSize(picker);
        var area = new Rect(PickerInset, PickerInset,
            System.Math.Max(0, MessagesList.ActualWidth - 2 * PickerInset), System.Math.Max(0, MessagesList.ActualHeight - 2 * PickerInset));
        var at = _reactAt;
        double y;
        if (at.Top - PickerGap - size.Height >= area.Top) y = at.Top - PickerGap - size.Height;
        else if (at.Bottom + PickerGap + size.Height <= area.Bottom) y = at.Bottom + PickerGap;
        else y = System.Math.Max(area.Top, area.Bottom - size.Height);
        var x = mine ? at.Right - size.Width : at.Left;
        x = System.Math.Clamp(x, area.Left, System.Math.Max(area.Left, area.Right - size.Width));
        flyout.ShowAt(MessagesList, new FlyoutShowOptions
        {
            Position = new Point(x, y),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard,
        });
    }

    /// <summary>
    /// The picker's size as it will show. The full panel's is fixed: measuring it by hand while it was
    /// closed crashed People (D2b test: "Element is already the child of another element" from Measure,
    /// as "+" opened it a second time). The quick row is light and measures itself.
    /// </summary>
    private static Size PickerSize(FrameworkElement picker)
    {
        if (picker is EmojiReactionPicker) return EmojiReactionPicker.Size;
        picker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = picker.DesiredSize;
        // Not measured yet (its template isn't applied before the first show): its known size.
        if (size.Width < 1 || size.Height < 1) size = new Size(300, 44);
        return size;
    }

    private void React(string emoji)
    {
        var item = _reactTo;
        _reactTo = null;
        if (item is not null) _ = ViewModel.ReactAsync(item, emoji);
    }

    private Flyout QuickFlyout()
    {
        if (_quickFlyout is null)
        {
            _quickPicker = new QuickReactionPicker();
            _quickPicker.EmojiSelected += (_, emoji) =>
            {
                _quickFlyout?.Hide();
                React(emoji);
            };
            // "+": the full picker opens at the same place once this one has closed, so the two
            // light-dismiss layers never meet (D2b test: it showed for a moment and closed).
            _quickPicker.ExpandRequested += (_, _) =>
            {
                _panelAsked = People.Core.Diagnostics.PerfLog.Now;
                _expanding = true;
                _quickFlyout?.Hide();
            };
            _quickFlyout = new Flyout { Content = _quickPicker, FlyoutPresenterStyle = PickerStyle(22) };
            _quickFlyout.Closed += (_, _) => QuickClosed();
        }
        ThemePicker(_quickPicker!);
        return _quickFlyout;
    }

    private void QuickClosed()
    {
        if (_expanding)
        {
            _expanding = false;
            if (_reactTo is { } item)
            {
                ShowPicker(AllFlyout(), _allPicker!, item.IsMine);
                return;
            }
        }
        PickerClosed();
    }

    /// <summary>
    /// The full panel's first frame: its open goes to the log by stage, and the UI thread is watched
    /// while it stays open, so a stall while scrolling shows too (PerfProbe, UX-CHAT-109).
    /// </summary>
    private void PanelFirstFrame(object? sender, object e)
    {
        CompositionTarget.Rendering -= PanelFirstFrame;
        if (_allPicker is not { } picker) return;
        var now = People.Core.Diagnostics.PerfLog.Now;
        var asked = _panelAsked != 0 ? _panelAsked : _panelOpening;
        var open = People.Core.Diagnostics.PerfProbe.EmojiPanelShown(_panelMadeMs, _panelOpening - asked, picker.DataWaitedMs,
            _panelOpened - asked, now - asked, picker.ShowsPictures ? "pictures" : "text", EmojiImages.LastResult);
        _panelAsked = 0;
        _panelMadeMs = 0;
        var queue = DispatcherQueue;
        People.Core.Diagnostics.PerfProbe.WatchUiThreadWhileEmojiPanelOpen(open, () => _panelOpen, action => queue.TryEnqueue(() => action()));
    }

    /// <summary>A picker closed: the button beside the bubble goes unless the pointer or keyboard focus is still there.</summary>
    private void PickerClosed()
    {
        // After a pick the message is no longer _reactTo, but it may still show its button.
        if ((_reactTo ?? _reactShown) is not { } item || MessagesList.ContainerFromItem(ViewModel.ShownItemOf(item) ?? item) is not ListViewItem container) return;
        ShowReact(container, HasKeyboardFocus(container) || ReferenceEquals(_pointerOn, container));
    }

    private Flyout AllFlyout()
    {
        if (_allFlyout is null)
        {
            var making = People.Core.Diagnostics.PerfLog.Now;
            var picker = new EmojiReactionPicker();
            _panelMadeMs = People.Core.Diagnostics.PerfLog.Now - making;
            _allPicker = picker;
            _allPicker.EmojiSelected += (_, emoji) =>
            {
                _allFlyout?.Hide();
                React(emoji);
            };
            _allPicker.BackRequested += (_, _) =>
            {
                var item = _reactTo;
                _allFlyout?.Hide();
                if (item is not null)
                {
                    _reactTo = item;
                    ShowPicker(QuickFlyout(), _quickPicker!, item.IsMine);
                }
            };
            _allFlyout = new Flyout { Content = _allPicker, FlyoutPresenterStyle = PickerStyle(8) };
            // Every open, the first one too: the panel fills itself as it opens (joined-build test: the
            // first open after a start showed an empty panel, as it was reset only when it already existed).
            _allFlyout.Opening += (_, _) =>
            {
                _panelOpening = People.Core.Diagnostics.PerfLog.Now;
                picker.Reset();
            };
            _allFlyout.Opened += (_, _) =>
            {
                _panelOpened = People.Core.Diagnostics.PerfLog.Now;
                picker.Opened();
                _panelOpen = true;
                CompositionTarget.Rendering += PanelFirstFrame;
            };
            _allFlyout.Closed += (_, _) =>
            {
                _panelOpen = false;
                CompositionTarget.Rendering -= PanelFirstFrame;
                PickerClosed();
                // Shown without pictures: they are made now, for the next opens and starts.
                if (!picker.ShowsPictures) PrepareEmojiPictures(make: true);
            };
        }
        ThemePicker(_allPicker!);
        return _allFlyout;
    }

    /// <summary>The pickers take the taskbar flyout's surface there, as the chat page's do (UX-CTRL-09); else the view's theme.</summary>
    private void ThemePicker(FrameworkElement picker)
    {
        var hosted = FlyoutWindow.IsHostedInFlyout(XamlRoot);
        if (hosted) FlyoutWindow.ApplySurfaceAccentToResources(picker.Resources);
        Brush? fill = null, stroke = null;
        var taskbar = false;
        if (hosted && FlyoutWindow.TryCreateTaskbarSurfaceBrush(out var background, out var border, 0.86))
        {
            (taskbar, fill, stroke) = (true, background, border);
        }
        picker.RequestedTheme = taskbar ? (FlyoutAcrylicBackdrop.IsTaskbarLightTheme() ? ElementTheme.Light : ElementTheme.Dark) : ActualTheme;
        // Null brushes give the picker back its own flyout surface (its PickerSurfaceStyle).
        switch (picker)
        {
            case QuickReactionPicker quick:
                quick.ApplySurfaceBrushes(fill, stroke);
                break;
            case EmojiReactionPicker all:
                all.ApplySurfaceBrushes(fill, stroke);
                break;
        }
    }

    /// <summary>The pickers draw their own surface: the flyout's is clear, as in the chat page.</summary>
    private static Style PickerStyle(double corner)
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(corner)));
        style.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        style.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, new Thickness(0)));
        return style;
    }
}
