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
/// conversation's whole width, as the pin bar, and as tall as the row's content with the same space
/// above and below it, behind the bubble; held a moment and then faded out on the compositor, as on
/// Android after a click on a pinned message or a quote. One at a time; with Windows' animation effects
/// off the band shows for the same time and goes at once.
/// </summary>
/// <remarks>
/// It is drawn on a layer of its own just behind the list, in the list's place, and follows the list's
/// scrolling on the compositor (the ScrollViewer's manipulation property set), so nothing in the list
/// clips it. Joined-build test: drawn inside the row (on its presenter's backplate) it was cut to the
/// row's insets, 12 epx in from each side, and sat higher than the bubble, 5.6 epx above and 2.4 short
/// below (measured the same in a test list). Not the container's Background either: the list's item
/// presenter draws no brush set there (D2b retest). The list's background is clear, so the layer shows.
/// </remarks>
internal sealed class RowFlash
{
    /// <summary>How long the band stays at full strength, then how long it fades.</summary>
    private static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(1200);
    /// <summary>The band's strength: the accent at this alpha over the chat's background.</summary>
    private const byte Alpha = 0x4D;
    /// <summary>The most space above and below the row's content, in epx; less where the gap to a neighbour is smaller.</summary>
    private const double MaxPad = 6;

    private readonly UISettings _uiSettings = new();
    private readonly DispatcherQueueTimer _timer;
    private ListViewBase? _list;
    private ScrollViewer? _scroller;
    private Canvas? _layer;
    private ContainerVisual? _clip;
    private ListViewItem? _row;
    private SpriteVisual? _band;
    private ExpressionAnimation? _follow;

    public RowFlash(DispatcherQueue dispatcher)
    {
        _timer = dispatcher.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Clear();
    }

    /// <summary>Puts the band behind <paramref name="row"/> of <paramref name="list"/> in <paramref name="accent"/>.</summary>
    public void Show(ListViewBase list, ListViewItem row, Color accent)
    {
        Clear();
        if (!Layer(list)) return;
        var compositor = _clip!.Compositor;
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
        _clip.Children.InsertAtTop(band);
        _row = row;
        _band = band;
        Place();
        // While the list settles (pictures arriving, a neighbour's size), the band follows the row.
        row.SizeChanged += Row_SizeChanged;
        list.SizeChanged += Row_SizeChanged;
        _timer.Interval = Hold + Fade;
        _timer.Start();
    }

    /// <summary>
    /// The band's layer: a Canvas just behind the list, in its cell, made once, with a clipping visual the
    /// Canvas's size, so the band never shows outside the list. False if the list isn't in a Grid or has no
    /// ScrollViewer yet.
    /// </summary>
    private bool Layer(ListViewBase list)
    {
        if (ReferenceEquals(list, _list) && _layer is not null && _scroller is not null) return true;
        if (VisualTreeHelper.GetParent(list) is not Grid parent || FindScroller(list) is not { } scroller) return false;
        var layer = new Canvas { IsHitTestVisible = false, Margin = list.Margin };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(layer, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Grid.SetRow(layer, Grid.GetRow(list));
        Grid.SetColumn(layer, Grid.GetColumn(list));
        Grid.SetRowSpan(layer, Grid.GetRowSpan(list));
        Grid.SetColumnSpan(layer, Grid.GetColumnSpan(list));
        parent.Children.Insert(parent.Children.IndexOf(list), layer);
        var compositor = ElementCompositionPreview.GetElementVisual(layer).Compositor;
        var clip = compositor.CreateContainerVisual();
        clip.RelativeSizeAdjustment = Vector2.One;
        clip.Clip = compositor.CreateInsetClip();
        ElementCompositionPreview.SetElementChildVisual(layer, clip);
        _list = list;
        _scroller = scroller;
        _layer = layer;
        _clip = clip;
        _follow = null;
        return true;
    }

    private void Row_SizeChanged(object sender, SizeChangedEventArgs e) => Place();

    /// <summary>
    /// The band's place: from the list's left edge to its right one, and the row's content (its
    /// template's root, below its top gap) with the same space above and below, no more than the gap
    /// above it and the gap to the row below, so it never reaches another bubble. Its height in the list
    /// follows the scrolling on the compositor.
    /// </summary>
    private void Place()
    {
        if (_row is not { } row || _band is not { } band || _list is not { } list || _scroller is not { } scroller || _layer is not { } layer) return;
        if (row.ContentTemplateRoot is not FrameworkElement content || content.ActualHeight <= 0) return;
        try
        {
            var listAt = list.TransformToVisual(layer).TransformPoint(default);
            var rowAt = row.TransformToVisual(list).TransformPoint(default);
            var contentAt = content.TransformToVisual(list).TransformPoint(default);
            var above = Math.Max(0, contentAt.Y - rowAt.Y);
            var below = GapBelow(list, row, contentAt.Y + content.ActualHeight);
            var pad = Math.Min(MaxPad, Math.Min(above, below));
            band.Size = new Vector2((float)list.ActualWidth, (float)(content.ActualHeight + 2 * pad));
            // Its top in the scrolled content; Translation.Y is minus the offset, also while a finger or
            // the wheel moves the list.
            var top = listAt.Y + contentAt.Y - pad + scroller.VerticalOffset;
            if (_follow is null)
            {
                _follow = band.Compositor.CreateExpressionAnimation("Vector3(x, top + s.Translation.Y, 0)");
                _follow.SetReferenceParameter("s", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scroller));
            }
            _follow.SetScalarParameter("x", (float)listAt.X);
            _follow.SetScalarParameter("top", (float)top);
            band.StartAnimation(nameof(Visual.Offset), _follow);
        }
        catch (ArgumentException)
        {
            // Not in the tree any more (the row was recycled meanwhile): Recycled clears it.
        }
    }

    /// <summary>The space from <paramref name="bottom"/> to the next row's content below, or the most if there is none.</summary>
    private static double GapBelow(ListViewBase list, ListViewItem row, double bottom)
    {
        var index = list.IndexFromContainer(row);
        var best = double.MaxValue;
        foreach (var next in new[] { index - 1, index + 1 })
        {
            if (next < 0 || list.ContainerFromIndex(next) is not ListViewItem { ContentTemplateRoot: FrameworkElement content } || content.ActualHeight <= 0) continue;
            var top = content.TransformToVisual(list).TransformPoint(default).Y;
            if (top >= bottom - 0.5) best = Math.Min(best, top - bottom);
        }
        return best == double.MaxValue ? MaxPad : Math.Max(0, best);
    }

    /// <summary>The row goes to another message: the band leaves with the one it was for.</summary>
    public void Recycled(ListViewItem row)
    {
        if (ReferenceEquals(row, _row)) Clear();
    }

    public void Clear()
    {
        _timer.Stop();
        if (_row is { } row) row.SizeChanged -= Row_SizeChanged;
        if (_list is { } list) list.SizeChanged -= Row_SizeChanged;
        if (_band is { } band)
        {
            band.StopAnimation(nameof(Visual.Offset));
            _clip?.Children.Remove(band);
            band.Brush?.Dispose();
            band.Dispose();
        }
        _row = null;
        _band = null;
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller) return scroller;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }
}
