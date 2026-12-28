using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using People.Core.Engine;

namespace People.Helpers;

/// <summary>
/// The font that draws a text spot's kind icon (the chat list's preview, a quote, the pinned bar): People
/// Icons, but Segoe Fluent Icons for the glyphs it has (<see cref="SegoeGlyphs"/>, UX-ICON-05). Both are
/// the app's own resources, read once.
/// </summary>
public static class IconFont
{
    private static FontFamily? _people;
    private static FontFamily? _segoe;

    public static FontFamily Of(string glyph) => SegoeGlyphs.IsSegoe(glyph)
        ? _segoe ??= (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"]
        : _people ??= (FontFamily)Application.Current.Resources["PeopleIconsFontFamily"];
}
