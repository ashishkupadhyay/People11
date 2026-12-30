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
/// while neither the pointer nor the user's keyboard focus is on it; after any of these pauses the full time
/// starts again, so a message that arrives while the app is in the background waits for the user.
/// It never takes focus. View-only: the page decides what the bar says.
/// <para>With <see cref="Open(TimeSpan, ProgressBar)"/> the bar has an exact time instead, for the undo
/// of a delete (UX-CTRL-06, Ashish's D2b exception): a bar at its foot runs down, and the same clock
/// closes it. A pause holds the time left rather than starting again, and the bar keeps its place.
/// With Windows' animation effects off the bar steps down once a second.</para>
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
    private readonly PointerEventHandler _pointerMoved;
    /// <summary>The window content whose pointer moves are followed while the pointer is on the bar.</summary>
    private UIElement? _pointerRoot;

    // The exact time's clock (Open with a time): how long in all, how much was left when it last
    // stopped, since when it runs, and since when the bar is open.
    private TimeSpan _exact;
    private ProgressBar? _progress;
    private TimeSpan _left;
    private long _runningSince;
    private long _openedAt;
    private bool _rendering;
    private readonly DispatcherQueueTimer _stepper;

    /// <summary>
    /// The longest an exact time waits for the pointer or focus to leave: the core sends a delete
    /// for me after 60 s whatever the bar does, so the bar's time runs again before that.
    /// </summary>
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(50);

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
        _stepper = _dispatcherQueue.CreateTimer();
        _stepper.IsRepeating = false;
        // Running, the next step; stopped, the end of the longest pause.
        _stepper.Tick += (_, _) =>
        {
            if (_runningSince == 0) UpdateExact();
            else TickExact();
        };

        bar.PointerEntered += (_, _) => SetPointerOver(true);
        bar.PointerExited += (_, _) => SetPointerOver(false);
        bar.PointerCanceled += (_, _) => SetPointerOver(false);
        bar.PointerCaptureLost += (_, _) => SetPointerOver(false);
        bar.GotFocus += (_, _) => SetFocusWithin(UserFocusWithin());
        bar.LostFocus += (_, _) => SetFocusWithin(UserFocusWithin());
        bar.Closed += OnClosed;
        _pointerMoved = new PointerEventHandler(OnRootPointerMoved);
    }

    /// <summary>
    /// Opens the bar with the text already set and starts its time. Setting
    /// <see cref="InfoBar.IsOpen"/> doesn't move focus, and the bar tells Narrator what it says.
    /// </summary>
    public void Open()
    {
        UseExact(TimeSpan.Zero, null);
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

    /// <summary>
    /// Opens the bar with an exact time, shown by <paramref name="progress"/>, which runs from full to
    /// empty; the bar closes when it is empty. Opened again, the time starts again.
    /// </summary>
    public void Open(TimeSpan time, ProgressBar progress)
    {
        UseExact(time, progress);
        if (!_bar.IsOpen)
        {
            _bar.Visibility = Visibility.Visible;
            _bar.IsOpen = true;
            if (_entrance != null && _uiSettings.AnimationsEnabled)
            {
                _entrance.Begin();
            }
            Watch();
        }
        UpdateCountdown();
    }

    private void UseExact(TimeSpan time, ProgressBar? progress)
    {
        StopExact();
        if (_progress is not null && !ReferenceEquals(_progress, progress)) _progress.Visibility = Visibility.Collapsed;
        _exact = time;
        _progress = progress;
        _left = time;
        _openedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (progress is null) return;
        progress.Value = progress.Maximum;
        progress.Visibility = Visibility.Visible;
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

    /// <summary>
    /// Whether the user put keyboard focus in the bar. Focus that Windows moved there by itself, as
    /// when a dialog closed and the row it came from was gone (d13 test: the Undo bar stood still with
    /// the pointer far away), doesn't hold the time: the pointer user isn't on the bar.
    /// </summary>
    private bool UserFocusWithin() =>
        ContainsFocus() && FocusManager.GetFocusedElement(_bar.XamlRoot) is Control { FocusState: FocusState.Keyboard };

    private void SetPointerOver(bool over)
    {
        _pointerOver = over;
        WatchPointer(over);
        UpdateCountdown();
    }

    /// <summary>
    /// While the pointer is on the bar, its moves anywhere in the window are followed too: an exit the
    /// bar never hears of, when a dialog or menu opened over it, would hold the time for good.
    /// </summary>
    private void WatchPointer(bool on)
    {
        if (on == (_pointerRoot is not null)) return;
        if (on)
        {
            if (_bar.XamlRoot?.Content is not UIElement root) return;
            root.AddHandler(UIElement.PointerMovedEvent, _pointerMoved, handledEventsToo: true);
            _pointerRoot = root;
        }
        else
        {
            _pointerRoot?.RemoveHandler(UIElement.PointerMovedEvent, _pointerMoved);
            _pointerRoot = null;
        }
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerRoot is null) return;
        var at = e.GetCurrentPoint(_bar).Position;
        bool inside = at.X >= 0 && at.Y >= 0 && at.X < _bar.ActualWidth && at.Y < _bar.ActualHeight;
        if (!inside) SetPointerOver(false);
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
        if (_progress is not null)
        {
            UpdateExact();
            return;
        }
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

    /// <summary>The exact time runs while nobody is on the bar, or once it has waited for that long enough.</summary>
    private void UpdateExact()
    {
        var waited = System.Diagnostics.Stopwatch.GetElapsedTime(_openedAt) > LongestPause;
        bool run = _bar.IsOpen && (waited || !_pointerOver && !_focusWithin && WindowIsActive());
        if (run == (_runningSince != 0)) return;
        if (run)
        {
            _runningSince = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_uiSettings.AnimationsEnabled)
            {
                _rendering = true;
                CompositionTarget.Rendering += OnRendering;
            }
            TickExact();
        }
        else
        {
            _left = Left();
            StopExact();
            Show(_left);
            // The longest pause ends by itself, whatever the bar hears or doesn't.
            var rest = LongestPause - System.Diagnostics.Stopwatch.GetElapsedTime(_openedAt);
            if (_bar.IsOpen && rest > TimeSpan.Zero)
            {
                _stepper.Interval = rest;
                _stepper.Start();
            }
        }
    }

    /// <summary>What is left of the exact time now.</summary>
    private TimeSpan Left() =>
        _runningSince == 0 ? _left : _left - System.Diagnostics.Stopwatch.GetElapsedTime(_runningSince);

    private void OnRendering(object? sender, object e) => TickExact();

    /// <summary>The one clock: the bar shows what is left, and closes when nothing is.</summary>
    private void TickExact()
    {
        if (_progress is null || _runningSince == 0) return;
        var left = Left();
        if (left <= TimeSpan.Zero)
        {
            _left = TimeSpan.Zero;
            StopExact();
            Show(TimeSpan.Zero);
            _bar.IsOpen = false;
            return;
        }
        Show(left);
        if (!_rendering)
        {
            // Animations off: one step a second, at each whole second left, and the last one at the end.
            var toStep = TimeSpan.FromTicks(left.Ticks % TimeSpan.TicksPerSecond);
            _stepper.Interval = toStep > TimeSpan.Zero ? toStep : TimeSpan.FromSeconds(1);
            _stepper.Start();
        }
    }

    /// <summary>The bar's fill: smooth with animations, else the whole seconds left.</summary>
    private void Show(TimeSpan left)
    {
        if (_progress is null || _exact <= TimeSpan.Zero) return;
        var shown = _uiSettings.AnimationsEnabled ? left.TotalMilliseconds : Math.Ceiling(left.TotalSeconds) * 1000;
        _progress.Value = Math.Clamp(shown / _exact.TotalMilliseconds, 0, 1) * _progress.Maximum;
    }

    private void StopExact()
    {
        _runningSince = 0;
        _stepper.Stop();
        if (_rendering)
        {
            _rendering = false;
            CompositionTarget.Rendering -= OnRendering;
        }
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
        StopExact();
        if (_progress is not null) _progress.Visibility = Visibility.Collapsed;
        _progress = null;
        _entrance?.Stop();
        StopWatching();
        WatchPointer(false);
        _pointerOver = false;
        _focusWithin = false;
        _bar.Visibility = Visibility.Collapsed;
    }
}
