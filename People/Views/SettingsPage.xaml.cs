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
        ViewModel.RefreshNotificationState();
        ViewModel.ActionFailed += OnActionFailed;
        if (App.Current.MainWindow is { } window) window.Activated += OnWindowActivated;
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.ActionFailed -= OnActionFailed;
        if (App.Current.MainWindow is { } window) window.Activated -= OnWindowActivated;
    }

    /// <summary>Back from Windows Settings: the notification bar follows the new setting (UX-NOTIF-16).</summary>
    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            ViewModel.RefreshNotificationState();
        }
    }

    private void OnActionFailed(object? sender, SettingsActionFailure failure)
    {
        var key = failure == SettingsActionFailure.OpenLogsFolder ? "SettingsOpenFolderFailed" : "SettingsOpenWindowsSettingsFailed";
        _ = ShowMessageAsync(s_strings.Value.GetString(key), null);
    }

    /// <summary>A one-button dialog for a failure the user must read right after their own action (UX-CTRL-08).</summary>
    private async System.Threading.Tasks.Task ShowMessageAsync(string title, string? text)
    {
        if (XamlRoot == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = text,
            CloseButtonText = s_strings.Value.GetString("DialogClose"),
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog is already open; that one has the user's attention.
        }
    }

    /// <summary>
    /// B2 (UI/UX audit 2026-12-15, UX-CTRL-04): signing out unlinks this PC and clears its chats,
    /// so it is confirmed first, with Cancel as the default button.
    /// </summary>
    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            RequestedTheme = ActualTheme,
            Title = s_strings.Value.GetString("SignOutDialogTitle"),
            Content = new TextBlock
            {
                Text = s_strings.Value.GetString("SignOutDialogText"),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = s_strings.Value.GetString("SignOutDialogSignOut"),
            CloseButtonText = s_strings.Value.GetString("DialogCancel"),
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.LogoutCommand.ExecuteAsync(null);
        }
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
            if (report == null)
            {
                // S2 (notices report): the user pressed the button, so say it didn't work.
                await ShowMessageAsync(s_strings.Value.GetString("DiagnosticsReportFailed"), null);
                return;
            }

            var copyFailedBar = new InfoBar
            {
                Severity = InfoBarSeverity.Error,
                Title = s_strings.Value.GetString("DiagnosticsCopyFailed"),
                IsClosable = false,
                IsOpen = false,
            };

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
                        copyFailedBar,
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

            // The clipboard can be briefly locked by another app: keep the dialog open and say so,
            // so the user can press Copy again (S2).
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    var package = new DataPackage();
                    package.SetText(report);
                    Clipboard.SetContentWithOptions(package, new ClipboardContentOptions
                    {
                        IsAllowedInHistory = false,
                        IsRoamable = false,
                    });
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    args.Cancel = true;
                    copyFailedBar.IsOpen = true;
                }
            };

            await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // ShowAsync throws when another dialog is already open; that one has the user's attention.
        }
        finally
        {
            if (sender is Button b) b.IsEnabled = true;
        }
    }
}
