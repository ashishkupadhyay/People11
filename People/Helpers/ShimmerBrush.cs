using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace People.Helpers;

/// <summary>
/// The shine of a placeholder that is still loading (UX-CHAT-103): a band of <see cref="Color"/> that
/// sweeps across each part, over the part's own grey, as on the phone. One brush paints every part of a
/// placeholder; each part gets the band across its own width. The sweep runs on the compositor, only while
/// an element in the tree uses the brush (so x:Load the overlay), and not at all when Windows animations
/// are off: then nothing is drawn and the parts stay plain grey.
/// </summary>
public sealed partial class ShimmerBrush : XamlCompositionBrushBase
{
    private static readonly TimeSpan Sweep = TimeSpan.FromMilliseconds(1400);

    public static readonly DependencyProperty ColorProperty =
        DependencyProperty.Register(nameof(Color), typeof(Color), typeof(ShimmerBrush), new PropertyMetadata(Colors.Transparent, OnColorChanged));

    private CompositionLinearGradientBrush? _brush;

    public Color Color
    {
        get => (Color)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    protected override void OnConnected()
    {
        if (_brush is not null || !new UISettings().AnimationsEnabled) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var brush = compositor.CreateLinearGradientBrush();
        brush.MappingMode = CompositionMappingMode.Relative;
        brush.ExtendMode = CompositionGradientExtendMode.Clamp;
        // The band fades in and out from the same colour, clear: no dark edge where it meets the grey.
        brush.ColorStops.Add(compositor.CreateColorGradientStop(0f, Clear(Color)));
        brush.ColorStops.Add(compositor.CreateColorGradientStop(0.5f, Color));
        brush.ColorStops.Add(compositor.CreateColorGradientStop(1f, Clear(Color)));
        // The band is one part wide and starts left of it; clamped, the rest of the part stays clear.
        brush.StartAnimation(nameof(brush.StartPoint), SweepFrom(compositor, -1f));
        brush.StartAnimation(nameof(brush.EndPoint), SweepFrom(compositor, 0f));
        _brush = brush;
        CompositionBrush = brush;
    }

    protected override void OnDisconnected()
    {
        // Disposing the brush ends its sweep: nothing runs while no placeholder shows.
        _brush?.Dispose();
        _brush = null;
        CompositionBrush = null;
    }

    private static Color Clear(Color color) => Color.FromArgb(0, color.R, color.G, color.B);

    private static Vector2KeyFrameAnimation SweepFrom(Compositor compositor, float x)
    {
        var sweep = compositor.CreateVector2KeyFrameAnimation();
        sweep.InsertKeyFrame(0f, new Vector2(x, 0f));
        sweep.InsertKeyFrame(1f, new Vector2(x + 2f, 0f), compositor.CreateLinearEasingFunction());
        sweep.Duration = Sweep;
        sweep.IterationBehavior = AnimationIterationBehavior.Forever;
        return sweep;
    }

    private static void OnColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // A theme change: the stops take the new colour; the sweep goes on.
        if (d is not ShimmerBrush { _brush: { } brush } shimmer || brush.ColorStops.Count != 3) return;
        brush.ColorStops[0].Color = Clear(shimmer.Color);
        brush.ColorStops[1].Color = shimmer.Color;
        brush.ColorStops[2].Color = Clear(shimmer.Color);
    }
}