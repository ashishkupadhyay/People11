using System;
using Microsoft.UI.Xaml;
using People.Core.Engine;
using People.Helpers;
using PeopleIcons = People.Core.Engine.PeopleIcons;

namespace People.Views;

/// <summary>
/// The record bar's buttons (plan-09 D4b, UX-CHAT-116). View-only: the composer records, pauses,
/// plays and sends; this says when the microphone can't be used, in a Warning bar that stays.
/// </summary>
public sealed partial class EngineConversationView
{
    private const string MicrophoneSettings = "ms-settings:privacy-microphone";

    private async void OnRecordClick(object sender, RoutedEventArgs e) => ShowMicrophone(await ViewModel.Composer.RecordAsync());

    private async void OnVoiceResumeClick(object sender, RoutedEventArgs e) => ShowMicrophone(await ViewModel.Composer.ResumeVoiceAsync());

    private void OnVoicePauseClick(object sender, RoutedEventArgs e) => ViewModel.Composer.PauseVoice();

    /// <summary>The record bar's wave area changed size: as many bars as it holds now.</summary>
    private void VoiceWave_SizeChanged(object sender, SizeChangedEventArgs e) => ViewModel.Composer.FitVoiceBars(e.NewSize.Width);

    private void OnVoiceListenClick(object sender, RoutedEventArgs e) => ViewModel.Composer.ListenToVoice();

    private void OnVoiceDeleteClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Composer.DeleteVoice();
        // The bar went with its buttons: the box takes the focus, as after sending.
        MessageBox.Focus(FocusState.Programmatic);
    }

    private async void OnVoiceSendClick(object sender, RoutedEventArgs e)
    {
        var sending = ViewModel.Composer.SendVoiceAsync();
        MessageBox.Focus(FocusState.Programmatic);
        await sending;
    }

    private async void OnMicrophoneSettingsClick(object sender, RoutedEventArgs e)
    {
        MicrophoneBar.IsOpen = false;
        await Windows.System.Launcher.LaunchUriAsync(new Uri(MicrophoneSettings));
    }

    /// <summary>The play glyph of the bubbles' notes, or pause while the draft plays.</summary>
    internal static string ListenGlyph(bool listening) => listening ? PeopleIcons.VoicePause : PeopleIcons.VoicePlay;

    /// <summary>Why the microphone didn't start; a start closes the bar. Null: nothing was asked.</summary>
    private void ShowMicrophone(MicrophoneStart? start)
    {
        if (start is null) return;
        if (start == MicrophoneStart.Started)
        {
            MicrophoneBar.IsOpen = false;
            return;
        }
        // New words close and open it, so Narrator reads them (as the error bar, UX-CHAT-34).
        MicrophoneBar.IsOpen = false;
        MicrophoneBar.Message = AppStrings.Get(start switch
        {
            MicrophoneStart.Denied => "EngineMicrophoneDenied",
            MicrophoneStart.NoMicrophone => "EngineMicrophoneNone",
            _ => "EngineMicrophoneFailed",
        });
        // Settings can turn the microphone on for People; they don't make one appear.
        MicrophoneSettingsButton.Visibility = start == MicrophoneStart.Denied ? Visibility.Visible : Visibility.Collapsed;
        MicrophoneBar.IsOpen = true;
    }
}
