using System.Diagnostics;
using People.Services;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.UI;

namespace People.AppTests;

/// <summary>
/// What a video's copies cost in memory (d17 log: private working set 365 to 480 MB while a video's copies
/// were made, private bytes 196 MB before two videos went and 246 MB for hours after). A made-up 1080p video
/// of coloured clips is copied at the standard and the HD size three times over, as sending it three times
/// would; private bytes are read after each round, once .NET has collected. A measuring tool: the numbers
/// go to the temp folder (<c>people-e4-video-memory.txt</c>); the asserts only check that the copies were made.
/// </summary>
[TestClass]
public sealed class VideoCopyMemoryTests
{
    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    public async Task VideoCopies_ThreeRounds_MeasuredMemory()
    {
        var folder = Path.Combine(Path.GetTempPath(), "people-e4-video-memory");
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "made-up-1080p.mp4");
        if (!File.Exists(source)) await MakeVideoAsync(source);
        var input = await StorageFile.GetFileFromPathAsync(source);
        var properties = await input.Properties.GetVideoPropertiesAsync();
        var report = new List<string> { $"made-up video {properties.Width}x{properties.Height}, {properties.Duration.TotalSeconds:0} s, {new FileInfo(source).Length / 1024} KB" };

        Collect();
        report.Add($"before: private bytes {Private()} MB");
        for (var round = 1; round <= 3; round++)
        {
            var peak = 0L;
            using var sampling = new CancellationTokenSource();
            var sampler = Task.Run(async () =>
            {
                while (!sampling.IsCancellationRequested)
                {
                    peak = Math.Max(peak, Private());
                    await Task.Delay(50);
                }
            });
            var clock = Stopwatch.StartNew();
            var standard = await VideoCopy.MakeAsync(source, Path.Combine(folder, $"standard-{round}.mp4"), properties, VideoCopy.Standard, CancellationToken.None);
            var hd = await VideoCopy.MakeAsync(source, Path.Combine(folder, $"hd-{round}.mp4"), properties, VideoCopy.Hd, CancellationToken.None);
            var took = clock.ElapsedMilliseconds;
            await sampling.CancelAsync();
            await sampler;
            Assert.IsNotNull(standard, "the standard copy was made");
            Assert.IsNotNull(hd, "the HD copy was made");
            var atEnd = Private();
            // What the app holds without a collection of the test's own, as an idle app would.
            await Task.Delay(3000);
            var later = Private();
            Collect();
            await Task.Delay(1000);
            report.Add($"round {round}: both copies in {took} ms; private bytes peak {peak} MB, {atEnd} MB at the end, {later} MB 3 s later, {Private()} MB a second after a collection");
        }
        await File.AppendAllLinesAsync(Path.Combine(Path.GetTempPath(), "people-e4-video-memory.txt"), report.Append(string.Empty));
    }

    /// <summary>
    /// What frees a copy's memory without a collection (the coordinator's question of 1 Jan): the same
    /// transcode three ways over a made-up 97 s 1080p video, standard then HD as a send makes them. "as it
    /// was": nothing released; "released": every WinRT object of the copy released by hand as soon as it is
    /// done with (<c>IWinRTObject.NativeObject</c>); "collected": <see cref="VideoCopy.MakeAsync"/>, which had
    /// one background collection after each copy until this test showed that Windows frees the memory itself
    /// 1 to 6 s after, with no collection (2 Jan 2027). Private bytes: the peak during both copies, at the end,
    /// and each second for 10 s, with no collection of the test's own. Numbers to <c>people-e4-video-release.txt</c>.
    /// </summary>
    [TestMethod]
    [Timeout(900_000, CooperativeCancellation = true)]
    public async Task VideoCopy_ReleasedByHandOrCollected_MeasuredMemory()
    {
        var folder = Path.Combine(Path.GetTempPath(), "people-e4-video-memory");
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "made-up-1080p-97s.mp4");
        if (!File.Exists(source)) await MakeVideoAsync(source, 97);
        var properties = await (await StorageFile.GetFileFromPathAsync(source)).Properties.GetVideoPropertiesAsync();
        var report = new List<string> { $"{DateTime.UtcNow:O} made-up video {properties.Width}x{properties.Height}, {properties.Duration.TotalSeconds:0} s, {new FileInfo(source).Length / 1024} KB" };
        foreach (var way in new[] { "as it was", "released", "collected", "released", "as it was" })
        {
            Collect();
            await Task.Delay(1000);
            var before = Private();
            var (copyGen0, copyGen2) = (GC.CollectionCount(0), GC.CollectionCount(2));
            var peak = 0L;
            using var sampling = new CancellationTokenSource();
            var sampler = Task.Run(async () =>
            {
                while (!sampling.IsCancellationRequested)
                {
                    peak = Math.Max(peak, Private());
                    await Task.Delay(50);
                }
            });
            var clock = Stopwatch.StartNew();
            foreach (var size in new[] { VideoCopy.Standard, VideoCopy.Hd })
            {
                var destination = Path.Combine(folder, $"copy-{size.LongSide}.mp4");
                if (way == "collected") Assert.IsNotNull(await VideoCopy.MakeAsync(source, destination, properties, size, CancellationToken.None), "the copy was made");
                else await TranscodeAsync(source, destination, size, release: way == "released");
            }
            var took = clock.ElapsedMilliseconds;
            await sampling.CancelAsync();
            await sampler;
            var atEnd = Private();
            var during = $"collections during the copies gen0 {GC.CollectionCount(0) - copyGen0}, gen2 {GC.CollectionCount(2) - copyGen2}";
            // Each second for 10 s, and the collections .NET made meanwhile on its own (gen 0 / gen 2).
            var (gen0, gen2) = (GC.CollectionCount(0), GC.CollectionCount(2));
            var seconds = new List<long>();
            for (var s = 0; s < 10; s++)
            {
                await Task.Delay(1000);
                seconds.Add(Private());
            }
            report.Add($"{way}: both copies in {took} ms; private bytes {before} MB before, peak {peak}, {atEnd} at the end, then each second {string.Join(" ", seconds)}; "
                + $"{during}; after them gen0 {GC.CollectionCount(0) - gen0}, gen2 {GC.CollectionCount(2) - gen2}");
        }
        await File.AppendAllLinesAsync(Path.Combine(Path.GetTempPath(), "people-e4-video-release.txt"), report.Append(string.Empty));
    }

    /// <summary><see cref="VideoCopy.MakeAsync"/>'s transcode, the same calls, with or without releasing each object by hand.</summary>
    private static async Task TranscodeAsync(string source, string destination, VideoCopy.Size size, bool release)
    {
        var held = new List<object>();
        T Keep<T>(T item) where T : class { held.Add(item); return item; }
        var input = Keep(await Keep(StorageFile.GetFileFromPathAsync(source)));
        var profile = Keep(Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(Windows.Media.MediaProperties.VideoEncodingQuality.HD720p));
        var video = Keep(profile.Video);
        (video.Width, video.Height) = ((uint)size.LongSide, (uint)(size.LongSide * 9 / 16 / 2 * 2));
        video.Bitrate = size.MostBits;
        profile.Audio = null;
        await using (File.Create(destination)) { }
        var output = Keep(await Keep(StorageFile.GetFileFromPathAsync(destination)));
        var transcoder = Keep(new Windows.Media.Transcoding.MediaTranscoder { HardwareAccelerationEnabled = true });
        var prepared = Keep(await Keep(transcoder.PrepareFileTranscodeAsync(input, output, profile)));
        Assert.IsTrue(prepared.CanTranscode, "Windows can make the copy");
        await Keep(prepared.TranscodeAsync());
        if (!release) return;
        foreach (var item in held)
        {
            if (item is WinRT.IWinRTObject winrt) winrt.NativeObject.Dispose();
        }
    }

    /// <summary>A 1080p video of coloured clips, 20 s unless asked, which Windows' own editor writes.</summary>
    private static async Task MakeVideoAsync(string path, int seconds = 20)
    {
        var composition = new MediaComposition();
        Color[] colours = [Color.FromArgb(255, 200, 60, 60), Color.FromArgb(255, 60, 160, 90), Color.FromArgb(255, 50, 90, 200), Color.FromArgb(255, 220, 200, 70)];
        for (var i = 0; i < seconds / 5; i++) composition.Clips.Add(MediaClip.CreateFromColor(colours[i % colours.Length], TimeSpan.FromSeconds(5)));
        if (seconds % 5 > 0) composition.Clips.Add(MediaClip.CreateFromColor(colours[0], TimeSpan.FromSeconds(seconds % 5)));
        await using (File.Create(path)) { }
        var file = await StorageFile.GetFileFromPathAsync(path);
        var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(Windows.Media.MediaProperties.VideoEncodingQuality.HD1080p);
        profile.Audio = null;
        await composition.RenderToFileAsync(file, MediaTrimmingPreference.Fast, profile);
    }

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
}
