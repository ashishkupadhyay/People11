using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Sending files (plan-09 D4b) on the fake core, with made-up paths and words (SEC-REL-03).</summary>
[TestClass]
public sealed class ComposerFilesTests
{
    private const long Ana = 5;
    private const string Folder = @"C:\made-up\media";

    /// <summary>Gives each photo a made-up standard copy, as Windows' decoders would; none for <see cref="Unreadable"/>.</summary>
    private sealed class FakePreparer : IMediaPreparer
    {
        public string? Unreadable { get; init; }

        public List<string> Prepared { get; } = [];

        /// <summary>A video's copies wait for it, when set: a photo can be sent meanwhile (d15).</summary>
        public TaskCompletionSource? VideoGate { get; set; }

        /// <summary>The quality each file was prepared at, in order.</summary>
        public List<SendQuality> Qualities { get; } = [];

        public async Task<PreparedMedia?> PrepareAsync(AttachedFile file, SendQuality quality = SendQuality.Standard, CancellationToken ct = default, IProgress<int>? copied = null)
        {
            var hd = quality == SendQuality.Hd;
            Prepared.Add(file.Name);
            Qualities.Add(quality);
            if (file.Name == Unreadable) return null;
            // Original never converts (UX-CHAT-131): as it is, or nothing, and it goes as a document.
            if (quality == SendQuality.Original)
                return NotAsItIs.Contains(file.Name) ? null : new PreparedMedia(file.Path, 1280, 720, file.IsVideo ? 4200 : 0, null, Temporary: false);
            if (file.IsVideo)
            {
                copied?.Report(50);
                if (VideoGate is { } gate) await gate.Task;
                copied?.Report(100);
            }
            return file.IsPicture
                ? new PreparedMedia(file.Path + ".standard.jpg", 1600, 1200, 0, [0xFF, 0xD8, 0xFF], Temporary: false)
                {
                    Hd = hd ? new HdCopy(file.Path + ".hd.jpg", 4000, 3000, Temporary: true) : null,
                }
                : file.IsVideo && hd && !AsItIs.Contains(file.Name)
                    ? new PreparedMedia(file.Path + ".standard.mp4", 850, 478, 4200, null, Temporary: true) { HdFollows = hd }
                    : new PreparedMedia(file.Path, 1280, 720, file.IsVideo ? 4200 : 0, null, Temporary: false);
        }

        /// <summary>The copies Windows was asked for (the core couldn't read a file for its place), in order.</summary>
        public List<(string Name, SendQuality Quality)> Copied { get; } = [];

        /// <summary>Files Windows can't copy either.</summary>
        public HashSet<string> NoCopy { get; } = [];

        public Task<PreparedMedia?> CopyAsync(AttachedFile file, SendQuality quality, CancellationToken ct = default, IProgress<int>? copied = null)
        {
            Copied.Add((file.Name, quality));
            return Task.FromResult(NoCopy.Contains(file.Name) ? null : (PreparedMedia?)new PreparedMedia(file.Path + ".copy", 1280, 720, 0, null, Temporary: true));
        }

        /// <summary>What Windows reads of a HEIC photo's place, by name; it can't tell when absent.</summary>
        public Dictionary<string, bool> SaysWhere { get; } = [];

        public Task<bool?> SaysWhereAsync(AttachedFile file, CancellationToken ct = default) =>
            Task.FromResult(SaysWhere.TryGetValue(file.Name, out var says) ? says : (bool?)null);

        /// <summary>Videos that go as they are with HD on (VideoCopy.Fits): no HD copy follows them. Without HD every video goes as it is here.</summary>
        public HashSet<string> AsItIs { get; } = [];

        /// <summary>Videos Windows can't make an HD copy of.</summary>
        public HashSet<string> NoHdCopy { get; } = [];

        public List<string> HdMade { get; } = [];

        /// <summary>Videos whose HD copy takes until it is stopped.</summary>
        public HashSet<string> SlowHdCopy { get; } = [];

        public async Task<HdCopy?> HdOfVideoAsync(AttachedFile video, CancellationToken ct = default, IProgress<int>? made = null)
        {
            HdMade.Add(video.Name);
            if (NoHdCopy.Contains(video.Name)) return null;
            if (SlowHdCopy.Contains(video.Name)) await Task.Delay(Timeout.Infinite, ct);
            // Halfway, as Windows' transcoder tells; a Progress posts it, so it has time to arrive.
            made?.Report(50);
            if (made is not null) await Task.Delay(100);
            return new HdCopy(video.Path + ".720p.mp4", 1280, 720, Temporary: true);
        }

        /// <summary>What the panel reads of each photo; unknown when absent.</summary>
        public Dictionary<string, bool> PhotoHd { get; } = [];

        /// <summary>Photos and videos Original can't send as they are (a HEIC photo, an AV1 video): they go as documents.</summary>
        public HashSet<string> NotAsItIs { get; } = [];

        public Task<(bool HdMatters, bool AsItIs)?> PhotoHdMattersAsync(AttachedFile photo, CancellationToken ct = default) =>
            Task.FromResult(PhotoHd.TryGetValue(photo.Name, out var matters) ? (matters, !NotAsItIs.Contains(photo.Name)) : ((bool, bool)?)null);

        /// <summary>What the panel reads of each video's HD; true when absent.</summary>
        public bool VideoHd { get; set; } = true;

        /// <summary>The panel's frame of a video, when set; none by default.</summary>
        public string? Frame { get; set; }

