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

        public async Task<PreparedMedia?> PrepareAsync(AttachedFile file, bool hd = false, CancellationToken ct = default, IProgress<int>? copied = null)
        {
            Prepared.Add(file.Name);
            if (file.Name == Unreadable) return null;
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
                : file.IsVideo && hd
                    ? new PreparedMedia(file.Path + ".720p.mp4", 1280, 720, 4200, null, Temporary: true) { Hd = new HdCopy(file.Path, 1920, 1080, Temporary: false) }
                    : new PreparedMedia(file.Path, 1280, 720, file.IsVideo ? 4200 : 0, null, Temporary: false);
        }

        /// <summary>The panel's frame of a video, when set; none by default.</summary>
        public string? Frame { get; set; }

        public Task<VideoPreview?> PreviewAsync(AttachedFile video, CancellationToken ct = default) =>
            Task.FromResult(Frame is { } frame ? new VideoPreview(frame, 4200, 700_000, 1_400_000) : null);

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
        Assert.AreEqual((700_000L, 1_400_000L), video.SentBytes);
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
        composer.Attached.Hd = true;

        await composer.SendFilesAsync();

        Assert.AreEqual(new HdCopy(@"C:\made-up\one.jpg.hd.jpg", 4000, 3000, Temporary: true), engine.FilesSent[0].File.Hd);
        Assert.AreEqual(@"C:\made-up\two.mp4.720p.mp4", engine.FilesSent[1].File.Path, "a video goes as its 720p copy");
        Assert.AreEqual(new HdCopy(@"C:\made-up\two.mp4", 1920, 1080, Temporary: false), engine.FilesSent[1].File.Hd, "with the file as its HD copy");
        Assert.AreEqual(0, composer.VideosPreparing);
        Assert.IsFalse(composer.Attached.Hd, "the next files start without");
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

        var added = await composer.AttachAsync([File("big.mp4", 500), File("huge.zip", 5_000), File("photo.jpg", 500)]);

        Assert.IsNotNull(added);
        CollectionAssert.AreEqual(new[] { "huge.zip" }, added.TooLarge.ToList());
        CollectionAssert.AreEqual(new[] { "big.mp4" }, added.AsDocuments.ToList());
        Assert.AreEqual(OutgoingKind.Document, composer.Attached.Files[0].Kind);
        Assert.AreEqual(OutgoingKind.Image, composer.Attached.Files[1].Kind, "a photo goes as its standard copy");

        // Cancel on "Send as document": the video goes out of the panel; the photo stays.
        composer.TakeOut(added.Downgraded);
        Assert.HasCount(1, composer.Attached.Files);
        Assert.IsTrue(composer.Attached.IsOpen);
    }

    [TestMethod]
    public async Task TakeOut_TheLastFileClosesThePanelAndPutsTheTextBack()
    {
        var (engine, composer, _) = Open();
        engine.Limits = new MediaLimits(Image: 100, Video: 100, Audio: 100, Document: 1_000);
        composer.Text = "kept";

        var added = await composer.AttachAsync([File("big.mp4", 500)]);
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
