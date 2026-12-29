using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>A video's frame, made once and kept beside it (plan-09 performance, 2026-12-23). Made-up files only.</summary>
[TestClass]
public sealed class EngineVideoFramesTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "people-frames-" + Guid.NewGuid().ToString("N"));
    private readonly FakeEngine _engine = new();
    private readonly Maker _maker = new();
    private readonly EngineVideoFrames _frames;
    private readonly string _video;

    public EngineVideoFramesTests()
    {
        Directory.CreateDirectory(_folder);
        _video = Path.Combine(_folder, "7.mp4");
        File.WriteAllBytes(_video, [1, 2, 3]);
        _frames = new EngineVideoFrames(new EngineMedia(_engine, _folder), _maker);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    public async Task AFrame_IsMadeOnceAndCountedByTheCore()
    {
        var (path, made) = await _frames.GetAsync(7, _video);

        Assert.AreEqual(_video + ".frame.jpg", path);
        Assert.IsTrue(made);
        CollectionAssert.AreEqual(Jpeg, File.ReadAllBytes(path!));
        Assert.IsFalse(File.Exists(path + ".part"), "no part file left");
        CollectionAssert.AreEqual(new[] { (7L, (long)Jpeg.Length) }, _engine.FramesKept);

        var again = await _frames.GetAsync(7, _video);

        Assert.AreEqual((path, false), again, "kept from before");
        Assert.AreEqual(1, _maker.Made);
    }

    [TestMethod]
    public async Task AFrameCutShortOrMissing_IsMadeAgain()
    {
        var (path, _) = await _frames.GetAsync(7, _video);
        File.WriteAllBytes(path!, [0xFF, 0xD8, 1]);

        Assert.AreEqual((path, true), await _frames.GetAsync(7, _video), "a damaged one");
        File.Delete(path!);
        Assert.AreEqual((path, true), await _frames.GetAsync(7, _video), "a missing one");
        Assert.AreEqual(3, _maker.Made);
        CollectionAssert.AreEqual(Jpeg, File.ReadAllBytes(path!));
    }

    [TestMethod]
    public async Task AVideoOutsideTheMediaFolder_GetsNoFrameBesideIt()
    {
        // The user's own video while its copy is made (d10 send test): nothing is written in their folder.
        var theirs = Path.Combine(Path.GetTempPath(), "people-frames-theirs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(theirs);
        try
        {
            var video = Path.Combine(theirs, "made-up.mp4");
            File.WriteAllBytes(video, [1, 2, 3]);

            Assert.AreEqual((null, false), await _frames.GetAsync(7, video));
            Assert.IsFalse(File.Exists(EngineVideoFrames.PathFor(video)));
            Assert.AreEqual(0, _maker.Made);
            Assert.IsEmpty(_engine.FramesKept);
        }
        finally
        {
            Directory.Delete(theirs, recursive: true);
        }
    }

    [TestMethod]
    public async Task AVideoFreedMeanwhile_LeavesNoFrame()
    {
        _engine.VideoGone = true;

        Assert.AreEqual((null, false), await _frames.GetAsync(7, _video));
        Assert.IsFalse(File.Exists(EngineVideoFrames.PathFor(_video)));
    }

    [TestMethod]
    public async Task AVideoWindowsCantRead_LeavesNothingAndTellsTheCoreNothing()
    {
        _maker.Fails = true;

        Assert.AreEqual((null, false), await _frames.GetAsync(7, _video));
        Assert.IsEmpty(Directory.GetFiles(_folder, "*.frame.jpg*"));
        Assert.IsEmpty(_engine.FramesKept);
    }

    [TestMethod]
    public async Task OnlyOneFrame_IsMadeAtATime()
    {
        var videos = Enumerable.Range(1, 4).Select(n => Path.Combine(_folder, $"{n}.mp4")).ToList();
        foreach (var video in videos) File.WriteAllBytes(video, [1]);
        _maker.Delay = TimeSpan.FromMilliseconds(30);

        var all = await Task.WhenAll(videos.Select((video, n) => _frames.GetAsync(n + 1, video)));

        Assert.IsTrue(all.All(frame => frame.Path is not null));
        Assert.AreEqual(1, _maker.MostAtOnce);
    }

    [TestMethod]
    public void OnlyAWholeJpeg_CountsAsKept()
    {
        var path = Path.Combine(_folder, "x.jpg");
        Assert.IsFalse(EngineVideoFrames.IsWhole(path), "none");
        File.WriteAllBytes(path, [0xFF, 0xD8]);
        Assert.IsFalse(EngineVideoFrames.IsWhole(path), "too short");
        File.WriteAllBytes(path, [0xFF, 0xD8, 0, 0xFF, 0xD8]);
        Assert.IsFalse(EngineVideoFrames.IsWhole(path), "cut short");
        File.WriteAllBytes(path, Jpeg);
        Assert.IsTrue(EngineVideoFrames.IsWhole(path));
    }

    private sealed class Maker : IVideoFrameMaker
    {
        private int _now;

        public int Made { get; private set; }

        public int MostAtOnce { get; private set; }

        public bool Fails { get; set; }

        public TimeSpan Delay { get; set; }

        public async Task<VideoFrameMade> MakeAsync(string video, string jpeg, int maxWidth, CancellationToken ct = default)
        {
            Assert.AreEqual(EngineVideoFrames.Width, maxWidth);
            var now = Interlocked.Increment(ref _now);
            MostAtOnce = Math.Max(MostAtOnce, now);
            try
            {
                await Task.Delay(Delay, ct);
                if (Fails) return new VideoFrameMade(VideoFrameWay.None, 0, 0);
                Made++;
                await File.WriteAllBytesAsync(jpeg, Jpeg, ct);
                return new VideoFrameMade(VideoFrameWay.SourceReader, 1280, 720);
            }
            finally
            {
                Interlocked.Decrement(ref _now);
            }
        }
    }
}
