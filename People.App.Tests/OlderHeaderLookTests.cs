using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace People.AppTests;

/// <summary>
/// The top of a chat in e3 (plan-09 E3, UX-CHAT-45): the "Get older messages from your phone" button and
/// the quiet line under it, as <c>EngineConversationView.xaml</c>'s list header has them, drawn in Light
/// and Dark and at a narrow window's width. A copy of the header's markup with its theme resources, drawn
/// with RenderTargetBitmap in this app's own window, never a screen capture. The pictures go to the temp
/// folder for a look (no names or messages in them: the texts are the app's own).
/// </summary>
[TestClass]
public sealed class OlderHeaderLookTests
{
    private const string Button = "Get older messages from your phone";
    private const string Line = "Use WhatsApp on your phone to see older messages.";

    /// <summary>The header's markup, with {ThemeResource} so that the element's own theme picks the brushes.</summary>
    private static StackPanel Header(ElementTheme theme, double width) => (StackPanel)XamlReader.Load($"""
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="{width}" RequestedTheme="{theme}"
                    Background="{"{"}ThemeResource SolidBackgroundFillColorBaseBrush{"}"}" Padding="8,0,8,12">
            <HyperlinkButton Content="{Button}" HorizontalAlignment="Center" Margin="0,8,0,0" />
            <Border HorizontalAlignment="Center" Margin="0,12,0,4" Padding="12,4" CornerRadius="12"
                    Background="{"{"}ThemeResource AcrylicInAppFillColorDefaultBrush{"}"}"
                    BorderBrush="{"{"}ThemeResource CardStrokeColorDefaultBrush{"}"}" BorderThickness="1">
                <TextBlock Text="{Line}" FontSize="12" FontWeight="SemiBold" TextWrapping="Wrap" TextAlignment="Center"
                           Foreground="{"{"}ThemeResource TextFillColorSecondaryBrush{"}"}" />
            </Border>
        </StackPanel>
        """);

    [UITestMethod]
    [DataRow(ElementTheme.Light, 640)]
    [DataRow(ElementTheme.Dark, 640)]
    [DataRow(ElementTheme.Dark, 300)]
    public async Task TheButtonAndTheLine_FitAndWrapInsteadOfClipping(ElementTheme theme, int width)
    {
        var header = Header(theme, width);
        var window = UnitTestApp.TestWindow ?? throw new InvalidOperationException("The test window isn't open.");
        window.Content = new Grid { Children = { header }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        header.UpdateLayout();
        var line = (TextBlock)((Border)header.Children[1]).Child;
        var button = (HyperlinkButton)header.Children[0];

        Assert.IsLessThanOrEqualTo(width - 16, button.ActualWidth, "the button fits the list's width");
        Assert.IsLessThanOrEqualTo(width - 16 - 26, line.ActualWidth, "the line stays inside its pill");
        // Layout rounding takes up to half a pixel off.
        Assert.IsGreaterThanOrEqualTo(line.DesiredSize.Height - 0.5, line.ActualHeight, "nothing is cut off");
        if (width < 400) Assert.IsGreaterThan(20, line.ActualHeight, "narrow: the line wraps to two");

        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(header);
        Assert.IsGreaterThan(0, bitmap.PixelWidth);
        await SaveAsync(bitmap, $"people-e3-older-header-{theme}-{width}.png");
    }

    private static async Task SaveAsync(RenderTargetBitmap bitmap, string name)
    {
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetTempPath());
        var file = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        var dpi = 96 * UnitTestApp.TestWindow!.Content.XamlRoot.RasterizationScale;
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, dpi, dpi, pixels);
        await encoder.FlushAsync();
    }
}
