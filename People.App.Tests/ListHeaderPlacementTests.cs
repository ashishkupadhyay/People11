using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace People.AppTests;

/// <summary>
/// d17 test: in a short chat the older-messages pill sat at the top of the list with empty space under it,
/// while the messages sat at the bottom (the inverted list's <c>ItemsStackPanel VerticalAlignment="Bottom"</c>).
/// This lays out a list like <c>EngineConversationView</c>'s, with a header and three short items, and measures
/// the gap between the header and the first item as it is and with the list's <c>ItemsPresenter</c> at the
/// bottom too. Numbers go to <c>%TEMP%\people-e4-list-header.txt</c>.
/// </summary>
[TestClass]
public sealed class ListHeaderPlacementTests
{
    private static ListView List() => (ListView)XamlReader.Load("""
        <ListView xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="400" Height="600" SelectionMode="None" Padding="8,0,8,12">
            <ListView.ItemsPanel>
                <ItemsPanelTemplate>
                    <ItemsStackPanel VerticalAlignment="Bottom" ItemsUpdatingScrollMode="KeepLastItemInView" CacheLength="1" />
                </ItemsPanelTemplate>
            </ListView.ItemsPanel>
            <ListView.Header>
                <Border Height="32" Width="200" />
            </ListView.Header>
        </ListView>
        """);

    [UITestMethod]
    [DataRow(3)]
    [DataRow(100)]
    public async Task TheHeader_SitsAboveTheFirstItem_WithThePresenterAtTheBottom(int items)
    {
        var window = UnitTestApp.TestWindow ?? throw new InvalidOperationException("The test window isn't open.");
        var list = List();
        for (var i = 0; i < items; i++) list.Items.Add(new Border { Height = 40, Width = 300 });
        window.Content = new Grid { Children = { list }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        await Settle(list);
        var before = Gap(list);

        var presenter = Find<ItemsPresenter>(list) ?? throw new InvalidOperationException("No ItemsPresenter.");
        presenter.VerticalAlignment = VerticalAlignment.Bottom;
        await Settle(list);
        var after = Gap(list);
        var scroller = Find<ScrollViewer>(list)!;

        File.AppendAllText(Path.Combine(Path.GetTempPath(), "people-e4-list-header.txt"),
            $"{DateTime.UtcNow:O} items={items} gap as it is={before:F0} with the presenter at the bottom={after:F0} extent={scroller.ExtentHeight:F0} viewport={scroller.ViewportHeight:F0} offset={scroller.VerticalOffset:F0}{Environment.NewLine}");

        if (items <= 3) Assert.IsLessThan(8.0, after, "short: the header sits right above the first item");
        else Assert.IsGreaterThanOrEqualTo(items * 40.0, scroller.ExtentHeight, "long: the list still scrolls its whole length");
    }

    private static async Task Settle(FrameworkElement element)
    {
        element.UpdateLayout();
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(50);
            element.UpdateLayout();
        }
    }

    /// <summary>From the header's bottom to the first item's top, in the list's pixels; negative when none shows.</summary>
    private static double Gap(ListView list)
    {
        if (list.Header is not FrameworkElement header || list.ContainerFromIndex(0) is not FrameworkElement first) return -1;
        var headerBottom = header.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, header.ActualHeight)).Y;
        var firstTop = first.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        return firstTop - headerBottom;
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Find<T>(child) is { } deeper) return deeper;
        }
        return null;
    }
}
