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

    /// <summary>
    /// Someone else's bubble: 8 epx from the edge, or in a group 48, where the sender's 28 epx photo
    /// sits at 8 with the tail's 7 and a little air before the bubble, as on Android (C3c, UX-CHAT-60).
    /// </summary>
    public static Thickness TheirsPadding(bool senderColumn) => new(senderColumn ? SenderColumn : 8, 0, 56, 0);

    /// <summary>The sender's photo, pulled back into that space from the bubble's left.</summary>
    public static Thickness SenderPhotoMargin => new(8 - SenderColumn, 0, 0, 0);

    private const double SenderColumn = 48;

    public static CornerRadius Corners(bool mine, bool startsRun, bool endsRun, bool frameless)
    {
        // A picture without a frame has no tail, so its top corner stays round.
        var top = startsRun ? (frameless ? Round : 0) : Joined;
        var bottom = endsRun ? Round : Joined;
        return mine ? new CornerRadius(Round, top, bottom, Round) : new CornerRadius(top, Round, Round, bottom);
    }

    /// <summary>Space inside the bubble; none around a picture that is its own bubble (UX-CHAT-37).</summary>
    /// <summary>A bubble alone in its run, as the typing bubble is (UX-CHAT-105).</summary>
    public static CornerRadius Lone => Corners(false, true, true, false);

    public static Thickness TheirsInside => Inside(false);

    public static Thickness Inside(bool frameless) => frameless ? new Thickness(0) : new Thickness(8, 6, 8, 6);

    /// <summary>
    /// A received voice note's time ends under the waveform's end, left of the photo (UX-CHAT-56): the
    /// photo's 44 epx, 6 between, and the bars' 9 epx inset.
    /// </summary>
    public static Thickness TheirVoiceTime(bool voice) => new(0, 0, voice ? 59 : 0, 0);

    /// <summary>
    /// In a bubble with a frame, a picture, a document's card or a link's preview reaches to 4 epx of
    /// its edges, as on the phone (C3a test), while words keep the 8 epx inside.
    /// </summary>
    public static Thickness PictureInset(bool frameless) => frameless ? new Thickness(0) : new Thickness(-4, -2, -4, 0);

    /// <summary>The corners inside the bubble's: its 8 less the 4 of the inset.</summary>
    public static CornerRadius Picture(bool mine, bool startsRun, bool endsRun, bool frameless) =>
        frameless ? Corners(mine, startsRun, endsRun, frameless) : new CornerRadius(Joined);
}
