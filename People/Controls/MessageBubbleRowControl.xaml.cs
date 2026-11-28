using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace People.Controls;

public sealed partial class MessageBubbleRowControl : UserControl
{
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

    private void Row_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        VisualStateManager.GoToState(this, "PointerOver", true);
    }

    private void Row_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        VisualStateManager.GoToState(this, "Normal", true);
    }

    private void ReactionButton_Click(object sender, RoutedEventArgs e)
    {
        ReactionRequested?.Invoke(sender, e);
    }
}
