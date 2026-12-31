using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using People.Views;

namespace People.AppTests;

/// <summary>
/// The bubbles' line in each theme (UX-COLOR-11): none in Light and Dark, 1 epx for both bubbles in a
/// contrast theme, as in Phone Link (d14 test). Drawn in this app's own window with RenderTargetBitmap,
/// never a screen capture. A contrast theme itself is a Windows setting the tests don't change, so the
/// contrast part reads the theme dictionary; switching between Aquatic, Desert, Night sky and Dusk
/// stays in the manual test steps.
/// </summary>
[TestClass]
public sealed class BubbleThemeTests
{
    private const int Side = 40;

    [UITestMethod]
    public void BothBubbles_HaveOneLine_OnlyInAContrastTheme()
    {
        var shared = new EngineBubbleShared();
        foreach (var theme in new[] { "Default", "Light" })
        {
            var dictionary = (ResourceDictionary)shared.ThemeDictionaries[theme];
            Assert.AreEqual(new Thickness(0), dictionary["EngineMyBubbleLine"], theme);
            Assert.AreEqual(new Thickness(0), dictionary["EngineTheirBubbleLine"], theme);
        }
        var contrast = (ResourceDictionary)shared.ThemeDictionaries["HighContrast"];
        Assert.AreEqual(new Thickness(1), contrast["EngineMyBubbleLine"], "d14 test: the user's own had 2 epx");
        Assert.AreEqual(new Thickness(1), contrast["EngineTheirBubbleLine"]);
    }

    [UITestMethod]
    [DataRow(ElementTheme.Light)]
    [DataRow(ElementTheme.Dark)]
    public async Task ABubble_InLightAndDark_DrawsNoLine(ElementTheme theme)
    {
        var fill = Color(0x20, 0x80, 0x40);
        var bubble = new Border
        {
            Width = Side,
            Height = Side,
            Background = new SolidColorBrush(fill),
            RequestedTheme = theme,
        };
        // The theme's own dictionary, as {ThemeResource} picks it: "Default" is Dark's.
        var dictionary = (ResourceDictionary)new EngineBubbleShared().ThemeDictionaries[theme == ElementTheme.Light ? "Light" : "Default"];
        bubble.BorderThickness = (Thickness)dictionary["EngineMyBubbleLine"];
        bubble.BorderBrush = (Brush)dictionary["EngineBubbleLineBrush"];

        var (pixels, side) = await DrawAsync(bubble);
        int Index(int x, int y) => y * side + x;

        // The edge and the middle are the bubble's own colour: no line drawn around it.
        Assert.AreEqual(pixels[Index(side / 2, side / 2)], pixels[Index(0, side / 2)], $"{theme}: left edge");
        Assert.AreEqual(pixels[Index(side / 2, side / 2)], pixels[Index(side / 2, 0)], $"{theme}: top edge");
    }

    private static Windows.UI.Color Color(byte r, byte g, byte b) => ColorHelper.FromArgb(255, r, g, b);

    /// <summary>
    /// Puts <paramref name="element"/> alone in the test window and reads its pixels (BGRA, one uint each),
    /// at the screen's scale (40 epx are 50 pixels at 125 %); with the side in pixels.
    /// </summary>
    private static async Task<(uint[] Pixels, int Side)> DrawAsync(FrameworkElement element)
    {
        var window = UnitTestApp.TestWindow ?? throw new InvalidOperationException("The test window isn't open.");
        window.Content = new Grid { Children = { element }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var bytes = (await bitmap.GetPixelsAsync()).ToArray();
        var pixels = new uint[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, pixels, 0, bytes.Length);
        var side = (int)Math.Round(Side * element.XamlRoot.RasterizationScale);
        Assert.AreEqual(side, bitmap.PixelWidth, "drawn at the screen's scale");
        Assert.HasCount(side * side, pixels);
        return (pixels, side);
    }
}