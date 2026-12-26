using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace People.Helpers;

/// <summary>
/// A round cut-out at a photo's lower right with an icon in it, as the phone draws the disappearing-messages
/// timer on a chat's photo (UX-CHAT-84, C5 retest 2). A real hole: whatever is under the row shows through it
/// (Mica, hover, selection, any theme), which a disc in a fixed colour could not match.
/// <para>
/// On a panel whose first child is the photo, with its Width and Height set. The photo is drawn once more by
/// composition (a <see cref="CompositionVisualSurface"/> of it under a mask with the hole) on top of the panel,
/// and the photo itself is made transparent. The surface is live, so a photo that comes later, initials and
/// theme changes show at once. The icon is the panel's next child, placed where the hole is.
/// </para>
/// </summary>
public static class AvatarNotch
{
    /// <summary>The hole's diameter in epx. Set before <see cref="IsOnProperty"/>.</summary>
    public static readonly DependencyProperty DiameterProperty = DependencyProperty.RegisterAttached(
        "Diameter", typeof(double), typeof(AvatarNotch), new PropertyMetadata(20d));

    public static double GetDiameter(DependencyObject element) => (double)element.GetValue(DiameterProperty);

    public static void SetDiameter(DependencyObject element, double value) => element.SetValue(DiameterProperty, value);

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(AvatarNotch), new PropertyMetadata(false, OnIsOnChanged));

    public static bool GetIsOn(DependencyObject element) => (bool)element.GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject element, bool value) => element.SetValue(IsOnProperty, value);

    // Where the hole sits: past the photo's edge by these, as the voice note's microphone (UX-CHAT-56).
    private const float OutRight = 4, OutBottom = 2;

    private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel host || host.Children.Count == 0 || host.Children[0] is not FrameworkElement picture) return;
        if (e.NewValue is not true)
        {
            ElementCompositionPreview.SetElementChildVisual(host, null);
            picture.Opacity = 1;
            return;
        }
        var source = ElementCompositionPreview.GetElementVisual(picture);
        var compositor = source.Compositor;
        var size = new Vector2((float)picture.Width, (float)picture.Height);
        var surface = compositor.CreateVisualSurface();
        surface.SourceVisual = source;
        surface.SourceSize = size;

        var radius = (float)GetDiameter(host) / 2;
        var reach = size.X * 2;
        var hole = compositor.CreateRadialGradientBrush();
        hole.MappingMode = CompositionMappingMode.Absolute;
        hole.EllipseCenter = new Vector2(size.X + OutRight - radius, size.Y + OutBottom - radius);
        hole.EllipseRadius = new Vector2(reach, reach);
        // A soft edge one epx wide, as a drawn circle has.
        hole.ColorStops.Add(compositor.CreateColorGradientStop((radius - 0.5f) / reach, Colors.Transparent));
        hole.ColorStops.Add(compositor.CreateColorGradientStop((radius + 0.5f) / reach, Colors.White));

        var brush = compositor.CreateMaskBrush();
        brush.Source = compositor.CreateSurfaceBrush(surface);
        brush.Mask = hole;
        var sprite = compositor.CreateSpriteVisual();
        sprite.Size = size;
        sprite.Brush = brush;
        ElementCompositionPreview.SetElementChildVisual(host, sprite);
        picture.Opacity = 0;
    }
}
