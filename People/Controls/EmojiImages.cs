using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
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
/// Here XAML itself draws the panel's emoji once, eight at a time between frames, into one picture
/// (RenderTargetBitmap: the same font and the same drawing; a test window found every emoji
/// pixel-identical to its TextBlock). The picture is kept in People's local cache folder, named by the
/// emoji font file, the display scale and the emoji list, so a Windows font update or another scale makes
/// a new one. It is one picture for both themes: the emoji are drawn on a clear background in their own
/// colours (d9 test of 2026-12-29: the Light picture was never finished, so Light was slow after every
/// start and after each theme switch). From then on the panel shows a small copy of each emoji's square.
/// Until the picture exists, the panel shows its TextBlocks as before. Nothing is shipped: the picture is
/// made on the user's own PC. High contrast keeps the TextBlocks (its colours).
/// <para>
/// The picture is made in the background, in the shell (<see cref="MakeInBackground"/>), so leaving the
/// chat page doesn't stop it (d9 test: it failed each time Settings was opened while it was being made).
/// It pauses while the panel is open or the window is hidden, and what was drawn is kept: in memory, and
/// every <see cref="SaveEvery"/> emoji in a part file, so a quit or a pause carries on where it stopped.
/// </para>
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
    /// <summary>
    /// Emoji drawn per capture. Each capture takes about 0.5 s whatever it holds, and each emoji drawn the
    /// first time takes the UI thread about 15 ms. d10 test window, 125 %: one per capture made all 493 in
    /// 344 s, 8 per capture in 44 s; the longest UI-thread stall while making was about 0.5 s either way
    /// (518 and 569 ms), most steps far less. 16 per capture had stalls of 380 ms in a short bench.
    /// </summary>
    private const int PerStep = 8;
    /// <summary>The wait between two captures, so the UI thread has its turn.</summary>
    private const int StepPauseMs = 24;
    /// <summary>How often what was drawn so far is written to the part file.</summary>
    private const int SaveEvery = 40;
    private const string Version = "v2";
    private const string IconMark = "icon:";

    private static EmojiImages? _ready;
    private static Task<EmojiImages?>? _loading;
    private static string? _loadingKey;
    private static Making? _making;
    private static bool _drawing;
    private static Canvas? _host;
    private static string? _fixedPart;
    /// <summary>
    /// <see cref="Start"/>'s two timers. Kept here: a timer held only in a local is collected with its Tick
    /// and never fires (d10 test of 2026-12-29: in the app the make never started; a test window proved it).
    /// </summary>
    private static DispatcherQueueTimer? _loadTimer, _makeTimer;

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

    /// <summary>Raised on the UI thread when pictures are ready (loaded or made), so an open panel can take them.</summary>
    public static event EventHandler? Ready;

    /// <summary>What the last step did, for the log and the test window: loaded, missing, made, paused, stopped or failed.</summary>
    public static string LastResult { get; private set; } = "none";

    /// <summary>Set while the full panel is open: the make waits, so the panel has the UI thread.</summary>
    public static bool Paused
    {
        get;
        set
        {
            field = value;
            if (!value && _host is { } host && _making is not null) MakeInBackground(host);
        }
    }

    public string Key { get; }

    /// <summary>The display scale the pictures were drawn for.</summary>
    public double Scale { get; }

    public int CellPixels { get; }

    /// <summary>
    /// The pictures for this scale, if they are loaded; the same in Light and Dark. Without a XamlRoot (a
    /// flyout's content before its first open) the loaded pictures' scale is taken; the panel checks again
    /// once it is shown.
    /// </summary>
    public static EmojiImages? For(XamlRoot? root)
    {
        if (_ready is null) return null;
        return _ready.Key == KeyFor(root?.RasterizationScale ?? _ready.Scale) ? _ready : null;
    }

    /// <summary>
    /// Loads the pictures from the cache folder (off the UI thread), once per scale; later calls wait for
    /// the same load. Null in high contrast, without a folder, or when they aren't made yet.
    /// </summary>
    public static Task<EmojiImages?> LoadAsync(XamlRoot? root)
    {
        if (root is null || Folder is null || IsHighContrast()) return Task.FromResult<EmojiImages?>(null);
        var scale = root.RasterizationScale;
        var key = KeyFor(scale);
        if (_ready?.Key == key) return Task.FromResult<EmojiImages?>(_ready);
        if (_loading is not null && _loadingKey == key) return _loading;
        _loadingKey = key;
        _loading = LoadFileAsync(key, scale);
        return _loading;
    }

    /// <summary>
    /// The load in progress, if one is: "+" right after a start waits
    /// for it a moment rather than drawing every emoji (d9 test).
    /// </summary>
    public static Task<EmojiImages?>? Loading => _loading is { IsCompleted: false } loading ? loading : null;

    private static async Task<EmojiImages?> LoadFileAsync(string key, double scale)
    {
        var started = Stopwatch.GetTimestamp();
        var file = PathOf(key);
        try
        {
            var (entries, places, cell, rows) = Layout(scale);
            var pixels = await Task.Run(() => File.Exists(file) ? Read(file, Columns * cell, rows * cell) : null);
            if (pixels is null)
            {
                LastResult = "missing";
                return null;
            }
            LastResult = "loaded";
            _ready = new EmojiImages(key, scale, pixels, places, cell);
            Ready?.Invoke(null, EventArgs.Empty);
            return _ready;
        }
        catch (Exception ex)
        {
            LastResult = "failed " + ex.GetType().Name;
            return null;
        }
        finally
        {
            Measured?.Invoke(LastResult, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, SizeKb(file));
        }
    }

    /// <summary>
    /// The shell's start of the pictures, once per process: their load <paramref name="loadAfter"/> after,
    /// so "+" finds them, and their make <paramref name="makeAfter"/> after if they are missing, carried on
    /// each time the window shows again after it was hidden.
    /// </summary>
    public static void Start(Canvas host, TimeSpan loadAfter, TimeSpan makeAfter)
    {
        if (_makeTimer is not null) return;
        _loadTimer = Once(host.DispatcherQueue, loadAfter, () => _ = LoadAsync(host.XamlRoot));
        _makeTimer = Once(host.DispatcherQueue, makeAfter, () =>
        {
            if (host.XamlRoot is not { } root) return;
            // In the log too, so a make that never starts shows (d10 test: there was no line at all).
            if (_ready is null) Measured?.Invoke("make starts", 0, 0);
            MakeInBackground(host);
            root.Changed += (changed, _) =>
            {
                if (changed.IsHostVisible) Resume();
            };
        });
    }

    private static DispatcherQueueTimer Once(DispatcherQueue queue, TimeSpan after, Action tick)
    {
        var timer = queue.CreateTimer();
        timer.Interval = after;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        timer.Start();
        return timer;
    }

    /// <summary>
    /// Makes the pictures in <paramref name="host"/> (a Canvas in the shell, where the emoji are put off
    /// screen one at a time), or carries on with them, unless they are loaded or can be loaded. Runs in the
    /// background between frames and returns at once; it pauses while <see cref="Paused"/> or while the
    /// window is hidden, and goes on when called again (the shell calls it when the window shows).
    /// </summary>
    public static async void MakeInBackground(Canvas host)
    {
        _host = host;
        if (_drawing || Paused || host.XamlRoot is not { } root || Folder is null || IsHighContrast()) return;
        _drawing = true;
        var started = Stopwatch.GetTimestamp();
        var key = string.Empty;
        var longest = 0.0;
        try
        {
            var scale = root.RasterizationScale;
            key = KeyFor(scale);
            if (_ready?.Key == key || await LoadAsync(root) is not null) return;
            if (_making?.Key != key) _making = await ResumeAsync(key, scale) ?? new Making(key, scale);
            var making = _making;
            var from = making.Done;
            var (finished, step) = await DrawAsync(host, making);
            longest = step;
            if (!finished)
            {
                LastResult = $"paused at {making.Done} of {making.Entries.Length}";
                if (making.Done > from) await Task.Run(() => SavePart(making));
                return;
            }
            var file = PathOf(key);
            await Task.Run(() => Write(file, making.Pixels, making.Width, making.Height, key));
            _ready = new EmojiImages(key, scale, making.Pixels, making.Places, making.Cell);
            _making = null;
            LastResult = $"made from {from} of {making.Entries.Length}";
            Ready?.Invoke(null, EventArgs.Empty);
            // The make's strip and capture hold native memory until .NET collects them, which a small
            // managed heap makes rare (PERF-MEM-03): one background collection, once per PC, off the UI
            // thread (d12 test window: 109 MB stayed 106 MB for two minutes without it).
            _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Forced, blocking: false));
        }
        catch (Exception ex)
        {
            // ARCH-THREAD-08: never out of this async void. What was drawn stays, for the next try.
            LastResult = $"stopped {ex.GetType().Name} at {_making?.Done ?? 0}";
            if (_making is { } kept) _ = Task.Run(() => SavePart(kept));
        }
        finally
        {
            _drawing = false;
            if (key.Length > 0 && (LastResult.StartsWith("made", StringComparison.Ordinal) || LastResult.StartsWith("paused", StringComparison.Ordinal)
                || LastResult.StartsWith("stopped", StringComparison.Ordinal)))
            {
                Measured?.Invoke($"{LastResult}, longest step {longest:F0} ms", (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, SizeKb(PathOf(key)));
            }
        }
    }

    /// <summary>Carries on with the make in the shell's Canvas, if the shell started one (after a pause, or a text-mode open).</summary>
    public static void Resume()
    {
        if (_host is { } host) MakeInBackground(host);
    }

    /// <summary>What is drawn: the panel's emoji at <see cref="EmojiSize"/>, then the tabs' at <see cref="IconSize"/>.</summary>
    private static string[] Entries() =>
        EmojiData.AllEmojis.Select(e => e.Emoji).Distinct()
            .Concat(EmojiData.CategoryIcons.Values.Distinct().Select(icon => IconMark + icon))
            .ToArray();

    private static (string[] Entries, Dictionary<string, int> Places, int Cell, int Rows) Layout(double scale)
    {
        var entries = Entries();
        var places = new Dictionary<string, int>(entries.Length);
        for (var i = 0; i < entries.Length; i++) places[entries[i]] = i;
        return (entries, places, (int)Math.Round(Box * scale), (entries.Length + Columns - 1) / Columns);
    }

    /// <summary>A make in progress: the picture's pixels so far, and how many emoji are in it.</summary>
    private sealed class Making
    {
        public Making(string key, double scale)
        {
            Key = key;
            (Entries, Places, Cell, Rows) = Layout(scale);
            Width = Columns * Cell;
            Height = Rows * Cell;
            Pixels = new byte[Width * Height * 4];
        }

        public string Key { get; }
        public string[] Entries { get; }
        public Dictionary<string, int> Places { get; }
        public int Cell { get; }
        public int Rows { get; }
        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; set; }
        public int Done { get; set; }
    }

    /// <summary>
    /// XAML draws <see cref="PerStep"/> emoji at a time off screen, each in its own square, in one strip;
    /// their pixels go into the picture. The UI thread is free between steps, and each step waits behind
    /// input and layout (low priority). False when it paused (the panel opened, the window was hidden);
    /// the longest step in milliseconds.
    /// <para>
    /// One strip and one capture serve the whole make, their texts changed at each step (d12 retest: a
    /// new strip and capture per step left about 60 of each for .NET to collect, and private bytes were
    /// 245 MB right after the make; d12 test window, 125 %: 145 MB at the make's end before, 109 MB with
    /// one of each, from 31 MB before the make).
    /// </para>
    /// </summary>
    private static async Task<(bool Finished, double LongestStep)> DrawAsync(Canvas host, Making making)
    {
        var (strip, texts) = Strip();
        var target = new RenderTargetBitmap();
        var cell = making.Cell;
        var longest = 0.0;
        host.Children.Add(strip);
        try
        {
            while (making.Done < making.Entries.Length)
            {
                if (Paused || host.XamlRoot is not { IsHostVisible: true }) return (false, longest);
                var step = Stopwatch.GetTimestamp();
                var first = making.Done;
                var count = Math.Min(PerStep, making.Entries.Length - first);
                for (var i = 0; i < PerStep; i++)
                {
                    strip.Children[i].Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
                    if (i >= count) continue;
                    var entry = making.Entries[first + i];
                    var icon = entry.StartsWith(IconMark, StringComparison.Ordinal);
                    texts[i].Text = icon ? entry[IconMark.Length..] : entry;
                    texts[i].FontSize = icon ? IconSize : EmojiSize;
                }
                strip.UpdateLayout();
                // At its own size: a size given here would stretch the capture to it.
                await target.RenderAsync(strip);
                var width = target.PixelWidth;
                // A scale whose square isn't a whole number of pixels gives a pixel more or less in all.
                if (Math.Abs(width - count * cell) > count || Math.Abs(target.PixelHeight - cell) > 1)
                {
                    throw new InvalidOperationException($"size {width}x{target.PixelHeight}, wanted {count * cell}x{cell}");
                }
                var pixels = (await target.GetPixelsAsync()).ToArray();
                var rows = Math.Min(cell, target.PixelHeight);
                for (var i = 0; i < count; i++)
                {
                    var place = first + i;
                    var from = Math.Min((int)Math.Round(i * width / (double)count), width - cell);
                    var x0 = place % Columns * cell;
                    var y0 = place / Columns * cell;
                    for (var y = 0; y < rows; y++)
                    {
                        System.Buffer.BlockCopy(pixels, (y * width + from) * 4, making.Pixels, ((y0 + y) * making.Width + x0) * 4, cell * 4);
                    }
                }
                making.Done = first + count;
                longest = Math.Max(longest, Stopwatch.GetElapsedTime(step).TotalMilliseconds);
                if (making.Done % SaveEvery < PerStep && making.Done < making.Entries.Length)
                {
                    var snapshot = (byte[])making.Pixels.Clone();
                    var done = making.Done;
                    _ = Task.Run(() => SavePart(making.Key, snapshot, making.Width, making.Height, done));
                }
                await Task.Delay(StepPauseMs);
                await AfterInputAsync(host.DispatcherQueue);
            }
            return (true, longest);
        }
        finally
        {
            host.Children.Remove(strip);
        }
    }

    /// <summary>The make's strip: <see cref="PerStep"/> squares of <see cref="Box"/> epx, each with its TextBlock, off screen.</summary>
    private static (StackPanel Strip, TextBlock[] Texts) Strip()
    {
        var emojiFont = new FontFamily("Segoe UI Emoji");
        // A clear background gives each square its full size in the capture (else it is cut to the text).
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            // The emoji keep their own colours in either theme; one picture serves both.
            RequestedTheme = ElementTheme.Dark,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var texts = new TextBlock[PerStep];
        for (var i = 0; i < PerStep; i++)
        {
            var box = new Grid { Width = Box, Height = Box, Background = clear };
            box.Children.Add(texts[i] = new TextBlock
            {
                FontFamily = emojiFont,
                IsTextScaleFactorEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            strip.Children.Add(box);
        }
        // Off screen, in the window's tree: RenderTargetBitmap draws it there.
        Canvas.SetLeft(strip, -4 * Box * PerStep);
        Canvas.SetTop(strip, -4 * Box);
        return (strip, texts);
    }
    /// <summary>Resumes on the UI thread once the queue's normal work (input, layout, rendering) is done.</summary>
    private static Task AfterInputAsync(DispatcherQueue queue)
    {
        var done = new TaskCompletionSource();
        if (!queue.TryEnqueue(DispatcherQueuePriority.Low, () => done.TrySetResult())) done.TrySetResult();
        return done.Task;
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
    /// The pictures' name: the emoji font file (size and date, so a Windows update makes new ones), what
    /// is drawn, and the scale. The first two are read once per process (d9 study: a font stat and a hash
    /// of the list ran on the UI thread at every open).
    /// </summary>
    private static string KeyFor(double scale) => $"{FixedPart()}-{(int)Math.Round(scale * 100)}";

    private static string FixedPart()
    {
        if (_fixedPart is not null) return _fixedPart;
        var font = new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf"));
        var stamp = font.Exists ? $"{font.Length:x}{font.LastWriteTimeUtc.Ticks:x}" : "nofont";
        var list = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Entries()))))[..12];
        return _fixedPart = $"{Version}-{stamp}-{list}".ToLowerInvariant();
    }

    private static string PathOf(string key) => Path.Combine(Folder ?? string.Empty, $"emoji-{key}.png");

    private static string PartOf(string key) => Path.Combine(Folder ?? string.Empty, $"emoji-{key}.part.png");

    private static long SizeKb(string file) => file.Length > 0 && File.Exists(file) ? new FileInfo(file).Length / 1024 : 0;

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

    /// <summary>A part file from an earlier run: its emoji so far, which the make carries on from.</summary>
    private static async Task<Making?> ResumeAsync(string key, double scale)
    {
        var making = new Making(key, scale);
        var part = PartOf(key);
        var count = part + ".txt";
        var result = await Task.Run(() =>
        {
            if (!File.Exists(part) || !File.Exists(count) || !int.TryParse(File.ReadAllText(count).Trim(), out var done)) return ((byte[]?)null, 0);
            return (Read(part, making.Width, making.Height), done);
        });
        if (result.Item1 is not { } pixels || result.Item2 <= 0 || result.Item2 > making.Entries.Length) return null;
        making.Pixels = pixels;
        making.Done = result.Item2;
        return making;
    }

    private static void SavePart(Making making) =>
        SavePart(making.Key, (byte[])making.Pixels.Clone(), making.Width, making.Height, making.Done);

    private static readonly object PartLock = new();

    private static void SavePart(string key, byte[] pixels, int width, int height, int done)
    {
        lock (PartLock)
        {
            try
            {
                var part = PartOf(key);
                Directory.CreateDirectory(Path.GetDirectoryName(part)!);
                var temp = part + ".tmp";
                File.WriteAllBytes(temp, Png(pixels, width, height));
                File.Move(temp, part, overwrite: true);
                File.WriteAllText(part + ".txt", done.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"EmojiImages part: {ex.GetType().Name}");
            }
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

    private static byte[] Png(byte[] pixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream).AsTask().GetAwaiter().GetResult();
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, pixels);
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
        stream.Seek(0);
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream);
        reader.LoadAsync((uint)stream.Size).AsTask().GetAwaiter().GetResult();
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static void Write(string file, byte[] pixels, int width, int height, string key)
    {
        try
        {
            var folder = Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(folder);
            lock (PartLock)
            {
                // Pictures of another font file, version or emoji list go, and the older per-theme ones;
                // other scales stay. This one's part file goes too: it is finished.
                var current = $"emoji-{FixedPart()}-";
                foreach (var old in Directory.GetFiles(folder, "emoji-*"))
                {
                    var name = Path.GetFileName(old);
                    if (!name.StartsWith(current, StringComparison.Ordinal) || name.Contains(".part", StringComparison.Ordinal)) File.Delete(old);
                }
                var temp = file + ".tmp";
                File.WriteAllBytes(temp, Png(pixels, width, height));
                File.Move(temp, file, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"EmojiImages write: {ex.GetType().Name}");
        }
    }
}
