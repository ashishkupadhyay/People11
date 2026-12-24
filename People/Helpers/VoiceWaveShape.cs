using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace People.Helpers;

/// <summary>
/// A voice note's waveform as one <see cref="Path"/>: a line with round ends for each bar, 2 epx wide
/// and 3 epx apart, centred on the path's height (UX-CHAT-56, PERF-LIST-04). It replaced a list of 64
/// rectangles, drawn twice for the played part: the speed recording of 2026-12-24 measured 50 to 86 ms
/// for those lists in one voice note's first layout, most of its bubble's 100 to 110 ms. In a harness
/// (30 runs, three times) the lists took 17 to 19 ms at the median and this 1.3 to 1.5 ms.
/// </summary>
public static class VoiceWaveShape
{
    /// <summary>A bar's width; the round ends add half of it at the top and the bottom.</summary>
    public const double BarWidth = 2;

    public const double Pitch = 3;

    public static readonly DependencyProperty BarsProperty =
        DependencyProperty.RegisterAttached("Bars", typeof(double[]), typeof(VoiceWaveShape), new PropertyMetadata(null, OnBarsChanged));

    public static double[]? GetBars(DependencyObject element) => (double[]?)element.GetValue(BarsProperty);

    public static void SetBars(DependencyObject element, double[]? value) => element.SetValue(BarsProperty, value);

    private static void OnBarsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Path path) return;
        path.StrokeThickness = BarWidth;
        path.StrokeStartLineCap = PenLineCap.Round;
        path.StrokeEndLineCap = PenLineCap.Round;
        // A new geometry each time: one geometry can't be shared by the waveform and its played copy.
        path.Data = Geometry(e.NewValue as double[], path.Height);
    }

    /// <summary>
    /// The bars as path markup, read by XAML itself: building the geometry from 128 figure and segment
    /// objects in C# made 3 runs in 30 take 50 to 90 ms in the harness; the markup's slowest was 8 ms.
    /// </summary>
    private static Geometry? Geometry(double[]? bars, double height)
    {
        if (bars is not { Length: > 0 }) return null;
        return (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Markup(bars, height));
    }

    /// <summary>"M1,10.5 L1,13.5 M4,…": one move and one line for each bar.</summary>
    internal static string Markup(double[] bars, double height)
    {
        var middle = double.IsNaN(height) ? People.Core.Engine.VoiceWave.HighestBar / 2 : height / 2;
        var text = new System.Text.StringBuilder(bars.Length * 24);
        for (var i = 0; i < bars.Length; i++)
        {
            var x = i * Pitch + BarWidth / 2;
            var half = System.Math.Max(bars[i] - BarWidth, 0) / 2;
            text.Append(System.FormattableString.Invariant($"M{x:0.##},{middle - half:0.##} L{x:0.##},{middle + half:0.##} "));
        }
        return text.ToString();
    }
}