        public Task<VideoPreview?> PreviewAsync(AttachedFile video, CancellationToken ct = default) =>
            Task.FromResult(Frame is { } frame
                ? new VideoPreview(frame, 4200, 700_000, 1_400_000) { HdMatters = VideoHd, OriginalBytes = 2_000_000, AsItIs = !NotAsItIs.Contains(video.Name) }
                : null);

        public string NewPath(string extension) => $@"C:\made-up\new{extension}";
    }

    private static CandidateFile File(string name, long size = 1000) => new($@"C:\made-up\{name}", name, size);

    private static (FakeEngine Engine, Composer Composer, FakePreparer Preparer) Open(string? unreadable = null)
    {
        var engine = new FakeEngine();
        var preparer = new FakePreparer { Unreadable = unreadable };
        var composer = new Composer(engine) { Preparer = preparer, MediaFolder = Folder };
        composer.Show(Ana, ChatWriting.Yes);
        return (engine, composer, preparer);
    }

    [TestMethod]
    public async Task AttachAsync_OpensThePanelWithTheTextAsTheFirstCaption()
    {
        var (_, composer, _) = Open();
        composer.Text = " made up words ";

        var added = await composer.AttachAsync([File("one.jpg"), File("two.mp4")]);

        Assert.IsNotNull(added);
        Assert.IsFalse(added.LeftSomethingOut);
        Assert.IsTrue(composer.Attached.IsOpen);
        Assert.HasCount(2, composer.Attached.Files);
        Assert.AreEqual("made up words", composer.Attached.Files[0].Caption);
        Assert.AreEqual(string.Empty, composer.Text, "the text went with the files");
        Assert.AreSame(composer.Attached.Files[0], composer.Attached.Selected);
    }

    [TestMethod]
    public async Task CloseAttachments_PutsTheFirstCaptionBackInTheBox()
    {
        var (engine, composer, _) = Open();
        composer.Text = "kept";
        await composer.AttachAsync([File("one.jpg")]);
        composer.Attached.Files[0].Caption = "kept, and more";

        composer.CloseAttachments();

        Assert.IsFalse(composer.Attached.IsOpen);
        Assert.AreEqual("kept, and more", composer.Text, "Esc keeps the text");
        Assert.IsEmpty(engine.FilesSent);
    }

    [TestMethod]
    public async Task SendFilesAsync_TwoOrMorePhotosAndVideos_GoAsOneAlbumEachWithItsCaption()
    {
        var (engine, composer, _) = Open();
        await composer.AttachAsync([File("one.jpg"), File("two.mp4"), File("notes.pdf")]);
        composer.Attached.Files[1].Caption = "second";
        var sent = new List<long>();
        composer.Sent += (_, id) => sent.Add(id);

        await composer.SendFilesAsync();

        Assert.AreEqual((Ana, 1, 1), engine.Albums.Single());
        Assert.HasCount(3, engine.FilesSent);
        var (photo, video, document) = (Sent(engine, OutgoingKind.Image), Sent(engine, OutgoingKind.Video), Sent(engine, OutgoingKind.Document));
        Assert.AreEqual(OutgoingKind.Image, photo.Kind);
        Assert.AreEqual(@"C:\made-up\one.jpg.standard.jpg", photo.Path, "the standard copy goes (choice A)");
        Assert.AreEqual((1600, 1200), (photo.Width, photo.Height));
        Assert.IsNotNull(photo.Album);
        Assert.AreEqual(photo.Album, video.Album, "one album");
        Assert.AreEqual("second", video.Caption, "each its own caption (choice F)");
        Assert.AreEqual(4200, video.DurationMs);
        Assert.AreEqual(OutgoingKind.Document, document.Kind);
        Assert.IsNull(document.Album, "a document isn't in an album");
        Assert.AreEqual("notes.pdf", document.FileName);
        Assert.HasCount(3, sent, "each bubble shows as it is stored");
        CollectionAssert.AreEqual(new[] { engine.FilesStarted[0].Id, engine.FilesStarted[1].Id }, sent.Take(2).ToArray(), "in the panel's order");
        Assert.IsFalse(composer.Attached.IsOpen);
    }

    private static OutgoingFile Sent(FakeEngine engine, OutgoingKind kind) => engine.FilesSent.Single(sent => sent.File.Kind == kind).File;

    [TestMethod]
    public async Task SendFilesAsync_PhotosAndVideos_ShowBeforeTheirCopiesAreMade()
    {
        var (engine, composer, preparer) = Open();
        var media = new EngineMedia(engine, Folder);
        composer = new Composer(engine) { Preparer = preparer, MediaFolder = Folder, Media = media };
        composer.Show(Ana, ChatWriting.Yes);
        await composer.AttachAsync([File("one.jpg"), File("two.mp4")]);
        var preparedAtFirstBubble = -1;
        composer.Sent += (_, _) => preparedAtFirstBubble = preparedAtFirstBubble < 0 ? preparer.Prepared.Count : preparedAtFirstBubble;

        await composer.SendFilesAsync();

        Assert.AreEqual(0, preparedAtFirstBubble, "the bubble shows before Windows makes the copy (d9 retest)");
        Assert.AreEqual(@"C:\made-up\one.jpg", engine.FilesStarted[0].File.Path, "the user's own file meanwhile");
        Assert.AreEqual(@"C:\made-up\one.jpg", media.PreparingFile(engine.FilesStarted[0].Id)?.Path);
        Assert.AreEqual(engine.FilesStarted[0].File.Album, engine.FilesStarted[1].File.Album, "one album from the start");
        Assert.AreEqual(@"C:\made-up\one.jpg.standard.jpg", engine.FilesSent[0].File.Path, "then its copy goes");
        CollectionAssert.AreEqual(new[] { "one.jpg", "two.mp4" }, preparer.Prepared);
    }

