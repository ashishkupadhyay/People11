using Microsoft.UI.Xaml;

namespace People.Helpers;

/// <summary>
/// The shapes of an open chat's bubbles for <c>x:Bind</c> (plan-09 C2), so the item view model
/// keeps to plain values (ARCH-LAYER-02). A run's first bubble gives its sender's top corner to the
/// tail; the joined sides of a run are tighter (UX-CHAT-15, UX-CHAT-36).
/// </summary>
public static class EngineBubbleShape
{
    private const double Round = 8;  // OverlayCornerRadius
    private const double Joined = 4; // ControlCornerRadius

    public static Thickness Gap(double top) => new(0, top, 0, 0);

    public static CornerRadius Corners(bool mine, bool startsRun, bool endsRun, bool frameless)
    {
        // A picture without a frame has no tail, so its top corner stays round.
        var top = startsRun ? (frameless ? Round : 0) : Joined;
        var bottom = endsRun ? Round : Joined;
        return mine ? new CornerRadius(Round, top, bottom, Round) : new CornerRadius(top, Round, Round, bottom);
    }

    /// <summary>Space inside the bubble; none around a picture that is its own bubble (UX-CHAT-37).</summary>
    public static Thickness Inside(bool frameless) => frameless ? new Thickness(0) : new Thickness(8, 6, 8, 6);

    /// <summary>
    /// In a bubble with a frame, a picture, a document's card or a link's preview reaches to 4 epx of
    /// its edges, as on the phone (C3a test), while words keep the 8 epx inside.
    /// </summary>
    public static Thickness PictureInset(bool frameless) => frameless ? new Thickness(0) : new Thickness(-4, -2, -4, 0);

    /// <summary>The corners inside the bubble's: its 8 less the 4 of the inset.</summary>
    public static CornerRadius Picture(bool mine, bool startsRun, bool endsRun, bool frameless) =>
        frameless ? Corners(mine, startsRun, endsRun, frameless) : new CornerRadius(Joined);
}
