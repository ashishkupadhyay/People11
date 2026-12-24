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

    private void ContactMessage_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.ContactMessage_Click(sender, e);

    private void Document_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Document_Click(sender, e);

    private void Link_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Link_Click(sender, e);

    private void TemplateButton_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.TemplateButton_Click(sender, e);
}