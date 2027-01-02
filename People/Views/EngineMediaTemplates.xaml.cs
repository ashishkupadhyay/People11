using Microsoft.UI.Xaml;

namespace People.Views;

/// <summary>
/// The small and the media templates of an open chat (plan-09 C4, item 9: split from
/// <see cref="EngineConversationView"/>). A click is the view's to handle, so each handler finds
/// the view the bubble is in and hands it over; this class keeps no state.
/// </summary>
public sealed partial class EngineMediaTemplates : ResourceDictionary
{
    public EngineMediaTemplates() => InitializeComponent();

    private void Picture_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Picture_Click(sender, e);

    private void CancelDownload_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.CancelDownload_Click(sender, e);

    private void CancelHd_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.CancelHd_Click(sender, e);

    private void SendAgain_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.SendAgain_Click(sender, e);

    private void Voice_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Voice_Click(sender, e);

    private void Voice_Prepare(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Voice_Prepare(sender, e);

    private void VoiceSpeed_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.VoiceSpeed_Click(sender, e);

    private void Place_Click(object sender, RoutedEventArgs e) => EngineConversationView.Of(sender)?.Place_Click(sender, e);
}