    [TestMethod]
    public async Task AttachAsync_AVideo_TakesTheSizeItsMessageWillHave()
    {
        var (_, composer, preparer) = Open();
        preparer.Frame = @"C:\made-up\temp\two.frame.jpg";

        await composer.AttachAsync([File("two.mp4", 4_600_000)]);

        var video = composer.Attached.Files[0];
        Assert.AreEqual(((long, long, long)?)(700_000L, 1_400_000L, 2_000_000L), video.SentBytes);
        Assert.AreEqual(MessageText.Size(700_000), video.SizeText);
    }

    [TestMethod]
    public async Task SendFilesAsync_AVideo_ShowsThePanelsFrameMeanwhile()
    {
        var (engine, composer, preparer) = Open();
        preparer.Frame = @"C:\made-up\temp\two.frame.jpg";
        var media = new EngineMedia(engine, Folder);
        composer = new Composer(engine) { Preparer = preparer, MediaFolder = Folder, Media = media };
        composer.Show(Ana, ChatWriting.Yes);
        await composer.AttachAsync([File("one.jpg"), File("two.mp4")]);
        string? frameAtBubble = null, photoFrameAtBubble = "unset";
        composer.Sent += (_, id) =>
        {
            if (id == engine.FilesStarted[0].Id) photoFrameAtBubble = media.PreparingFile(id)?.Frame;
            else frameAtBubble = media.PreparingFile(id)?.Frame;
        };

        await composer.SendFilesAsync();

        Assert.AreEqual(@"C:\made-up\temp\two.frame.jpg", frameAtBubble, "the video's bubble shows the panel's frame, not one made beside the user's file");
        Assert.IsNull(photoFrameAtBubble, "a photo shows itself");
    }

    /// <summary>
    /// d15: the 50-minute video's ring turned for 5 minutes without a value, without its length. Its
    /// bubble has the length from the start, and hears how far its copies are.
    /// </summary>
    [TestMethod]
    public async Task SendFilesAsync_AVideo_HasItsLengthAtOnceAndTellsHowFarItsCopiesAre()
    {
        var (engine, composer, preparer) = Open();
        preparer.Frame = @"C:\made-up\temp\two.frame.jpg";
        var media = new EngineMedia(engine, Folder);
        composer = new Composer(engine) { Preparer = preparer, MediaFolder = Folder, Media = media };
        composer.Show(Ana, ChatWriting.Yes);
        await composer.AttachAsync([File("two.mp4")]);
        var done = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heard = new System.Collections.Concurrent.ConcurrentQueue<UploadProgress>();
        media.Copied += (_, progress) =>
        {
            heard.Enqueue(progress);
            if (progress.Done == 100) done.TrySetResult(progress.Message);
        };

        await composer.SendFilesAsync();
        var id = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(4200, engine.FilesStarted[0].File.DurationMs, "the panel's length, before the copies");
        Assert.AreEqual(engine.FilesStarted[0].Id, id);
        Assert.IsTrue(heard.All(progress => progress.Phase == UploadPhase.Copying && progress.Total == 100));
        Assert.Contains(50L, heard.Select(progress => progress.Done).ToList());
    }

