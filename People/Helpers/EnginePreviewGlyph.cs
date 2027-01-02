using Microsoft.UI.Xaml;

namespace People.Helpers;

/// <summary>
/// The sender before a chat row's preview icon and words (UX-CHAT-62). The icon itself is a People Icons
/// glyph from the row (<c>ChatItemViewModel.PreviewIcon</c>), placed by eye on the text's line (C3c
/// retest: as a run of the symbol font it sat too high). Narrator reads the row's own name (UX-A11Y-04).
/// </summary>
public static class EnginePreviewGlyph
{
    /// <summary>"You:" without the space the format ends with: the icon or the words keep their own gap.</summary>
    public static string Sender(string sender) => sender.TrimEnd();

    /// <summary>
    /// How wide the sender may be. A reaction line's first part holds the name, the emoji and "to", which
    /// 160 epx cut after a long name (d17 test: the emoji didn't show); the words reacted to come after it.
    /// </summary>
    public static double SenderWidth(bool reactionLine) => reactionLine ? 240 : 160;

    /// <summary>The gap after the sender: none after a reaction line's opening quote (C4 retest 2).</summary>
    public static Thickness SenderMargin(bool reactionLine) => reactionLine ? new Thickness(0) : new Thickness(0, 0, 4, 0);
}