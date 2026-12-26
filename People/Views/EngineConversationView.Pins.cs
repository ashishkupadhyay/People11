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

    /// <summary>The pinned message is in the list: it scrolls into view and takes focus, so Narrator reads it.</summary>
    private void OnMessageShown(object? sender, MessageItemViewModel item)
    {
        MessagesList.ScrollIntoView(item, ScrollIntoViewAlignment.Default);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (MessagesList.ContainerFromItem(item) is ListViewItem container) container.Focus(FocusState.Programmatic);
        });
    }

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