    /// <summary>
    /// d15: a photo the phone showed without its blurred picture. One sent while a video's copies are
    /// made keeps its small picture, and goes before the video.
    /// </summary>
    [TestMethod]
    public async Task SendFilesAsync_APhotoWhileAVideoIsCopied_GoesWithItsSmallPicture()
    {
        var (engine, composer, preparer) = Open();
        preparer.VideoGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await composer.AttachAsync([File("two.mp4")]);
        var video = composer.SendFilesAsync();
        await composer.AttachAsync([File("one.jpg")]);

        await composer.SendFilesAsync();

        var photo = engine.FilesSent.Single().File;
        Assert.AreEqual(OutgoingKind.Image, photo.Kind);
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0xD8, 0xFF }, photo.Thumbnail, "its small picture goes with it");
        Assert.IsFalse(video.IsCompleted, "the video's copies are still made");
        preparer.VideoGate.SetResult();
        await video;
        Assert.HasCount(2, engine.FilesSent);
    }

    [TestMethod]
    public async Task SendFilesAsync_ACopyNotStored_IsCounted()
    {
        var (engine, composer, _) = Open();
        await composer.AttachAsync([File("one.jpg")]);
        engine.FailNextFile = EngineError.Io;

        await composer.SendFilesAsync();

        Assert.HasCount(1, engine.FilesStarted, "its bubble showed");
        Assert.IsEmpty(engine.FilesSent);
        Assert.AreEqual(1, composer.FilesNotSent, "the line under the box says so; the core took the message away");
    }

    [TestMethod]
    public async Task SendFilesAsync_OnePhoto_GoesAloneAndAnswersTheReplyBar()
    {
        var (engine, composer, _) = Open();
        var answered = FakeEngine.Msg(42, 1_000);
        composer.Reply(answered);
        await composer.AttachAsync([File("one.png")]);

        await composer.SendFilesAsync();

        Assert.IsEmpty(engine.Albums);
        var file = engine.FilesSent.Single().File;
        Assert.AreEqual(42, file.Quoted);
        Assert.IsNull(file.Album);
        Assert.IsFalse(composer.IsReplying, "the bar closed");
    }

    [TestMethod]
    public async Task SendFilesAsync_WithHd_PhotosAndVideosGoWithTheirHdCopies()
    {
        var (engine, composer, _) = Open();
        await composer.AttachAsync([File("one.jpg"), File("two.mp4")]);
        Assert.IsTrue(composer.Attached.HasVisual);
        composer.Attached.Quality = SendQuality.Hd;

        await composer.SendFilesAsync();

        Assert.AreEqual(new HdCopy(@"C:\made-up\one.jpg.hd.jpg", 4000, 3000, Temporary: true), engine.FilesSent[0].File.Hd);
        Assert.AreEqual(@"C:\made-up\two.mp4.standard.mp4", engine.FilesSent[1].File.Path, "a video goes as its standard copy");
        Assert.IsNull(engine.FilesSent[1].File.Hd, "its message doesn't wait for its HD copy (31 Dec)");
        var (id, hdCopy, sentBefore) = Assert.ContainsSingle(engine.HdCopiesSent);
        Assert.AreEqual(engine.FilesStarted.Single(started => started.File.Kind == OutgoingKind.Video).Id, id, "it follows its own message");
        Assert.AreEqual(new HdCopy(@"C:\made-up\two.mp4.720p.mp4", 1280, 720, Temporary: true), hdCopy);
        Assert.AreEqual(2, sentBefore, "made once every file went");
        Assert.AreEqual(SendQuality.Standard, composer.Attached.Quality, "the next files start at Standard");
    }

    /// <summary>31 Dec: a video's message waited for both its copies, minutes for a long one.</summary>
    [TestMethod]
    public async Task SendFilesAsync_WithHd_EveryStandardCopyGoesBeforeAnyHdCopy_InTheAlbumsOrder()
    {
        var (engine, composer, preparer) = Open();
        await composer.AttachAsync([File("one.mp4"), File("two.jpg"), File("three.mp4"), File("four.mp4")]);
        preparer.AsItIs.Add("four.mp4");
        composer.Attached.Quality = SendQuality.Hd;

        await composer.SendFilesAsync();

        Assert.AreEqual((Ana, 1, 3), engine.Albums.Single(), "one album, one bubble each");
        Assert.HasCount(4, engine.FilesSent);
        CollectionAssert.AreEqual(new[] { "one.mp4", "three.mp4" }, preparer.HdMade, "in order; none for a video that goes as it is");
        Assert.HasCount(2, engine.HdCopiesSent);
        Assert.IsTrue(engine.HdCopiesSent.All(sent => sent.FilesSentBefore == 4), "after every standard copy");
        CollectionAssert.AreEqual(new[] { @"C:\made-up\one.mp4.720p.mp4", @"C:\made-up\three.mp4.720p.mp4" }, engine.HdCopiesSent.Select(sent => sent.Hd.Path).ToArray());
    }

    /// <summary>
    /// The tester's case (31 Dec, relayed by the coordinator; confirmed-behaviour.md): a long, light 720p video that
    /// goes as it is is uploaded once, with HD off and on. The rule is <c>VideoRulesTests</c>' test of the same name.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SendFilesAsync_ALongLight720pVideoThatGoesAsItIs_IsUploadedOnce(bool hd)
    {
        var (engine, composer, preparer) = Open();
        preparer.AsItIs.Add("long.mp4");
        await composer.AttachAsync([File("long.mp4", 52_987_874)]);
        if (hd) composer.Attached.Quality = SendQuality.Hd;

        await composer.SendFilesAsync();

        var sent = Assert.ContainsSingle(engine.FilesSent).File;
        Assert.AreEqual(@"C:\made-up\long.mp4", sent.Path, "the file itself, no copy");
        Assert.AreEqual(OutgoingKind.Video, sent.Kind);
        Assert.IsNull(sent.Hd);
        Assert.IsEmpty(preparer.HdMade, "no HD copy is made");
        Assert.IsEmpty(engine.HdCopiesSent, "one upload");
    }

    [TestMethod]
    public async Task SendFilesAsync_WithHd_AVideoWithoutAnHdCopy_GoesAsItsStandardCopyAlone()
    {
        // Windows couldn't make one, or the user deleted or cancelled the message meanwhile (the core says no).
        var (engine, composer, preparer) = Open();
        await composer.AttachAsync([File("one.mp4"), File("two.mp4")]);
        preparer.NoHdCopy.Add("one.mp4");
        engine.HdAnswer = false;
        composer.Attached.Quality = SendQuality.Hd;

        await composer.SendFilesAsync();

        Assert.HasCount(2, engine.FilesSent);
        Assert.AreEqual(0, composer.FilesNotSent, "the standard copies went: nothing failed");
        var (_, hd, _) = Assert.ContainsSingle(engine.HdCopiesSent, "none for the one Windows couldn't copy");
        Assert.AreEqual(@"C:\made-up\two.mp4.720p.mp4", hd.Path);
    }

    /// <summary>
    /// d16: nothing said an HD copy was coming, and a quit lost it unsaid. While it is made its bubble hears
    /// how far it is, and the quit question counts it; once it ends, stored or not, neither does.
    /// </summary>
    [TestMethod]
    public async Task SendFilesAsync_WithHd_TheHdCopyBeingMadeIsCountedAndTold_UntilItEnds()
    {
        var (engine, _, preparer) = Open();
        var media = new EngineMedia(engine, Folder);
        var composer = new Composer(engine) { Preparer = preparer, MediaFolder = Folder, Media = media };
        composer.Show(Ana, ChatWriting.Yes);
        await composer.AttachAsync([File("one.mp4"), File("two.mp4")]);
        preparer.NoHdCopy.Add("one.mp4");
        composer.Attached.Quality = SendQuality.Hd;
        var told = new List<(long Message, int? Percent, bool Stored)>();
        var counted = new List<int>();
        media.HdCopyChanged += (_, change) => { told.Add(change); counted.Add(media.HdCopiesMaking); };

        await composer.SendFilesAsync();

        var (one, two) = (engine.FilesStarted[0].Id, engine.FilesStarted[1].Id);
        // Progress<int> may run its report on the pool: wait for it, then check that a late one changes nothing.
        for (var i = 0; i < 100 && told.Count(change => change.Message == two) < 3; i++) await Task.Delay(10);
        CollectionAssert.AreEqual(new (long, int?, bool)[] { (one, 0, false), (one, null, false) }, told.Where(change => change.Message == one).ToArray(), "none made: no badge");
        CollectionAssert.AreEqual(new (long, int?, bool)[] { (two, 0, false), (two, 50, false), (two, null, true) }, told.Where(change => change.Message == two).ToArray());
        Assert.AreEqual(1, counted[0], "counted while it is made");
        Assert.AreEqual(0, media.HdCopiesMaking, "and not after");
        media.HdCopying(two, 80);
        Assert.AreEqual(0, media.HdCopiesMaking, "a report after the end adds nothing");
        Assert.IsNull(media.HdCopyPercent(two));
    }

    /// <summary>e4: the ring's cancel while the HD copy is made stops only it; the standard copy went.</summary>
    [TestMethod]
    public async Task SendFilesAsync_WithHd_StoppingTheHdCopy_SendsNoHdCopy_AndEndsIt()
    {
        var (engine, _, preparer) = Open();
        var media = new EngineMedia(engine, Folder);
        var composer = new Composer(engine) { Preparer = preparer, MediaFolder = Folder, Media = media };
        composer.Show(Ana, ChatWriting.Yes);
        await composer.AttachAsync([File("one.mp4")]);
        preparer.SlowHdCopy.Add("one.mp4");
        composer.Attached.Quality = SendQuality.Hd;
        var told = new List<(long Message, int? Percent, bool Stored)>();
        media.HdCopyChanged += (_, change) =>
        {
            told.Add(change);
            if (change.Percent == 0) Assert.IsTrue(media.StopHdCopy(change.Message), "it is being made");
        };

        await composer.SendFilesAsync();

        var one = engine.FilesStarted[0].Id;
        Assert.AreEqual((one, (int?)null, false), told[^1], "ended, none stored");
        Assert.IsEmpty(engine.HdCopiesSent);
        Assert.IsFalse(media.StopHdCopy(one), "nothing to stop after it ended");
        Assert.AreEqual(0, composer.FilesNotSent, "the standard copy went");
    }

    [TestMethod]
    public async Task SendFilesAsync_WithoutHd_NoHdCopyIsMade()
    {
        var (engine, composer, preparer) = Open();
        await composer.AttachAsync([File("one.mp4")]);

        await composer.SendFilesAsync();

        Assert.IsNull(engine.FilesSent.Single().File.Hd);
        Assert.IsEmpty(preparer.HdMade);
        Assert.IsEmpty(engine.HdCopiesSent);
    }

    /// <summary>The panel's HD button reads each photo and video by the rules sending follows (UX-CHAT-130).</summary>
    [TestMethod]
    public async Task AttachAsync_ReadsWhetherHdMakesADifference_AndTheButtonGreysOut()
    {
        var (_, composer, preparer) = Open();
        preparer.PhotoHd["small.jpg"] = false;
        preparer.VideoHd = false;
        preparer.Frame = @"C:\made-up\frame.jpg";

        await composer.AttachAsync([File("small.jpg"), File("clip.mp4")]);
        await Task.Yield();

        Assert.IsFalse(composer.Attached.Files[0].HdMatters);
        Assert.IsFalse(composer.Attached.Files[1].HdMatters);
        Assert.IsFalse(composer.Attached.CanHd);
        Assert.AreEqual("EngineSendHdNoDifferenceBoth", composer.Attached.NoHdKey);

        preparer.PhotoHd["large.jpg"] = true;
        await composer.AttachAsync([File("large.jpg")]);
        await Task.Yield();
        Assert.IsTrue(composer.Attached.CanHd, "one photo it makes a difference for");
    }

    [TestMethod]
    public async Task SendFilesAsync_APhotoWindowsCantRead_GoesAsADocumentAsItIs()
    {
        var (engine, composer, _) = Open(unreadable: "odd.heic");
        await composer.AttachAsync([File("odd.heic")]);

        await composer.SendFilesAsync();

        var file = engine.FilesSent.Single().File;
        Assert.AreEqual(OutgoingKind.Document, file.Kind);
        Assert.AreEqual(@"C:\made-up\odd.heic", file.Path);
        Assert.IsTrue(file.Clean, "People turned it into a document: its place comes out where the core can read it (UX-CHAT-131)");
    }

    /// <summary>UX-CHAT-131: Standard, HD or Original goes to every photo and video; Original makes no HD copy.</summary>
    [TestMethod]
    public async Task SendFilesAsync_WithOriginal_EveryPhotoAndVideoIsPreparedAsItIs_AndNoHdCopyFollows()
    {
        var (engine, composer, preparer) = Open();
        await composer.AttachAsync([File("one.jpg"), File("two.mp4"), File("notes.pdf")]);
        composer.Attached.Quality = SendQuality.Original;

        await composer.SendFilesAsync();

        CollectionAssert.AreEqual(new[] { "notes.pdf", "one.jpg", "two.mp4" }, preparer.Prepared, "the document first, with its file");
        CollectionAssert.AreEqual(new[] { SendQuality.Standard, SendQuality.Original, SendQuality.Original }, preparer.Qualities, "a document goes as it is");
        Assert.HasCount(3, engine.FilesSent);
        Assert.IsEmpty(preparer.HdMade);
        Assert.IsEmpty(engine.HdCopiesSent);
        Assert.IsTrue(engine.FilesSent.All(sent => sent.File.Kind != OutgoingKind.Image || !sent.File.Clean), "a photo is no document: the core always cleans it");
        Assert.IsFalse(engine.FilesSent.Single(sent => sent.File.Kind == OutgoingKind.Document).File.Clean, "a document the user chose goes byte for byte");
        Assert.AreEqual(SendQuality.Standard, composer.Attached.Quality, "the next set starts at Standard");
    }

    /// <summary>UX-CHAT-131: the core couldn't read a file that went as it is for its place; a copy Windows makes goes in its place.</summary>
    [TestMethod]
    [DataRow(SendQuality.Standard)]
    [DataRow(SendQuality.Hd)]
    public async Task SendFilesAsync_AFileTheCoreCantClean_GoesAsACopyAtItsQuality(SendQuality quality)
    {
        var (engine, composer, preparer) = Open();
        preparer.AsItIs.Add("one.mp4");
        await composer.AttachAsync([File("one.mp4")]);
        composer.Attached.Quality = quality;
        engine.FailNextFile = EngineError.Unclean;

        await composer.SendFilesAsync();

        Assert.AreEqual(("one.mp4", quality), Assert.ContainsSingle(preparer.Copied));
        var sent = Assert.ContainsSingle(engine.FilesSent).File;
        Assert.AreEqual(OutgoingKind.Video, sent.Kind, "still one ordinary video message");
        Assert.AreEqual(@"C:\made-up\one.mp4.copy", sent.Path);
        Assert.AreEqual(0, composer.FilesNotSent);
    }

    /// <summary>Original never converts (31 Dec, the tester): one the core can't read for its place goes as a document instead of a copy.</summary>
    [TestMethod]
    public async Task SendFilesAsync_WithOriginal_AFileTheCoreCantClean_GoesAsADocumentUnconverted()
    {
        var (engine, composer, preparer) = Open();
        await composer.AttachAsync([File("one.mp4"), File("two.jpg")]);
        composer.Attached.Quality = SendQuality.Original;
        engine.FailNextFile = EngineError.Unclean;

        await composer.SendFilesAsync();

        Assert.IsEmpty(preparer.Copied, "Windows is never asked for a copy");
        var sent = engine.FilesSent.Select(file => file.File).ToList();
        Assert.HasCount(2, sent);
        var document = sent.Single(file => file.Kind == OutgoingKind.Document);
        Assert.AreEqual(@"C:\made-up\one.mp4", document.Path, "the file itself");
        Assert.IsTrue(document.Clean, "its place comes out where the core can read it");
        Assert.AreEqual(@"C:\made-up\two.jpg", sent.Single(file => file.Kind == OutgoingKind.Image).Path, "the other goes as it is");
    }

    /// <summary>
    /// UX-CHAT-131, per format: Original sends a JPEG or PNG photo and an H.264 or HEVC video as they are; every other
    /// one goes as a document, unconverted, and the panel says so before Send.
    /// </summary>
    [TestMethod]
    public async Task SendFilesAsync_WithOriginal_WhatCantGoAsItIs_GoesAsADocumentUnconverted_AndThePanelSaysSo()
    {
        var (engine, composer, preparer) = Open();
        preparer.Frame = @"C:\made-up\frame.jpg";
        foreach (var name in new[] { "a.jpg", "b.png", "c.heic", "d.webp", "e.tiff", "f.bmp" }) preparer.PhotoHd[name] = true;
        preparer.NotAsItIs.UnionWith(["c.heic", "d.webp", "e.tiff", "f.bmp", "h.mp4"]);
        await composer.AttachAsync([File("a.jpg"), File("b.png"), File("c.heic"), File("d.webp"), File("e.tiff"), File("f.bmp"), File("g.mov"), File("h.mp4")]);
        await Task.Yield();
        var attached = composer.Attached.Files.ToList();

        Assert.IsFalse(attached.Any(file => file.GoesAsDocument), "Standard: copies, as before");
        composer.Attached.Quality = SendQuality.Original;
        CollectionAssert.AreEqual(new[] { false, false, true, true, true, true, false, true }, attached.Select(file => file.GoesAsDocument).ToArray(), "the panel's line says so");

        await composer.SendFilesAsync();

        var sent = engine.FilesSent.Select(file => file.File).ToDictionary(file => System.IO.Path.GetFileName(file.Path));
        foreach (var name in new[] { "c.heic", "d.webp", "e.tiff", "f.bmp", "h.mp4" })
        {
            Assert.AreEqual(OutgoingKind.Document, sent[name].Kind, name);
            Assert.IsTrue(sent[name].Clean, name + ": its place out where the core can");
        }
        Assert.AreEqual(OutgoingKind.Image, sent["a.jpg"].Kind);
        Assert.AreEqual(OutgoingKind.Image, sent["b.png"].Kind);
        Assert.AreEqual(OutgoingKind.Video, sent["g.mov"].Kind);
        Assert.IsTrue(preparer.Qualities.All(quality => quality == SendQuality.Original), "the documents aren't prepared at all");
        Assert.IsEmpty(preparer.Copied);
        Assert.IsEmpty(preparer.HdMade);
    }

    /// <summary>Sent before the panel read them: Original still converts nothing, and they go as documents.</summary>
    [TestMethod]
    public async Task SendFilesAsync_WithOriginal_BeforeThePanelReadThem_StillGoAsDocuments()
    {
        var (engine, composer, preparer) = Open();
        preparer.NotAsItIs.UnionWith(["c.heic", "h.mp4"]);
        await composer.AttachAsync([File("c.heic"), File("h.mp4")]);
        composer.Attached.Quality = SendQuality.Original;

        await composer.SendFilesAsync();

        var sent = engine.FilesSent.Select(file => file.File).ToList();
        Assert.HasCount(2, sent);
        Assert.IsTrue(sent.All(file => file.Kind == OutgoingKind.Document && file.Clean));
        CollectionAssert.AreEquivalent(new[] { @"C:\made-up\c.heic", @"C:\made-up\h.mp4" }, sent.Select(file => file.Path).ToArray(), "the files themselves");
    }

    /// <summary>UX-CHAT-131: an Original document whose place the core can't take out, but Windows reads, is counted on the line, without Remove.</summary>
    [TestMethod]
    public async Task AttachAsync_WithOriginal_ADocumentThatKeepsItsPlace_IsCountedWithoutRemove()
    {
        var (engine, composer, preparer) = Open();
        preparer.PhotoHd["a.heic"] = true;
        preparer.PhotoHd["b.webp"] = true;
        preparer.NotAsItIs.UnionWith(["a.heic", "b.webp"]);
        engine.Places[@"C:\made-up\a.heic"] = WhereTaken.Unknown;
        engine.Places[@"C:\made-up\b.webp"] = WhereTaken.Removable;
        preparer.SaysWhere["a.heic"] = true;
        await composer.AttachAsync([File("a.heic"), File("b.webp")]);
        await Task.Yield();
        Assert.AreEqual(0, composer.Attached.Located, "Standard: copies, which never keep a place");

        composer.Attached.Quality = SendQuality.Original;

        Assert.AreEqual(1, composer.Attached.Located, "the HEIC keeps it; the core takes the other's out");
        Assert.IsFalse(composer.Attached.CanRemoveLocation, "no Remove: People can't take it out");
        Assert.AreEqual("EngineSendIncludesLocation", composer.Attached.LocationKey(composer.Attached.Files[0]));
    }

    [TestMethod]
    public async Task SendFilesAsync_AFileNeitherCanClean_GoesAsADocumentInstead()
    {
        var (engine, composer, preparer) = Open();
        await composer.AttachAsync([File("one.mp4")]);
        preparer.NoCopy.Add("one.mp4");
        engine.FailNextFile = EngineError.Unclean;

        await composer.SendFilesAsync();

        var started = Assert.ContainsSingle(engine.FilesStarted);
        CollectionAssert.AreEqual(new[] { started.Id }, engine.UploadsCancelled, "its started message goes");
        var sent = Assert.ContainsSingle(engine.FilesSent).File;
        Assert.AreEqual(OutgoingKind.Document, sent.Kind);
        Assert.AreEqual(@"C:\made-up\one.mp4", sent.Path);
        Assert.IsTrue(sent.Clean);
    }

    /// <summary>31 Dec: the estimate is a few per cent off; a copy over the limit goes as a document, its place out.</summary>
    [TestMethod]
    public async Task SendFilesAsync_AVideosCopyOverTheLimit_GoesAsADocument()
    {
        var (engine, composer, _) = Open();
        await composer.AttachAsync([File("one.mp4")]);
        engine.FailNextFile = EngineError.TooLarge;

        await composer.SendFilesAsync();

        var sent = Assert.ContainsSingle(engine.FilesSent).File;
        Assert.AreEqual(OutgoingKind.Document, sent.Kind);
        Assert.IsTrue(sent.Clean);
        Assert.AreEqual(0, composer.FilesNotSent);
    }

    /// <summary>UX-CHAT-131: a photo or video the user sends as a document keeps its place unless they choose Remove.</summary>
    [TestMethod]
    public async Task AttachAsync_AsDocuments_SaysWhichHaveAPlace_AndRemoveCleansThem()
    {
        var (engine, composer, preparer) = Open();
        engine.Places[@"C:\made-up\a.jpg"] = WhereTaken.Removable;
        engine.Places[@"C:\made-up\b.heic"] = WhereTaken.Unknown;
        preparer.SaysWhere["b.heic"] = true;

        await composer.AttachAsync([File("a.jpg"), File("b.heic"), File("c.jpg"), File("d.pdf")], asDocuments: true);
        await Task.Yield();

        var (a, b, c) = (composer.Attached.Files[0], composer.Attached.Files[1], composer.Attached.Files[2]);
        Assert.AreEqual(WhereTaken.Removable, a.Where);
        Assert.AreEqual(WhereTaken.Kept, b.Where, "Windows reads it; the core can't take it out");
        Assert.AreEqual(WhereTaken.Nowhere, c.Where);
        Assert.IsNull(composer.Attached.Files[3].Where, "a PDF isn't asked");
        Assert.AreEqual(2, composer.Attached.Located);
        Assert.IsTrue(composer.Attached.CanRemoveLocation);

        composer.Attached.RemoveLocation();
        await composer.SendFilesAsync();

        var sent = engine.FilesSent.Select(file => file.File).ToList();
        Assert.HasCount(4, sent);
        Assert.IsTrue(sent.All(file => file.Kind == OutgoingKind.Document));
        CollectionAssert.AreEqual(new[] { true, false, false, false }, sent.Select(file => file.Clean).ToArray());
    }

    [TestMethod]
    public async Task SendFilesAsync_ADocumentWithAPlace_GoesByteForByteWithoutRemove()
    {
        var (engine, composer, _) = Open();
        engine.Places[@"C:\made-up\a.jpg"] = WhereTaken.Removable;
        await composer.AttachAsync([File("a.jpg")], asDocuments: true);
        await Task.Yield();
        Assert.AreEqual(1, composer.Attached.Located);

        await composer.SendFilesAsync();

        var sent = Assert.ContainsSingle(engine.FilesSent).File;
        Assert.AreEqual(@"C:\made-up\a.jpg", sent.Path);
        Assert.IsFalse(sent.Clean);
    }

    [TestMethod]
    public async Task SendFilesAsync_AFileNotStored_IsCountedAndTheOthersGo()
    {
        var (engine, composer, _) = Open();
        engine.FailNextFile = EngineError.Io;
        await composer.AttachAsync([File("one.pdf"), File("two.pdf")]);
        await composer.SendFilesAsync();

        Assert.AreEqual(1, composer.FilesNotSent);
        Assert.IsTrue(composer.HasProblem, "the line under the box says so");
        Assert.AreEqual("two.pdf", engine.FilesSent.Single().File.FileName);
    }

    [TestMethod]
    public async Task AttachAsync_OverTheLimits_LeavesOutOrSendsAsDocuments()
    {
        var (engine, composer, _) = Open();
        engine.Limits = new MediaLimits(Image: 100, Video: 100, Audio: 100, Document: 1_000);

        var added = await composer.AttachAsync([File("long.mp3", 500), File("huge.zip", 5_000), File("photo.jpg", 500), File("big.mp4", 500)]);

        Assert.IsNotNull(added);
        CollectionAssert.AreEqual(new[] { "huge.zip" }, added.TooLarge.ToList());
        CollectionAssert.AreEqual(new[] { "long.mp3" }, added.AsDocuments.ToList());
        Assert.AreEqual(OutgoingKind.Document, composer.Attached.Files[0].Kind);
        Assert.AreEqual(OutgoingKind.Image, composer.Attached.Files[1].Kind, "a photo goes as its standard copy");
        Assert.AreEqual(OutgoingKind.Video, composer.Attached.Files[2].Kind, "31 Dec: a video's limit is its copy's");

        // Cancel on "Send as document": the audio file goes out of the panel; the photo and the video stay.
        composer.TakeOut(added.Downgraded);
        Assert.HasCount(2, composer.Attached.Files);
        Assert.IsTrue(composer.Attached.IsOpen);
    }

    /// <summary>31 Dec: a video over the limit is a video until its copy is known; one that goes over it goes as a document, said before Send.</summary>
    [TestMethod]
    public async Task SendFilesAsync_AVideoThatGoesOverTheLimit_GoesAsADocumentOutsideTheAlbum()
    {
        var (engine, composer, preparer) = Open();
        engine.Limits = new MediaLimits(Image: 1_000, Video: 1_000, Audio: 1_000, Document: 100_000);
        await composer.AttachAsync([File("big.mp4", 5_000), File("one.jpg"), File("two.jpg")]);
        Assert.IsTrue(composer.Attached.Files[0].GoesAsDocument, "no estimate: its own size");

        await composer.SendFilesAsync();

        Assert.AreEqual((Ana, 2, 0), engine.Albums.Single(), "the photos' album leaves it out");
        var video = engine.FilesSent.Single(sent => sent.File.FileName == "big.mp4").File;
        Assert.AreEqual(OutgoingKind.Document, video.Kind);
        Assert.IsTrue(video.Clean, "People turned it: its place comes out");
        CollectionAssert.DoesNotContain(preparer.Prepared, "big.mp4", "no copy is made of a file that goes as it is");
    }

    [TestMethod]
    public async Task TakeOut_TheLastFileClosesThePanelAndPutsTheTextBack()
    {
        var (engine, composer, _) = Open();
        engine.Limits = new MediaLimits(Image: 100, Video: 100, Audio: 100, Document: 1_000);
        composer.Text = "kept";

        var added = await composer.AttachAsync([File("long.mp3", 500)]);
        composer.TakeOut(added!.Downgraded);

        Assert.IsFalse(composer.Attached.IsOpen);
        Assert.AreEqual("kept", composer.Text);
    }

    [TestMethod]
    public async Task AttachAsync_WhereTheUserCantWrite_AddsNothing()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine) { MediaFolder = Folder };
        composer.Show(Ana, ChatWriting.AdminsOnly);

        Assert.IsNull(await composer.AttachAsync([File("one.jpg")]));
        Assert.IsFalse(composer.Attached.IsOpen);
    }

    [TestMethod]
    public async Task Leave_WithThePanelOpen_KeepsTheCaptionAsTheDraft()
    {
        var (engine, composer, _) = Open();
        composer.Text = "draft";
        await composer.AttachAsync([File("one.jpg")]);

        composer.Show(Ana + 1, ChatWriting.Yes);

        Assert.IsFalse(composer.Attached.IsOpen);
        Assert.IsTrue(engine.DraftsSaved.Any(saved => saved is { Chat: Ana, Text: "draft", Leaving: true }));
    }
}
