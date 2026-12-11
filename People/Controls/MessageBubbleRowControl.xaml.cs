using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace People.Controls;

public sealed partial class MessageBubbleRowControl : UserControl
{
    private static WeakReference<MessageBubbleRowControl>? s_activeHoveredRow;

    // The React button has focus. It shows then too, not only on hover: a keyboard user would
    // otherwise land on a button they can't see (UX-KBD-01, UX-A11Y-11; 2b retest 2, 2026-12-12).
    private bool _reactionFocused;

    public static readonly DependencyProperty IsOutgoingProperty =
        DependencyProperty.Register(
            nameof(IsOutgoing),
            typeof(bool),
            typeof(MessageBubbleRowControl),
            new PropertyMetadata(false));

    public static readonly DependencyProperty MaxBubbleWidthProperty =
        DependencyProperty.Register(
            nameof(MaxBubbleWidth),
            typeof(double),
            typeof(MessageBubbleRowControl),
            new PropertyMetadata(420.0));

    public static readonly DependencyProperty BubbleContentProperty =
        DependencyProperty.Register(
            nameof(BubbleContent),
            typeof(object),
            typeof(MessageBubbleRowControl),
            new PropertyMetadata(null));

    public static readonly DependencyProperty ReactionPillContentProperty =
        DependencyProperty.Register(
            nameof(ReactionPillContent),
            typeof(object),
            typeof(MessageBubbleRowControl),
            new PropertyMetadata(null));

    public event RoutedEventHandler? ReactionRequested;

    public bool IsOutgoing
    {
        get => (bool)GetValue(IsOutgoingProperty);
        set => SetValue(IsOutgoingProperty, value);
    }

    public double MaxBubbleWidth
    {
        get => (double)GetValue(MaxBubbleWidthProperty);
        set => SetValue(MaxBubbleWidthProperty, value);
    }

    public object? BubbleContent
    {
        get => GetValue(BubbleContentProperty);
        set => SetValue(BubbleContentProperty, value);
    }

    public object? ReactionPillContent
    {
        get => GetValue(ReactionPillContentProperty);
        set => SetValue(ReactionPillContentProperty, value);
    }

    public MessageBubbleRowControl()
    {
        InitializeComponent();
    }

    public static void ClearActiveHover()
    {
        if (s_activeHoveredRow != null && s_activeHoveredRow.TryGetTarget(out var active))
        {
            active.SetReactionHoverVisible(false);
        }
        s_activeHoveredRow = null;
    }

    private void Row_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (s_activeHoveredRow != null &&
            s_activeHoveredRow.TryGetTarget(out var previous) &&
            !ReferenceEquals(previous, this))
        {
            previous.SetReactionHoverVisible(false);
        }

        s_activeHoveredRow = new WeakReference<MessageBubbleRowControl>(this);
        SetReactionHoverVisible(true);
    }

    private void Row_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        ClearIfActive();
        SetReactionHoverVisible(false);
    }

    private void Row_Unloaded(object sender, RoutedEventArgs e)
    {
        ClearIfActive();
        SetReactionHoverVisible(false);
    }

    private void Row_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        ClearIfActive();
        SetReactionHoverVisible(false);
    }

    private void ClearIfActive()
    {
        if (s_activeHoveredRow != null &&
            s_activeHoveredRow.TryGetTarget(out var active) &&
            ReferenceEquals(active, this))
        {
            s_activeHoveredRow = null;
        }
    }

    private void ReactionButton_GotFocus(object sender, RoutedEventArgs e)
    {
        _reactionFocused = true;
        SetReactionHoverVisible(true);
    }

    private void ReactionButton_LostFocus(object sender, RoutedEventArgs e)
    {
        _reactionFocused = false;
        bool hovered = s_activeHoveredRow != null &&
                       s_activeHoveredRow.TryGetTarget(out var active) &&
                       ReferenceEquals(active, this);
        SetReactionHoverVisible(hovered);
    }

    private void SetReactionHoverVisible(bool visible)
    {
        visible |= _reactionFocused;
        bool showOutgoing = visible && IsOutgoing;
        bool showIncoming = visible && !IsOutgoing;

        OutgoingReactionPill.Opacity = showOutgoing ? 1.0 : 0.0;
        OutgoingReactionPill.IsHitTestVisible = showOutgoing;

        IncomingReactionPill.Opacity = showIncoming ? 1.0 : 0.0;
        IncomingReactionPill.IsHitTestVisible = showIncoming;
    }

    private void ReactionButton_Click(object sender, RoutedEventArgs e)
    {
        ReactionRequested?.Invoke(sender, e);
    }
}
