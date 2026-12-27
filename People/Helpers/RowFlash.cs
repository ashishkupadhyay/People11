using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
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
/// <remarks>
/// Not the container's Background: the list's item presenter draws no brush set there, neither a plain
/// one nor a composition one (measured in a test list with DefaultListViewItemStyle, D2b retest: no
/// pixel changed, which is why the band never showed). The band is a sprite on the presenter's first
/// child, the backplate it draws its own state colours on, so it sits under the bubble; a presenter
/// without one gets the sprite over the row, which only tints the bubble a little.
/// </remarks>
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
    private UIElement? _host;
    private SpriteVisual? _band;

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
        var host = Backplate(row) ?? (VisualTreeHelper.GetChildrenCount(row) > 0 ? VisualTreeHelper.GetChild(row, 0) as UIElement : null) ?? row;
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        var color = Color.FromArgb(Alpha, accent.R, accent.G, accent.B);
        var brush = compositor.CreateColorBrush(color);
        if (_uiSettings.AnimationsEnabled)
        {
            var total = Hold + Fade;
            var animation = compositor.CreateColorKeyFrameAnimation();
            animation.InsertKeyFrame(0f, color);
            animation.InsertKeyFrame((float)(Hold / total), color);
            // Fluent's "fast out" ease, as an element leaving.
            animation.InsertKeyFrame(1f, Color.FromArgb(0, color.R, color.G, color.B),
                compositor.CreateCubicBezierEasingFunction(new Vector2(0.55f, 0.55f), new Vector2(0f, 1f)));
            animation.Duration = total;
            brush.StartAnimation(nameof(CompositionColorBrush.Color), animation);
        }
        var band = compositor.CreateSpriteVisual();
        band.Brush = brush;
        band.RelativeSizeAdjustment = Vector2.One;
        ElementCompositionPreview.SetElementChildVisual(host, band);
        _row = row;
        _host = host;
        _band = band;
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
        if (_host is { } host && _band is { } band)
        {
            ElementCompositionPreview.SetElementChildVisual(host, null);
            band.Brush?.Dispose();
            band.Dispose();
        }
        _row = null;
        _host = null;
        _band = null;
    }

    /// <summary>The presenter's backplate: its first child, a Border under the content, if it has one.</summary>
    private static Border? Backplate(ListViewItem row) =>
        VisualTreeHelper.GetChildrenCount(row) > 0 && VisualTreeHelper.GetChild(row, 0) is { } presenter
        && VisualTreeHelper.GetChildrenCount(presenter) > 1 && VisualTreeHelper.GetChild(presenter, 0) is Border backplate
            ? backplate
            : null;
}
