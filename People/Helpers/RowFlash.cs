using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace People.Helpers;

/// <summary>
/// The band that shows where a jump landed (UX-CHAT-113, D2b test): the accent colour across the
/// row's whole width, behind the bubble, held a moment and then faded out on the compositor, as on
/// Android after a click on a pinned message or a quote. One at a time; with Windows' animation
/// effects off the band shows for the same time and goes at once. The row is a list container, so the
/// band leaves it when the container goes to another message.
/// </summary>
internal sealed class RowFlash
{
    /// <summary>How long the band stays at full strength, then how long it fades.</summary>
    private static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(1200);
    /// <summary>The band's strength: the accent at this alpha over the chat's background.</summary>
    private const byte Alpha = 0x4D;

    private readonly UISettings _uiSettings = new();
    private readonly DispatcherQueueTimer _timer;
    private ListViewItem? _row;
    private Brush? _brush;

    public RowFlash(DispatcherQueue dispatcher)
    {
        _timer = dispatcher.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Clear();
    }

    /// <summary>Puts the band behind <paramref name="row"/> in <paramref name="accent"/>.</summary>
    public void Show(ListViewItem row, Color accent)
    {
        Clear();
        var color = Color.FromArgb(Alpha, accent.R, accent.G, accent.B);
        var animate = _uiSettings.AnimationsEnabled;
        _brush = animate ? new FadingBrush(color, Hold, Fade) : new SolidColorBrush(color);
        _row = row;
        row.Background = _brush;
        _timer.Interval = Hold + Fade;
        _timer.Start();
    }

    /// <summary>The row goes to another message: the band leaves with the one it was for.</summary>
    public void Recycled(ListViewItem row)
    {
        if (ReferenceEquals(row, _row)) Clear();
    }

    public void Clear()
    {
        _timer.Stop();
        if (_row is { } row && ReferenceEquals(row.Background, _brush)) row.ClearValue(Control.BackgroundProperty);
        _row = null;
        _brush = null;
    }

    /// <summary>A colour that holds, then fades to clear, on the compositor; it runs once, as it connects.</summary>
    private sealed partial class FadingBrush(Color color, TimeSpan hold, TimeSpan fade) : XamlCompositionBrushBase
    {
        protected override void OnConnected()
        {
            if (CompositionBrush is not null) return;
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            var brush = compositor.CreateColorBrush(color);
            var total = hold + fade;
            var animation = compositor.CreateColorKeyFrameAnimation();
            var clear = Color.FromArgb(0, color.R, color.G, color.B);
            animation.InsertKeyFrame(0f, color);
            animation.InsertKeyFrame((float)(hold / total), color);
            // Fluent's "fast out" ease, as an element leaving.
            animation.InsertKeyFrame(1f, clear, compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.55f, 0.55f), new System.Numerics.Vector2(0f, 1f)));
            animation.Duration = total;
            brush.StartAnimation(nameof(CompositionColorBrush.Color), animation);
            CompositionBrush = brush;
        }

        protected override void OnDisconnected()
        {
            CompositionBrush?.Dispose();
            CompositionBrush = null;
        }
    }
}
