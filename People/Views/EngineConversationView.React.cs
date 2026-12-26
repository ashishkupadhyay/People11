using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.Controls;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// Reactions, the view's part (plan-09 D2b, Ashish's choice B): a React button beside the bubble while
/// the pointer or keyboard focus is on its message (UX-KBD-10), and "React" in the menu. Both open the
/// same picker, its own control apart from where it opens (<see cref="QuickReactionPicker"/>, six
/// emoji and "+" for <see cref="EmojiReactionPicker"/>), so that the other placement would be a small
/// change. The user's own reaction again takes it away (the view model's).
/// </summary>
public sealed partial class EngineConversationView
{
    private Flyout? _quickFlyout;
    private Flyout? _allFlyout;
    private QuickReactionPicker? _quickPicker;
    private EmojiReactionPicker? _allPicker;
    /// <summary>The message the picker reacts to, and what it opened at.</summary>
    private MessageItemViewModel? _reactTo;
    private FrameworkElement? _reactAt;
    /// <summary>The containers that follow the pointer and focus for the React button.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListViewItem, object> _watched = new();

    /// <summary>Called as a container gets its message (ContainerContentChanging).</summary>
    private void WatchForReact(ListViewItem container, MessageItemViewModel? recycled)
    {
        if (recycled is not null) recycled.ShowsReactButton = false;
        if (_watched.TryGetValue(container, out _)) return;
        _watched.Add(container, new object());
        container.PointerEntered += (_, _) => ShowReact(container, true);
        container.PointerExited += (_, _) => ShowReact(container, IsFocusWithin(container));
        container.PointerCanceled += (_, _) => ShowReact(container, IsFocusWithin(container));
        container.GotFocus += (_, _) => ShowReact(container, true);
        container.LostFocus += (_, _) => ShowReact(container, IsFocusWithin(container));
    }

    private void ShowReact(ListViewItem container, bool show)
    {
        if (container.Content is not MessageItemViewModel item) return;
        // Not while its picker is open from it: the button is what the picker points at.
        if (!show && ReferenceEquals(_reactTo, item) && _quickFlyout?.IsOpen == true) return;
        item.ShowsReactButton = show && ViewModel.CanReactTo(item);
    }

    private bool IsFocusWithin(DependencyObject container)
    {
        if (XamlRoot is null) return false;
        for (var at = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, container)) return true;
        }
        return false;
    }

    /// <summary>The React button beside a bubble.</summary>
    internal void React_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MessageItemViewModel item && sender is FrameworkElement button) OpenReactions(item, button);
    }

    /// <summary>"React" in the message's menu: the picker opens at the bubble.</summary>
    private void MenuReact_Click(object sender, RoutedEventArgs e)
    {
        var item = TakeMenuItem();
        if (item is not null && MessagesList.ContainerFromItem(item) is ListViewItem container) OpenReactions(item, container);
    }

    private void OpenReactions(MessageItemViewModel item, FrameworkElement at)
    {
        if (!ViewModel.CanReactTo(item)) return;
        _reactTo = item;
        _reactAt = at;
        QuickFlyout().ShowAt(at, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top, ShowMode = FlyoutShowMode.Standard });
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
            _quickPicker.ExpandRequested += (_, _) =>
            {
                var item = _reactTo;
                _quickFlyout?.Hide();
                _reactTo = item;
                _allPicker?.Reset();
                if (_reactAt is { } at) AllFlyout().ShowAt(at, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
            };
            _quickFlyout = new Flyout { Content = _quickPicker, FlyoutPresenterStyle = PickerStyle(22) };
            _quickFlyout.Closed += (_, _) => QuickClosed();
        }
        ThemePicker(_quickPicker!);
        return _quickFlyout;
    }

    /// <summary>The picker closed: the button beside the bubble goes unless the pointer or focus is still there.</summary>
    private void QuickClosed()
    {
        if (_reactAt is not { } at) return;
        for (DependencyObject? up = at; up is not null; up = VisualTreeHelper.GetParent(up))
        {
            if (up is ListViewItem container)
            {
                ShowReact(container, IsFocusWithin(container));
                return;
            }
        }
    }

    private Flyout AllFlyout()
    {
        if (_allFlyout is null)
        {
            _allPicker = new EmojiReactionPicker();
            _allPicker.EmojiSelected += (_, emoji) =>
            {
                _allFlyout?.Hide();
                React(emoji);
            };
            _allPicker.BackRequested += (_, _) =>
            {
                var item = _reactTo;
                _allFlyout?.Hide();
                if (item is not null && _reactAt is { } at) OpenReactions(item, at);
            };
            _allFlyout = new Flyout { Content = _allPicker, FlyoutPresenterStyle = PickerStyle(8) };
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
