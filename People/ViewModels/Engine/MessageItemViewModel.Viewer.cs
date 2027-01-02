using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace People.ViewModels.Engine;

/// <summary>
/// The item in the viewer (plan-09 C3a; d17 test: a large photo showed nothing for 1 to 2 s): its
/// picture is decoded only while it is shown or next to the one shown, at the size it fills in the
/// viewer's box in physical pixels, never larger than the file, and larger only as the user zooms in.
/// Under it the viewer shows the bubble's own decode of the same file at once.
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>The box before the viewer says its own: a 1080p screen's longer side (plan C3 budget: 3 pictures, about 25 MB).</summary>
    private const double ViewerSide = 1920;

    /// <summary>The file's sides, as the core read them; none when not known.</summary>
    private (long Width, long Height) _mediaSides;

    /// <summary>The width the picture fills the viewer's box at, zoom 1, in physical pixels.</summary>
    private double _viewerFit;

    /// <summary>The picture in the viewer, only while it is shown or next to the one shown.</summary>
    [ObservableProperty] public partial string? ViewerPath { get; private set; }

    /// <summary>The viewer's decode width, in physical pixels (negative for <c>EnginePicture</c>).</summary>
    [ObservableProperty] public partial int ViewerDecodeWidth { get; private set; } = -(int)ViewerSide;

    /// <summary>
    /// The viewer shows this item or one next to it, in a box of <paramref name="width"/> by
    /// <paramref name="height"/> physical pixels: only then is its full picture decoded, to fill that box. One
    /// already near keeps its decode, a zoomed one too.
    /// </summary>
    public void SetNear(bool near, double width = ViewerSide, double height = ViewerSide)
    {
        var was = _near;
        _near = near;
        if (near && !was)
        {
            _viewerFit = Fit(width, height);
            ViewerDecodeWidth = -(int)Math.Max(1, Math.Round(_viewerFit));
        }
        ViewerPath = near ? SharpPath : null;
    }

    /// <summary>
    /// The user zoomed to <paramref name="factor"/>: the picture is decoded as large as it now shows, up to
    /// the file's own size; zooming out keeps the larger decode until the picture leaves the viewer.
    /// </summary>
    public void ZoomViewer(double factor)
    {
        if (!_near || factor <= 1.01 || _viewerFit <= 0) return;
        var most = _mediaSides.Width > 0 ? _mediaSides.Width : double.MaxValue;
        var wanted = (int)Math.Round(Math.Min(most, _viewerFit * factor));
        if (wanted > -ViewerDecodeWidth) ViewerDecodeWidth = -wanted;
    }

    /// <summary>The picture's width when it fits the box whole, never more than the file's own.</summary>
    private double Fit(double width, double height)
    {
        if (width <= 0 || height <= 0) return ViewerSide;
        if (_mediaSides is not { Width: > 0, Height: > 0 } sides) return width;
        return Math.Min(sides.Width, Math.Min(width, height * sides.Width / sides.Height));
    }
}
