using Microsoft.UI.Xaml;

namespace People.Views;

/// <summary>
/// Someone else's and the user's own bubble (plan-09 C4, item 9: split from
/// <see cref="EngineConversationView"/>). Clicks go to the view the bubble is in, as in
/// <see cref="EngineMediaTemplates"/>.
/// </summary>
public sealed partial class EngineMessageTemplates : ResourceDictionary
{
    public EngineMessageTemplates() => InitializeComponent();

    private void CancelDownload_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.CancelDownload_Click(sender, e);

    private void SendAgain_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.SendAgain_Click(sender, e);

    private void ContactMessage_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.ContactMessage_Click(sender, e);

    private void ContactAdd_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.ContactAdd_Click(sender, e);

    private void Document_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Document_Click(sender, e);

    private void Link_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Link_Click(sender, e);

    private void TemplateButton_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.TemplateButton_Click(sender, e);

    private void React_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.React_Click(sender, e);

    private void Quote_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => EngineConversationView.Of(sender)?.Quote_Tapped(sender, e);

    /// <summary>The not-sent row whose menu is open: the menu's items aren't in the view's tree.</summary>
    private FrameworkElement? _notSentMenuOf;

    private void NotSent_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Unsent(sender, again: true);

    private void NotSentMenu_Opening(object sender, object e) => _notSentMenuOf = (sender as Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase)?.Target;

    private void NotSentTryAgain_Click(object sender, RoutedEventArgs e)
    {
        if (_notSentMenuOf is { } row) EngineConversationView.Of(row)?.Unsent(row, again: true);
    }

    private void NotSentDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_notSentMenuOf is { } row) EngineConversationView.Of(row)?.Unsent(row, again: false);
    }
}