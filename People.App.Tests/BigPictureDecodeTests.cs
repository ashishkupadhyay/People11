using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using People.Helpers;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace People.AppTests;

/// <summary>
/// How long a very large picture takes to show in a bubble and the viewer, and what it costs in memory
/// (d17: a 6000x3375 photo of 5.8 MB took 1.75 to 2.1 s at every decode size, and private bytes stood at
/// 240 to 295 MB). Made-up pictures written here, shown through <see cref="EnginePicture"/> as the chat
/// shows them, in this app's own window. A measuring tool: the numbers go to the temp folder
/// (<c>people-e4-big-pictures.txt</c>); the asserts only check that every picture showed.
/// </summary>
[TestClass]
public sealed class BigPictureDecodeTests
{
    private const uint Width = 6000;
    private const uint Height = 3375;

    [UITestMethod]
    [DataRow("jpeg")]
    [DataRow("png")]
    public async Task ABigPicture_ShowsInBubblesAndTheViewer_MeasuredTimeAndMemory(string format)
    {
        var path = await MakeAsync(format);
        var window = UnitTestApp.TestWindow ?? throw new InvalidOperationException("The test window isn't open.");
        var panel = new StackPanel();
        window.Content = new ScrollViewer { Content = panel };
        var report = new List<string> { $"{format} {Width}x{Height}, {new FileInfo(path).Length / 1024} KB" };

        Collect();
        var before = Private();
        report.Add(await ShowAsync(panel, path, [260], "one bubble"));
        report.Add(await ShowAsync(panel, path, [260, 260, 260, 260, 260, 260], "six bubbles at once"));
        report.Add(await ShowAsync(panel, path, [-1920], "the viewer at 1920 px"));
        report.Add(await ShowAsync(panel, path, [0], "the viewer at full size"));
        Collect();
        report.Add($"private bytes: before {before} MB, after all were released {Private()} MB");

        await File.AppendAllLinesAsync(Path.Combine(Path.GetTempPath(), "people-e4-big-pictures.txt"), report.Append(string.Empty));
    }

    /// <summary>Shows the picture in one Image per width, all at once; the time until the last showed.</summary>
    private static async Task<string> ShowAsync(StackPanel panel, string path, int[] widths, string what)
    {
        panel.Children.Clear();
        Collect();
        var start = Private();
        var images = widths.Select(width =>
        {
            var image = new Image { Width = width > 0 ? width : 800, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
            EnginePicture.SetDecodeWidth(image, width);
            return image;
        }).ToList();
        // The paths are set at once, before the images' Loaded, as x:Bind sets them on a bubble being made.
        foreach (var image in images) panel.Children.Add(image);
        panel.UpdateLayout();

        var clock = Stopwatch.StartNew();
        foreach (var image in images) EnginePicture.SetPath(image, path);
        long peak = start;
        while (!images.All(Shown) && clock.ElapsedMilliseconds < 30_000)
        {
            await Task.Delay(10);
            peak = Math.Max(peak, Private());
        }
        var shown = clock.ElapsedMilliseconds;
        Assert.IsTrue(images.All(Shown), $"{what}: every picture showed; shown {images.Count(Shown)}, without a picture {images.Count(i => i.Source is null)}, "
            + $"loaded {images.Count(i => i.IsLoaded)}, of {images.Count}");
        var held = Private();
        var decoded = ((BitmapImage)images[0].Source).DecodePixelWidth;

        // Leaving the tree releases the picture by hand (EnginePicture's Unloaded): what that frees without a
        // collection, 10 s later, and what a collection frees after it (the coordinator's question of 1 Jan).
        panel.Children.Clear();
        images.Clear();
        await Task.Delay(10_000);
        var later = Private();
        Collect();
        await Task.Delay(1000);
        return $"{what}: shown in {shown} ms (decode width {decoded}); private bytes {start} MB before, peak {peak}, {held} while shown, {later} 10 s after they left with no collection, {Private()} after a collection";
    }

    private static bool Shown(Image image) => image.Source is BitmapImage { PixelWidth: > 0 };

    private static long Private()
    {
        using var process = Process.GetCurrentProcess();
        return process.PrivateMemorySize64 / (1024 * 1024);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>A picture with detail in it, so that its file is about as large as a camera's.</summary>
    private static async Task<string> MakeAsync(string format)
    {
        var name = $"people-e4-big-picture.{format}";
        var file = Path.Combine(Path.GetTempPath(), name);
        if (File.Exists(file)) return file;
        var pixels = new byte[Width * Height * 4];
        var random = new Random(7);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = (y * (int)Width + x) * 4;
                var noise = random.Next(48);
                pixels[i] = (byte)((x * 255 / Width + noise) & 0xFF);
                pixels[i + 1] = (byte)((y * 255 / Height + noise) & 0xFF);
                pixels[i + 2] = (byte)(((x ^ y) & 0x7F) + noise);
                pixels[i + 3] = 255;
            }
        }
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetTempPath());
        var created = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
        using (var stream = await created.OpenAsync(FileAccessMode.ReadWrite))
        {
            var encoder = await BitmapEncoder.CreateAsync(format == "png" ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, Width, Height, 96, 96, pixels);
            await encoder.FlushAsync();
        }
        return file;
    }
}
