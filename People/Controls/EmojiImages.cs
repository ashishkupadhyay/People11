using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace People.Controls;

/// <summary>
/// The full reaction panel's emoji as pictures (joined-build test, UX-CHAT-109, PERF-MEM-04). Windows
/// draws a colour emoji slowly the first time in each process (about 30 ms each at 125 %), so the panel's
/// first open and each new category stalled after every start, and its memory rose to about 200 MB.
/// Here XAML itself draws the panel's emoji once, a few at a time between frames, into one picture
/// (RenderTargetBitmap: the same font and the same drawing; a test window found every emoji
/// pixel-identical to its TextBlock). The picture is kept in People's local cache folder, named by the
/// emoji font file, the display scale, the theme and the emoji list, so a Windows font update, another
/// scale or theme makes a new one. From then on the panel shows a small copy of each emoji's square.
/// Until the picture exists, the panel shows its TextBlocks as before. Nothing is shipped: the picture is
/// made on the user's own PC. High contrast keeps the TextBlocks (its colours).
/// </summary>
public sealed class EmojiImages
{
    /// <summary>One emoji's square in the picture, in epx: the emoji centred, as in a cell.</summary>
    public const double Box = 32;
    public const double EmojiSize = 20;
    /// <summary>The tabs' emoji: drawn at the tab icons' size, shown as their middle <see cref="IconBox"/> epx.</summary>
    public const double IconSize = 15;
    public const double IconBox = 20;
    private const int Columns = 24;
    /// <summary>Emoji drawn per step (about 30 ms each), so the UI thread is never busy 100 ms.</summary>
    private const int PerStep = 1;
    private const string Version = "v1";
    private const string IconMark = "icon:";

    private static EmojiImages? _ready;
    private static Task<EmojiImages?>? _working;
    private static string? _workingKey;

    private readonly Dictionary<string, int> _places;
    private readonly Dictionary<string, WriteableBitmap> _pictures = [];
    private readonly byte[] _pixels;

    private EmojiImages(string key, double scale, byte[] pixels, Dictionary<string, int> places, int cellPixels)
    {
        Key = key;
        Scale = scale;
        _pixels = pixels;
        _places = places;
        CellPixels = cellPixels;
    }

    /// <summary>Where the pictures are kept: People's local cache folder (the composition root sets it).</summary>
    public static string? Folder { get; set; }

    /// <summary>
    /// Told how each load or make went: its result, milliseconds and file size in KB, for the log
    /// (PerfProbe.EmojiPictures; the composition root sets it, so this class needs no logger).
    /// </summary>
    public static Action<string, long, long>? Measured { get; set; }

    /// <summary>What the last step did, for the test window: made, loaded, missing or failed.</summary>
    public static string LastResult { get; private set; } = "none";

    public string Key { get; }

    /// <summary>The display scale the pictures were drawn for.</summary>
    public double Scale { get; }

    public int CellPixels { get; }

    /// <summary>
    /// The pictures for this scale and theme, if they are loaded. Without a XamlRoot (a flyout's content
    /// before its first open) the loaded pictures' scale is taken; the panel checks again once it is shown.
    /// </summary>
    public static EmojiImages? For(XamlRoot? root, ElementTheme theme)
    {
        if (_ready is null) return null;
        return _ready.Key == KeyFor(root?.RasterizationScale ?? _ready.Scale, theme) ? _ready : null;
    }

    /// <summary>
    /// Loads the pictures from the cache folder; if there are none and <paramref name="make"/> is set,
    /// makes them in <paramref name="host"/> (a Canvas in the window, where the emoji are put off screen
    /// two at a time). Once per key; later calls wait for the same work. Null in high contrast, without
    /// a folder, when they are missing and not to be made, or if making them failed.
    /// </summary>
    public static Task<EmojiImages?> PrepareAsync(Canvas host, ElementTheme theme, bool make)
    {
        if (host.XamlRoot is null || Folder is null || IsHighContrast()) return Task.FromResult<EmojiImages?>(null);
        var key = KeyFor(host.XamlRoot.RasterizationScale, theme);
        if (_ready?.Key == key) return Task.FromResult<EmojiImages?>(_ready);
        if (_working is not null && _workingKey == key) return _working;
        _workingKey = key;
        _working = LoadOrMakeAsync(host, theme, key, make);
        return _working;
    }

