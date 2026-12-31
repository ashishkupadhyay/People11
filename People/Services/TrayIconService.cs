using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using H.NotifyIcon;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using People.Core.Interfaces;
using People.Views;
using POINT = People.Views.FlyoutWindow.POINT;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using People.Providers;

namespace People.Services;

public class TrayIconService : ITrayIconService
{
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    // The most a quit may take; a normal one takes well under a second. People exits then whatever
    // is still running.
    private static readonly TimeSpan QuitLimit = TimeSpan.FromSeconds(12);

    private readonly ProviderManager _providers;
    private readonly ILogger<TrayIconService> _logger;
    /// <summary>The new core, when the preview is on (plan-09 C1). It has no taskbar window yet.</summary>
    private readonly People.Core.Engine.EngineLifetime? _engine;
    private bool _restarting; // UI thread only
    private TaskbarIcon? _taskbarIcon;
    private FlyoutWindow? _flyoutWindow;
    private MenuFlyout? _contextMenu;
    private bool _quitting; // UI thread only
    private bool _asking; // UI thread only

    public TrayIconService(ProviderManager providers, ILogger<TrayIconService> logger, People.Core.Engine.EngineLifetime? engine = null)
    {
        _providers = providers;
        _logger = logger;
        _engine = engine;
    }

