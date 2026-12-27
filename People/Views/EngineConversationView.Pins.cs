using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using People.Core.Engine;
using People.Helpers;
using People.ViewModels.Engine;

namespace People.Views;

/// <summary>
/// The pinned bar and the edit layer, the view's part (plan-09 D2b): a click on the bar goes to the
/// pinned message and the bar shows the next pin; its menu unpins the shown one. While a message is
/// edited, the blurred layer over the list fades in (UX-CHAT-43), at once with animations off.
/// </summary>
public sealed partial class EngineConversationView
{
    /// <summary>The bar's marks: the shown pin's filled, the others faint. x:Bind calls it.</summary>
    public static double PinMarkOpacity(bool shown) => shown ? 1 : 0.35;

    private void PinBar_Click(object sender, RoutedEventArgs e) => _ = ViewModel.GoToPinAsync();

    private void PinBarUnpin_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ShownPin is var pin and > 0) _ = ViewModel.UnpinAsync(pin);
    }

    /// <summary>A jump is on its way: no older pages load meanwhile, which would move the list under it.</summary>
    private bool _jumping;
    private RowFlash? _flash;

    /// <summary>A click on a bubble's quote: the list goes to the message it answers.</summary>
    internal void Quote_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        e.Handled = true;
        _ = ViewModel.GoToQuotedAsync(item);
    }

    /// <summary>
    /// The pinned or quoted message is in the list, however far back it was (the view model read back to
    /// it in one go): the list goes there at once, with it in the middle, then again once its neighbours are
    /// laid out, as an opening chat does. The band shows where it landed (UX-CHAT-113), and the message
    /// takes focus, so Narrator reads it.
    /// </summary>
    private void OnMessageShown(object? sender, MessageItemViewModel item)
    {
        _jumping = true;
        MessagesList.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            CentreOn(item);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _jumping = false;
                if (CentreOn(item) is not { } container) return;
                (_flash ??= new RowFlash(DispatcherQueue)).Show(MessagesList, container, Accent());
                container.Focus(FocusState.Programmatic);
                UpdateAtBottom();
                DownloadInView();
            });
        });
    }

    /// <summary>Puts the message in the middle of the list, without animation; its container, once made.</summary>
    private ListViewItem? CentreOn(MessageItemViewModel item)
    {
        if (MessagesList.ContainerFromItem(item) is not ListViewItem container) return null;
        container.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
        return container;
    }

    /// <summary>The app's accent as the chat shows it (ThemeService's AppAccentBrush).</summary>
    private Windows.UI.Color Accent() =>
        Application.Current.Resources.TryGetValue("AppAccentBrush", out var brush) && brush is Microsoft.UI.Xaml.Media.SolidColorBrush solid
            ? solid.Color
            : (Windows.UI.Color)Application.Current.Resources["SystemAccentColor"];

    public string EditBarName(MessageRow? editing) =>
        editing is null ? string.Empty : AppStrings.Format("EngineEditBarName", editing.Text ?? string.Empty);

    public string EditBarWords(MessageRow? editing) => editing?.Text ?? string.Empty;

    private void EditLayer_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not UIElement layer || !_uiSettings.AnimationsEnabled) return;
        // WinUI's fast control animation time; its resource is a Duration or its text, by version.
        object? value = null;
        try
        {
            // The indexer looks in the merged dictionaries too, where WinUI keeps it.
            value = Application.Current.Resources["ControlFastAnimationDuration"];
        }
        catch (System.Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Collections.Generic.KeyNotFoundException)
        {
        }
        var time = value switch
        {
            Duration duration when duration.HasTimeSpan => duration.TimeSpan,
            System.TimeSpan span => span,
            string text when System.TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => System.TimeSpan.FromMilliseconds(167),
        };
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(time) };
        Storyboard.SetTarget(fade, layer);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        story.Begin();
    }
}
