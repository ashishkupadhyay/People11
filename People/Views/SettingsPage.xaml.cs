using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using People.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace People.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    public SettingsPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.RefreshWhatsAppAuthStatus();
        _ = ViewModel.RefreshStartupStateAsync();
    }

    private void ReplayOnboarding_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (App.Current.MainWindow is MainWindow mw)
        {
            mw.ShowOnboarding();
        }
    }

    /// <summary>
    /// SEC-LOG-08: show the whole report first; copy only when the user presses Copy.
    /// The copy stays out of clipboard history and cloud clipboard (SEC-PRIV-05).
    /// </summary>
    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot == null) return;

        if (sender is Button button) button.IsEnabled = false;
        try
        {
            var report = await ViewModel.BuildDiagnosticsReportAsync();
            if (report == null) return;

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                RequestedTheme = ActualTheme,
                Title = s_strings.Value.GetString("DiagnosticsDialogTitle"),
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = s_strings.Value.GetString("DiagnosticsDialogIntro"),
                            TextWrapping = TextWrapping.Wrap,
                        },
                        new ScrollViewer
                        {
                            MaxHeight = 360,
                            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                            HorizontalScrollMode = ScrollMode.Auto,
                            Content = new TextBlock
                            {
                                Text = report,
                                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                                Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
                                IsTextSelectionEnabled = true,
                            },
                        },
                    },
                },
                PrimaryButtonText = s_strings.Value.GetString("DiagnosticsDialogCopy"),
                CloseButtonText = s_strings.Value.GetString("DiagnosticsDialogClose"),
                DefaultButton = ContentDialogButton.Primary,
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var package = new DataPackage();
                package.SetText(report);
                Clipboard.SetContentWithOptions(package, new ClipboardContentOptions
                {
                    IsAllowedInHistory = false,
                    IsRoamable = false,
                });
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The clipboard can be briefly locked by another app; the user can press Copy again.
        }
        finally
        {
            if (sender is Button b) b.IsEnabled = true;
        }
    }
}
