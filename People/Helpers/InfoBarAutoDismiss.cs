using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace People.Helpers;

/// <summary>
/// Opens an <see cref="InfoBar"/> that closes by itself, for the conversation's download errors
/// (UX-CHAT-34, design approved by Ashish on 2026-12-14). It stays for 7 seconds, or longer when
/// Windows is set to show notifications longer, counted only while its window is active and
/// while neither the pointer nor keyboard focus is on it; after any of these pauses the full time
/// starts again, so a message that arrives while the app is in the background waits for the user.
/// It never takes focus. View-only: the page decides what the bar says.
/// </summary>
internal sealed class InfoBarAutoDismiss
{
    /// <summary>
    /// The shortest time the bar stays. Windows' notification time is 5 s by default; Fluent 2
    /// closes a toast without an action after 7 s.
    /// </summary>
    private static readonly TimeSpan MinimumDuration = TimeSpan.FromSeconds(7);

    private readonly InfoBar _bar;
    private readonly Storyboard? _entrance;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly DispatcherQueueTimer _timer;
    // Held for as long as the helper lives: UISettings raises its events only while referenced.
    private readonly UISettings _uiSettings = new();
    private InputActivationListener? _window;
    private bool _watching;
    private bool _pointerOver;
    private bool _focusWithin;

    /// <param name="bar">The bar, closed and collapsed to begin with.</param>
    /// <param name="entrance">
    /// Its entrance: a fade and a short rise. It doesn't run when Windows' animation effects are
    /// off (UX-MOTION-05). The bar closes without one.
    /// </param>
    public InfoBarAutoDismiss(InfoBar bar, Storyboard? entrance)
    {
        _bar = bar;
        _entrance = entrance;
        _dispatcherQueue = bar.DispatcherQueue;
        _timer = _dispatcherQueue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => _bar.IsOpen = false;

        bar.PointerEntered += (_, _) => SetPointerOver(true);
        bar.PointerExited += (_, _) => SetPointerOver(false);
        bar.PointerCanceled += (_, _) => SetPointerOver(false);
        bar.PointerCaptureLost += (_, _) => SetPointerOver(false);
        bar.GotFocus += (_, _) => SetFocusWithin(true);
        bar.LostFocus += (_, _) => SetFocusWithin(ContainsFocus());
        bar.Closed += OnClosed;
    }

    /// <summary>
    /// Opens the bar with the text already set and starts its time. Setting
    /// <see cref="InfoBar.IsOpen"/> doesn't move focus, and the bar tells Narrator what it says.
    /// </summary>
    public void Open()
    {
        if (_bar.IsOpen)
        {
            RestartCountdown();
            return;
        }

        // Collapsed while closed: a closed InfoBar keeps its margin otherwise.
        _bar.Visibility = Visibility.Visible;
        _bar.IsOpen = true;
        if (_entrance != null && _uiSettings.AnimationsEnabled)
        {
            _entrance.Begin();
        }
        Watch();
        RestartCountdown();
    }

    /// <summary>Counts the full time again, for the same message shown again.</summary>
    public void RestartCountdown() => UpdateCountdown(restart: true);

    /// <summary>Whether keyboard focus is in the bar, on its close button.</summary>
    public bool ContainsFocus()
    {
        if (_bar.XamlRoot is not { } root) return false;
        for (var element = FocusManager.GetFocusedElement(root) as DependencyObject; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (ReferenceEquals(element, _bar)) return true;
        }
        return false;
    }

    private void SetPointerOver(bool over)
    {
        _pointerOver = over;
        UpdateCountdown();
    }

    private void SetFocusWithin(bool within)
    {
        _focusWithin = within;
        UpdateCountdown();
    }

    /// <summary>
    /// Runs the time while the bar may close, and stops it while the user is on the bar or in
    /// another window. A stopped time starts from the beginning when it runs again.
    /// </summary>
    private void UpdateCountdown(bool restart = false)
    {
        bool mayClose = _bar.IsOpen && !_pointerOver && !_focusWithin && WindowIsActive();
        if (!mayClose)
        {
            _timer.Stop();
            return;
        }
        if (_timer.IsRunning && !restart) return;

        _timer.Stop();
        _timer.Interval = Duration();
        _timer.Start();
    }

    /// <summary>
    /// Windows' "Dismiss notifications after this amount of time" (Settings > Accessibility >
    /// Visual effects), which apps shouldn't hard-code (Microsoft Learn, Message duration
    /// parameter), but never less than 7 seconds.
    /// </summary>
    private TimeSpan Duration()
    {
        var windowsTime = TimeSpan.FromSeconds(_uiSettings.MessageDuration);
        return windowsTime > MinimumDuration ? windowsTime : MinimumDuration;
    }

    private bool WindowIsActive() => _window is null || _window.State != InputActivationState.Deactivated;

    /// <summary>Follows the bar's window and the Windows notification time while the bar is open.</summary>
    private void Watch()
    {
        if (_watching) return;
        _watching = true;
        // The event came with Windows 10 2004; before it, the time is read at each open.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            _uiSettings.MessageDurationChanged += OnMessageDurationChanged;
        }
        _window = WindowListener();
        if (_window != null)
        {
            _window.InputActivationChanged += OnWindowActivationChanged;
        }
    }

    private void StopWatching()
    {
        if (!_watching) return;
        _watching = false;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            _uiSettings.MessageDurationChanged -= OnMessageDurationChanged;
        }
        if (_window != null)
        {
            _window.InputActivationChanged -= OnWindowActivationChanged;
            _window = null;
        }
    }

    /// <summary>
    /// The activation of the window the bar is in, the main window or the tray flyout's, found
    /// from its XamlRoot (Microsoft Learn, Show multiple windows for your app). Without it the
    /// bar counts as if the window were active, so it still closes.
    /// </summary>
    private InputActivationListener? WindowListener()
    {
        try
        {
            return _bar.XamlRoot?.ContentIslandEnvironment is { } environment
                ? InputActivationListener.GetForWindowId(environment.AppWindowId)
                : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private void OnWindowActivationChanged(InputActivationListener sender, InputActivationListenerActivationChangedEventArgs args) =>
        RunOnUiThread(() => UpdateCountdown());

    // Raised on a background thread.
    private void OnMessageDurationChanged(UISettings sender, UISettingsMessageDurationChangedEventArgs args) =>
        RunOnUiThread(() =>
        {
            if (_timer.IsRunning) RestartCountdown();
        });

    private void RunOnUiThread(DispatcherQueueHandler action)
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            action();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(action);
        }
    }

    private void OnClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _timer.Stop();
        _entrance?.Stop();
        StopWatching();
        _pointerOver = false;
        _focusWithin = false;
        _bar.Visibility = Visibility.Collapsed;
    }
}