    private static async Task<EmojiImages?> LoadOrMakeAsync(Canvas host, ElementTheme theme, string key, bool make)
    {
        var started = Stopwatch.GetTimestamp();
        var file = string.Empty;
        try
        {
            var scale = host.XamlRoot!.RasterizationScale;
            var cell = (int)Math.Round(Box * scale);
            var entries = Entries();
            var places = new Dictionary<string, int>(entries.Length);
            for (var i = 0; i < entries.Length; i++) places[entries[i]] = i;
            var rows = (entries.Length + Columns - 1) / Columns;
            file = Path.Combine(Folder!, $"emoji-{key}.png");
            var pixels = await Task.Run(() => File.Exists(file) ? Read(file, Columns * cell, rows * cell) : null);
            LastResult = pixels is null ? "made" : "loaded";
            if (pixels is null)
            {
                if (!make) { LastResult = "missing"; return null; }
                pixels = await DrawAsync(host, theme, entries, cell, rows);
                if (pixels is null) { LastResult = "failed: " + LastResult; return null; }
                var made = pixels;
                await Task.Run(() => Write(file, made, Columns * cell, rows * cell, key));
            }
            _ready = new EmojiImages(key, scale, pixels, places, cell);
            return _ready;
        }
        catch (Exception ex)
        {
            LastResult = "failed " + ex.GetType().Name;
            Debug.WriteLine($"EmojiImages: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return null;
        }
        finally
        {
            _working = null;
            _workingKey = null;
            var kb = file.Length > 0 && File.Exists(file) ? new FileInfo(file).Length / 1024 : 0;
            Measured?.Invoke(LastResult, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, kb);
        }
    }

    /// <summary>What is drawn: the panel's emoji at <see cref="EmojiSize"/>, then the tabs' at <see cref="IconSize"/>.</summary>
    private static string[] Entries() =>
        EmojiData.AllEmojis.Select(e => e.Emoji).Distinct()
            .Concat(EmojiData.CategoryIcons.Values.Distinct().Select(icon => IconMark + icon))
            .ToArray();

    /// <summary>
    /// XAML draws <see cref="PerStep"/> emoji at a time off screen, each in its own square; their pixels go
    /// into one buffer. The UI thread is free between steps.
    /// </summary>
    private static async Task<byte[]?> DrawAsync(Canvas host, ElementTheme theme, string[] entries, int cell, int rows)
    {
        var width = Columns * cell;
        var all = new byte[width * rows * cell * 4];
        var emojiFont = new FontFamily("Segoe UI Emoji");
        // A clear background gives each square its full size in the capture (else it is cut to the text).
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        for (var start = 0; start < entries.Length; start += PerStep)
        {
            var count = Math.Min(PerStep, entries.Length - start);
            var strip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                RequestedTheme = theme,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            for (var i = 0; i < count; i++)
            {
                var entry = entries[start + i];
                var icon = entry.StartsWith(IconMark, StringComparison.Ordinal);
                var box = new Grid { Width = Box, Height = Box, Background = clear };
                box.Children.Add(new TextBlock
                {
                    Text = icon ? entry[IconMark.Length..] : entry,
                    FontFamily = emojiFont,
                    FontSize = icon ? IconSize : EmojiSize,
                    IsTextScaleFactorEnabled = false,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                strip.Children.Add(box);
            }
            // Off screen, in the window's tree: RenderTargetBitmap draws it there.
            Canvas.SetLeft(strip, -4 * Box * PerStep);
            Canvas.SetTop(strip, -4 * Box);
            host.Children.Add(strip);
            try
            {
                strip.UpdateLayout();
                var target = new RenderTargetBitmap();
                // At its own size: a size given here would stretch the capture to it.
                await target.RenderAsync(strip);
                var stride = target.PixelWidth;
                if (stride != count * cell || target.PixelHeight != cell)
                {
                    LastResult = $"size {target.PixelWidth}x{target.PixelHeight}, wanted {count * cell}x{cell}";
                    return null;
                }
                var strips = (await target.GetPixelsAsync()).ToArray();
                for (var i = 0; i < count; i++)
                {
                    var place = start + i;
                    var x0 = place % Columns * cell;
                    var y0 = place / Columns * cell;
                    for (var y = 0; y < cell; y++)
                    {
                        System.Buffer.BlockCopy(strips, (y * stride + i * cell) * 4, all, ((y0 + y) * width + x0) * 4, cell * 4);
                    }
                }
            }
            finally
            {
                host.Children.Remove(strip);
            }
            await Task.Delay(16);
        }
        return all;
    }

    /// <summary>
    /// <paramref name="emoji"/>'s picture, CellPixels square, for a <see cref="Box"/>-epx Image (one picture
    /// pixel is one screen pixel). Made the first time it is shown (a 6 KB copy), then kept.
    /// </summary>
    public ImageSource? Picture(string emoji) => Cut(emoji, CellPixels);

    /// <summary>A tab's emoji: the middle of its square, for an <see cref="IconSide"/>-epx ImageIcon.</summary>
    public ImageSource? Icon(string emoji) => Cut(IconMark + emoji, IconPixels);

    /// <summary>The tab icon's side in epx, a whole number of pixels at this scale.</summary>
    public double IconSide => IconPixels / Scale;

    private int IconPixels
    {
        get
        {
            // Even margins, so the cut is the square's exact middle.
            var side = (int)Math.Round(IconBox * Scale);
            return side + (CellPixels - side) % 2;
        }
    }

    private ImageSource? Cut(string entry, int side)
    {
        if (_pictures.TryGetValue(entry, out var made)) return made;
        if (!_places.TryGetValue(entry, out var place)) return null;
        var cell = CellPixels;
        var width = Columns * cell;
        var margin = (cell - side) / 2;
        var x0 = place % Columns * cell + margin;
        var y0 = place / Columns * cell + margin;
        var own = new byte[side * side * 4];
        for (var y = 0; y < side; y++) System.Buffer.BlockCopy(_pixels, ((y0 + y) * width + x0) * 4, own, y * side * 4, side * 4);
        var picture = new WriteableBitmap(side, side);
        using (var stream = picture.PixelBuffer.AsStream()) stream.Write(own, 0, own.Length);
        picture.Invalidate();
        _pictures[entry] = picture;
        return picture;
    }

    /// <summary>
    /// The pictures' name: the emoji font file (size and date, so a Windows update makes new ones), the
    /// scale, the theme and what is drawn.
    /// </summary>
    private static string KeyFor(double scale, ElementTheme theme)
    {
        var font = new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf"));
        var stamp = font.Exists ? $"{font.Length:x}{font.LastWriteTimeUtc.Ticks:x}" : "nofont";
        var list = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Entries()))))[..12];
        return $"{Version}-{stamp}-{(int)Math.Round(scale * 100)}-{(theme == ElementTheme.Light ? "light" : "dark")}-{list}".ToLowerInvariant();
    }

    private static bool IsHighContrast()
    {
        try
        {
            return new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        }
        catch
        {
            return false;
        }
    }

    private static byte[]? Read(string file, int width, int height)
    {
        try
        {
            using var stream = File.OpenRead(file).AsRandomAccessStream();
            var decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
            if (decoder.PixelWidth != width || decoder.PixelHeight != height) return null;
            var data = decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult();
            return data.DetachPixelData();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"EmojiImages read: {ex.GetType().Name}");
            return null;
        }
    }

    private static void Write(string file, byte[] pixels, int width, int height, string key)
    {
        try
        {
            var folder = Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(folder);
            // Pictures of another font file, version or emoji list go; other scales and themes stay.
            var parts = key.Split('-');
            var current = $"emoji-{parts[0]}-{parts[1]}-";
            foreach (var old in Directory.GetFiles(folder, "emoji-*.png"))
            {
                var name = Path.GetFileName(old);
                if (!name.StartsWith(current, StringComparison.Ordinal) || !name.EndsWith($"-{parts[^1]}.png", StringComparison.Ordinal)) File.Delete(old);
            }
            var temp = file + ".tmp";
            using (var stream = new InMemoryRandomAccessStream())
            {
                var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream).AsTask().GetAwaiter().GetResult();
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, pixels);
                encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
                stream.Seek(0);
                var bytes = new byte[stream.Size];
                using var reader = new DataReader(stream);
                reader.LoadAsync((uint)stream.Size).AsTask().GetAwaiter().GetResult();
                reader.ReadBytes(bytes);
                File.WriteAllBytes(temp, bytes);
            }
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"EmojiImages write: {ex.GetType().Name}");
        }
    }
}