    public void Initialize()
    {
        App.Current.MainWindow?.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                try
                {
                    _contextMenu = CreateContextMenu();

                    _taskbarIcon = new TaskbarIcon
                    {
                        ToolTipText = "People Messaging",
                        ContextMenuMode = ContextMenuMode.SecondWindow,
                        ContextFlyout = _contextMenu
                    };

                    ApplyTaskbarIconAsset();
                    ApplyTaskbarMenuTheme();

                    _taskbarIcon.LeftClickCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(ToggleFlyout);
                    _taskbarIcon.ForceCreate();

                    // Pre-warm the flyout window in the background so opening is instant without black flash.
                    // The new core's preview has no flyout yet: the icon opens the window.
                    if (_engine == null)
                    {
                        _flyoutWindow = new FlyoutWindow();
                        _flyoutWindow.Closed += (s, e) => _flyoutWindow = null;
                    }

                    Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                }
                catch
                {
                    // Ignore tray icon initialization failures
                }
            });
    }

    private static string GetIconFilePath(string fileName)
    {
        var baseDir = AppContext.BaseDirectory;
        var path = Path.Combine(baseDir, "Assets", "Icons", "TrayIcons", fileName);
        if (File.Exists(path)) return path;

        try
        {
            var packagePath = Windows.ApplicationModel.Package.Current.InstalledLocation.Path;
            path = Path.Combine(packagePath, "Assets", "Icons", "TrayIcons", fileName);
            if (File.Exists(path)) return path;
        }
        catch { }

        return path;
    }

    private void ApplyTaskbarIconAsset()
    {
        if (_taskbarIcon == null) return;
        var iconFileName = "TrayIcon_Color.ico";
        var iconPath = GetIconFilePath(iconFileName);

        if (File.Exists(iconPath))
        {
            try
            {
                _taskbarIcon.Icon = new System.Drawing.Icon(iconPath);
                return;
            }
            catch { }
        }

        // Fallback to BitmapImage / PNG
        try
        {
            _taskbarIcon.IconSource = new BitmapImage(new Uri("ms-appx:///Assets/Icons/TrayIcons/TrayIcon_Color.png"));
        }
        catch { }
    }

    private void ApplyTaskbarMenuTheme()
    {
        bool isLight = IsSystemUsesLightTheme();

        // 1. Update native Win32 popup menu theme (UxTheme: 2 = ForceDark, 3 = ForceLight)
        try
        {
            SetPreferredAppMode(isLight ? 3 : 2);
        }
        catch { }

        // 2. Update WinUI context menu flyout theme to match the taskbar
        if (_contextMenu != null)
        {
            var targetTheme = isLight ? ElementTheme.Light : ElementTheme.Dark;
            var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 210.0));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, targetTheme));
            _contextMenu.MenuFlyoutPresenterStyle = presenterStyle;

            foreach (var item in _contextMenu.Items)
            {
                if (item is FrameworkElement fe)
                {
                    fe.RequestedTheme = targetTheme;
                }
            }
        }
    }

    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            UpdateTrayIconTheme();
        });
    }

    private void UpdateTrayIconTheme()
    {
        ApplyTaskbarIconAsset();
        ApplyTaskbarMenuTheme();
    }

    private MenuFlyout CreateContextMenu()
    {
        var menu = new MenuFlyout();

        var openAppItem = new MenuFlyoutItem { Text = People.Helpers.AppStrings.Get("TrayMenuOpen"), MinWidth = 190.0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(openAppItem, "TrayOpenAppMenuBtn");
        Action openAction = () =>
        {
            App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                if (App.Current.MainWindow is MainWindow mw)
                {
                    mw.BringToFront();
                }
            });
        };
        openAppItem.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(openAction);
        openAppItem.Click += (s, e) => openAction();

        var settingsItem = new MenuFlyoutItem { Text = People.Helpers.AppStrings.Get("TrayMenuSettings"), MinWidth = 190.0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(settingsItem, "TraySettingsMenuBtn");
        Action settingsAction = () =>
        {
            App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                if (App.Current.MainWindow is MainWindow mw)
                {
                    mw.BringToFront();
                    var navService = App.Current.Services.GetRequiredService<People.Core.Interfaces.INavigationService>();
                    navService.NavigateTo("Settings");
                }
            });
        };
        settingsItem.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(settingsAction);
        settingsItem.Click += (s, e) => settingsAction();

        var quitItem = new MenuFlyoutItem { Text = People.Helpers.AppStrings.Get("TrayMenuQuit"), MinWidth = 190.0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(quitItem, "TrayQuitMenuBtn");
        Action quitAction = () =>
        {
            QuitApplication();
        };
        quitItem.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(quitAction);
        quitItem.Click += (s, e) => quitAction();

        menu.Items.Add(openAppItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(quitItem);

        var isLight = IsSystemUsesLightTheme();
        var targetTheme = isLight ? ElementTheme.Light : ElementTheme.Dark;
        var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 210.0));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, targetTheme));
        menu.MenuFlyoutPresenterStyle = presenterStyle;

        foreach (var item in menu.Items)
        {
            if (item is FrameworkElement fe)
            {
                fe.RequestedTheme = targetTheme;
            }
        }

        return menu;
    }

    public void QuitApplication()
    {
        App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() => _ = AskThenQuitAsync());
    }

    /// <summary>
    /// Quit asks first while the user's messages or changes are still on their way: the window comes
    /// forward with "Quit People?" (UX-NOTIF-15, UX-SHELL-14). Cancel is the default, so Enter keeps
    /// People running. With nothing sending, People quits at once.
    /// </summary>
    private async System.Threading.Tasks.Task AskThenQuitAsync()
    {
        if (await AskAsync(ReadQuitQuestionAsync, ShowQuitQuestionAsync)) await QuitAsync();
    }

    /// <summary>
    /// Whether to quit: <paramref name="read"/> says what is still on its way (null: nothing, quit at once) and
    /// <paramref name="show"/> asks, true for Quit. One ask at a time, and none once quitting. The flag is set
    /// before the wait for the core: the menu item's Command and Click both ask, and the second came while the
    /// first waited, so its ShowAsync threw 0x80000019 (d16 log, three times). UI thread only.
    /// </summary>
    internal async System.Threading.Tasks.Task<bool> AskAsync(Func<System.Threading.Tasks.Task<string?>> read, Func<string, System.Threading.Tasks.Task<bool>> show)
    {
        if (_quitting || _asking) return false;
        _asking = true;
        try
        {
            var content = await read();
            return content is null || await show(content);
        }
        finally
        {
            _asking = false;
        }
    }

    private async System.Threading.Tasks.Task<string?> ReadQuitQuestionAsync()
    {
        if (_engine == null) return null;
        var sending = await _engine.StillSendingAsync(TimeSpan.FromSeconds(1));
        return People.Core.Engine.QuitQuestion.Content(sending, People.Helpers.AppStrings.Get);
    }

    /// <summary>The question itself; true for Quit, and with no window to ask in.</summary>
    private async System.Threading.Tasks.Task<bool> ShowQuitQuestionAsync(string content)
    {
        if (App.Current.MainWindow is not MainWindow window || window.Content?.XamlRoot is not { } root) return true;
        try
        {
            window.BringToFront();
            // Another dialog open (Message info, Forward): ShowAsync threw COMException 0x80000019 and the
            // question never showed (d9 retest, 29 Dec 01:40). Quit was asked for, so that one closes
            // first, as its Cancel would; the test window showed the question then comes at once.
            var others = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                .Select(popup => popup.Child).OfType<ContentDialog>().ToList();
            foreach (var other in others) other.Hide();
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = People.Helpers.AppStrings.Get(People.Core.Engine.QuitQuestion.Title),
                Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = People.Helpers.AppStrings.Get(People.Core.Engine.QuitQuestion.QuitButton),
                CloseButtonText = People.Helpers.AppStrings.Get(People.Core.Engine.QuitQuestion.CancelButton),
                DefaultButton = ContentDialogButton.Close,
            };
            var answer = await dialog.ShowAsync();
            _logger.LogInformation("The quit question showed ({Others} other dialogs closed first): {Answer}", others.Count,
                answer == ContentDialogResult.Primary ? "quit" : "stay");
            return answer == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            // Something is still on its way and the question couldn't show: People never quits without it.
            _logger.LogInformation("The quit question couldn't show: {Kind} 0x{Code:X8}; People stays", ex.GetType().Name, ex.HResult);
            return false;
        }
    }

    /// <summary>Quits as <see cref="QuitApplication"/> does, then starts People again (the preview switch, plan-09 C1).</summary>
    public void RestartApplication()
    {
        App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            _restarting = true;
            _ = QuitAsync();
        });
    }

    /// <summary>
    /// Quits: the window and the tray icon go at once, then the providers disconnect and finish
    /// saving, and then the process ends (UX-NOTIF-17). Whatever fails, People still exits.
    /// </summary>
    private async System.Threading.Tasks.Task QuitAsync()
    {
        // The menu item raises both its Command and its Click.
        if (_quitting) return;
        _quitting = true;
        _logger.LogInformation("Quitting.");

        try
        {
            Program.BeginQuit();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            (App.Current.MainWindow as MainWindow)?.HideForQuit();
            _flyoutWindow?.DestroyWindow();
            _flyoutWindow = null;
            _taskbarIcon?.Dispose();
            _taskbarIcon = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Quit: couldn't clear the window or the tray icon.");
        }

        try
        {
            await _providers.ShutdownAllAsync().WaitAsync(QuitLimit);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Quit: the providers didn't close in time.");
        }

        if (_engine != null)
        {
            try
            {
                await _engine.ShutDownAsync().WaitAsync(QuitLimit);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Quit: the new core didn't close in time.");
            }
        }

        if (_restarting)
        {
            // Ends this process and starts a new one; it returns only when that failed.
            var failure = Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
            _logger.LogWarning("Restart failed ({Reason}); People quits instead.", failure);
        }

        try
        {
            if (App.Current.MainWindow is MainWindow mw)
            {
                mw.CloseExplicitly();
            }
            else
            {
                Microsoft.UI.Xaml.Application.Current.Exit();
            }
        }
        catch
        {
            Environment.Exit(0);
        }
    }

    public void SetBadgeCount(int count)
    {
        if (_taskbarIcon != null)
        {
            _taskbarIcon.ToolTipText = count > 0 ? $"People ({count} unread)" : "People Messaging";
        }
    }

    public void ShowNotification(string title, string message)
    {
        if (_taskbarIcon != null)
        {
            _taskbarIcon.ShowNotification(title, message);
        }
    }

    private POINT GetTrayAnchorPoint()
    {
        if (_taskbarIcon?.TrayIcon != null)
        {
            try
            {
                var nid = new NOTIFYICONIDENTIFIER
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
                    hWnd = _taskbarIcon.TrayIcon.WindowHandle,
                    guidItem = _taskbarIcon.TrayIcon.Id
                };
                int hr = Shell_NotifyIconGetRect(ref nid, out RECT rect);
                if (hr == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top)
                {
                    return new POINT
                    {
                        X = (rect.Left + rect.Right) / 2,
                        Y = (rect.Top + rect.Bottom) / 2
                    };
                }
            }
            catch { }
        }

        GetCursorPos(out POINT clickPos);
        return clickPos;
    }

    public void ShowFlyout()
    {
        ShowFlyout(GetTrayAnchorPoint());
    }

    public void ShowFlyout(POINT? anchorPos)
    {
        if (_engine != null)
        {
            App.Current.BringToForeground();
            return;
        }

        App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (_flyoutWindow == null)
            {
                _flyoutWindow = new FlyoutWindow();
                _flyoutWindow.Closed += (s, e) => _flyoutWindow = null;
            }

            _flyoutWindow.ShowFlyoutAnimated(anchorPos);
        });
    }

    private static bool IsSystemUsesLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("SystemUsesLightTheme");
            if (val is int intVal) return intVal == 1;
        }
        catch { }
        return false;
    }

    public void HideFlyout()
    {
        App.Current.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            _flyoutWindow?.HideFlyoutAnimated();
        });
    }

    private void ToggleFlyout()
    {
        var anchor = GetTrayAnchorPoint();
        if (_flyoutWindow == null || !_flyoutWindow.IsFlyoutVisible)
        {
            ShowFlyout(anchor);
        }
        else
        {
            HideFlyout();
        }
    }
}
