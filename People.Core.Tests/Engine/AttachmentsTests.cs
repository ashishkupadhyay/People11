using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The preview's files (plan-09 D4b), with made-up paths (SEC-REL-03).</summary>
[TestClass]
public sealed class AttachmentsTests
{
    private static CandidateFile File(string name, long size = 1000, bool temporary = false) => new($@"C:\made-up\{name}", name, size, temporary);

    [TestMethod]
    [DataRow("a.JPG", OutgoingKind.Image)]
    [DataRow("a.png", OutgoingKind.Image)]
    [DataRow("a.heic", OutgoingKind.Image)]
    [DataRow("a.mp4", OutgoingKind.Video)]
    [DataRow("a.mov", OutgoingKind.Video)]
    [DataRow("a.mkv", OutgoingKind.Document)]
    [DataRow("a.mp3", OutgoingKind.Audio)]
    [DataRow("a.pdf", OutgoingKind.Document)]
    [DataRow("a", OutgoingKind.Document)]
    public void KindOf_GoesByTheExtension(string name, OutgoingKind expected)
    {
        Assert.AreEqual(expected, Attachments.KindOf(name));
        Assert.AreEqual(OutgoingKind.Document, Attachments.KindOf(name, asDocument: true), "the Document picker sends it as it is");
    }

    [TestMethod]
    public void Add_KeepsAtMostAnAlbumsWorth()
    {
        var attached = new Attachments();
        var files = Enumerable.Range(1, Attachments.Most + 2).Select(n => File($"{n}.jpg")).ToList();

        var added = attached.Add(files, MediaLimits.Fallback);

        Assert.HasCount(Attachments.Most, attached.Files);
        Assert.AreEqual(2, added.OverMost);
        Assert.IsFalse(attached.CanAdd);
    }

    [TestMethod]
    public void Add_AnAudioFileOverItsLimitIsAddedAsADocument_AVideoStaysAVideo()
    {
        var attached = new Attachments();
        var limits = MediaLimits.Fallback;

        var added = attached.Add([File("big.mp4", limits.Video + 1), File("long.mp3", limits.Audio + 1), File("huge.zip", limits.Document + 1), File("one.jpg")], limits);

        var downgraded = Assert.ContainsSingle(added.Downgraded);
        Assert.AreEqual("long.mp3", downgraded.Name);
        Assert.AreEqual(OutgoingKind.Document, downgraded.Kind);
        CollectionAssert.AreEqual(new[] { "huge.zip" }, added.TooLarge.ToArray());
        Assert.AreEqual(limits.Document, added.DocumentLimit);
        Assert.HasCount(3, attached.Files);
        // 31 Dec: a video's limit is its copy's; a camera clip over it can have a small copy.
        Assert.AreEqual(OutgoingKind.Video, attached.Files[0].Kind);
        Assert.AreEqual(limits.Video, attached.Files[0].Limit);
        Assert.IsTrue(attached.HasVisual);
    }

    /// <summary>31 Dec: the limit is what goes at the chosen quality, the copy's for Standard and HD, the file's for Original (UX-CHAT-131).</summary>
    [TestMethod]
    public void GoesAsDocument_FollowsWhatGoesAtTheChosenQuality()
    {
        var attached = new Attachments();
        var limits = new MediaLimits(Image: 1_000, Video: 10_000, Audio: 1_000, Document: 1_000_000);
        attached.Add([File("camera.mp4", 50_000), File("photo.jpg", 5_000), File("small.jpg", 500)], limits);
        var (video, photo, small) = (attached.Files[0], attached.Files[1], attached.Files[2]);
        Assert.IsTrue(video.GoesAsDocument, "its own size until it is read");

        video.SentBytes = (8_000, 9_000, 50_000);
        Assert.IsFalse(video.GoesAsDocument, "its standard copy is under the limit");
        Assert.IsFalse(photo.GoesAsDocument, "a photo's standard copy is small");
        attached.Quality = SendQuality.Hd;
        Assert.IsFalse(video.GoesAsDocument);
        attached.Quality = SendQuality.Original;
        Assert.IsTrue(video.GoesAsDocument, "as it is, it is over the limit");
        Assert.IsTrue(photo.GoesAsDocument);
        Assert.IsFalse(small.GoesAsDocument);
        video.SentBytes = (8_000, 12_000, 50_000);
        attached.Quality = SendQuality.Hd;
        Assert.IsTrue(video.GoesAsDocument, "its HD copy is over");
    }

    /// <summary>The menu's Original (UX-CHAT-131): always for a photo; not for a video whose standard copy is the file itself.</summary>
    [TestMethod]
    public void CanOriginal_GreysOutWhenStandardSendsEveryFileAsItIs_AndFallsBackToStandard()
    {
        var attached = new Attachments();
        attached.Add([File("one.jpg", 3_000), File("two.mp4", 50_000), File("three.mp4", 7_000)], MediaLimits.Fallback);
        var (photo, video, asItIs) = (attached.Files[0], attached.Files[1], attached.Files[2]);
        Assert.AreNotEqual(false, photo.OriginalMatters, "a photo is never read for it: its standard copy is always a copy");
        Assert.IsTrue(attached.CanOriginal);
        Assert.AreEqual(60_000, attached.OriginalBytes, "the files' own sizes before the videos are read");

        attached.Read(video, hdMatters: true, originalMatters: true);
        attached.Read(asItIs, hdMatters: false, originalMatters: false);
        video.SentBytes = (20_000, 30_000, 40_000);
        attached.Read(video, hdMatters: true, originalMatters: true);
        Assert.AreEqual(3_000 + 40_000 + 7_000, attached.OriginalBytes, "a video's as it goes");

        attached.Quality = SendQuality.Original;
        Assert.AreEqual(SendQuality.Original, video.Quality);
        attached.Remove(photo);
        Assert.AreEqual(SendQuality.Original, attached.Quality, "it still matters for the video");
        attached.Remove(video);
        Assert.IsFalse(attached.CanOriginal, "the last one goes as it is with Standard already");
        Assert.AreEqual(SendQuality.Standard, attached.Quality, "a choice that makes no difference falls back");
        Assert.AreEqual(SendQuality.Standard, asItIs.Quality);
    }

    [TestMethod]
    public void TakeAll_StartsTheNextSetAtStandard()
    {
        var attached = new Attachments();
        attached.Add([File("one.jpg")], MediaLimits.Fallback);
        attached.Quality = SendQuality.Original;

        attached.TakeAll();
        attached.Add([File("two.jpg")], MediaLimits.Fallback);

        Assert.AreEqual(SendQuality.Standard, attached.Quality, "nothing is remembered");
        Assert.AreEqual(SendQuality.Standard, attached.Files[0].Quality);
    }

    /// <summary>A photo or video the user sends as a document keeps its place unless they choose Remove (UX-CHAT-131).</summary>
    [TestMethod]
    public void Located_CountsDocumentsThatSayWhereTheyWereTaken_AndRemoveCleansThemAll()
    {
        var attached = new Attachments();
        attached.Add([File("a.jpg"), File("b.mp4"), File("c.heic"), File("d.jpg")], MediaLimits.Fallback, asDocuments: true);
        var (a, b, c, d) = (attached.Files[0], attached.Files[1], attached.Files[2], attached.Files[3]);
        Assert.AreEqual(0, attached.Located, "nothing read yet");
        Assert.IsFalse(attached.CanRemoveLocation);

        attached.Read(a, WhereTaken.Removable);
        attached.Read(b, WhereTaken.Removable);
        attached.Read(c, WhereTaken.Kept);
        attached.Read(d, WhereTaken.Nowhere);
        Assert.AreEqual(3, attached.Located);
        Assert.IsTrue(attached.CanRemoveLocation);
        Assert.IsFalse(attached.LocationRemoved);

        attached.RemoveLocation();
        Assert.IsTrue(a.Clean && b.Clean, "one click cleans every one People can clean");
        Assert.IsFalse(c.Clean || d.Clean);
        Assert.AreEqual(1, attached.Located, "a HEIC photo keeps it: Windows reads it, People can't take it out");
        Assert.IsFalse(attached.CanRemoveLocation);

        attached.Remove(c);
        Assert.AreEqual(0, attached.Located);
        Assert.IsTrue(attached.LocationRemoved, "the line says Location removed");
    }

    /// <summary>The line's words (UX-CHAT-131): none, the file shown, another one, several, then removed.</summary>
    [TestMethod]
    public void LocationKey_SaysNothingOneOrSeveral_ThenRemoved()
    {
        var attached = new Attachments();
        attached.Add([File("a.jpg"), File("b.mp4"), File("c.jpg")], MediaLimits.Fallback, asDocuments: true);
        var (a, b, c) = (attached.Files[0], attached.Files[1], attached.Files[2]);
        Assert.IsNull(attached.LocationKey(a), "nothing read: nothing shows");
        attached.Read(c, WhereTaken.Nowhere);
        Assert.IsNull(attached.LocationKey(c), "no place: nothing shows");

        attached.Read(a, WhereTaken.Removable);
        Assert.AreEqual("EngineSendIncludesLocation", attached.LocationKey(a));
        Assert.AreEqual("EngineSendFileIncludesLocation", attached.LocationKey(c), "shown on another file");

        attached.Read(b, WhereTaken.Removable);
        Assert.AreEqual("EngineSendFilesIncludeLocation", attached.LocationKey(c));
        Assert.AreEqual(2, attached.Located, "the {0} of its words");

        attached.RemoveLocation();
        Assert.AreEqual("EngineSendLocationRemoved", attached.LocationKey(a));
        Assert.IsFalse(attached.CanRemoveLocation, "no undo: Remove goes");
    }

    /// <summary>A photo or video that goes as itself always loses its place; one Original sends as a document only when the core can't take it out.</summary>
    [TestMethod]
    public void LocationKey_IsNoneForPhotosAndVideosSentAsThemselves()
    {
        var attached = new Attachments();
        attached.Add([File("a.jpg"), File("b.mp4"), File("c.heic")], MediaLimits.Fallback);
        var (a, b, c) = (attached.Files[0], attached.Files[1], attached.Files[2]);
        attached.Read(a, WhereTaken.Removable);
        attached.Read(b, WhereTaken.Kept);
        attached.Read(c, WhereTaken.Kept);
        attached.Read(c, hdMatters: true, asItIs: false);

        Assert.AreEqual(0, attached.Located, "Standard and HD send copies, which never keep a place");
        Assert.IsNull(attached.LocationKey(a));

        attached.Quality = SendQuality.Original;
        Assert.IsTrue(c.GoesAsDocument);
        Assert.AreEqual(1, attached.Located, "only the HEIC, which goes as a document whose place stays");
        Assert.IsFalse(attached.CanRemoveLocation, "and People can't take it out");
        Assert.AreEqual("EngineSendFileIncludesLocation", attached.LocationKey(a));
        Assert.AreEqual("EngineSendIncludesLocation", attached.LocationKey(c));
    }

    [TestMethod]
    public void Located_IsNothingWithoutAPlace_AndAFileTakenOutIsntRead()
    {
        var attached = new Attachments();
        attached.Add([File("a.jpg"), File("b.jpg")], MediaLimits.Fallback, asDocuments: true);
        var (a, b) = (attached.Files[0], attached.Files[1]);
        attached.Read(a, WhereTaken.Unknown);
        attached.Remove(b);
        attached.Read(b, WhereTaken.Removable);

        Assert.AreEqual(0, attached.Located, "People can't tell: the line says nothing");
        Assert.IsNull(b.Where);
        Assert.IsFalse(attached.LocationRemoved);
        Assert.IsFalse(b.Clean, "nothing is cleaned without Remove");
    }

    [TestMethod]
    public void SizeText_SaysWhatGoes_ADocumentsOwnAVideosCopyAndNothingForAPhoto()
    {
        var attached = new Attachments();
        attached.Add([File("one.pdf", 2_400_000), File("two.mp4", 4_600_000), File("three.jpg", 3_000_000)], MediaLimits.Fallback);
        var (document, video, photo) = (attached.Files[0], attached.Files[1], attached.Files[2]);

        Assert.AreEqual(MessageText.Size(2_400_000), document.SizeText);
        Assert.AreEqual(string.Empty, photo.SizeText, "its copy is made only when it goes");
        Assert.AreEqual(string.Empty, video.SizeText, "not its own size before the estimate comes");

        video.SentBytes = (2_700_000, 3_800_000, 4_600_000);
        Assert.AreEqual(MessageText.Size(2_700_000), video.SizeText);
        attached.Quality = SendQuality.Hd;
        Assert.AreEqual(MessageText.Size(3_800_000), video.SizeText, "the menu changes it");
        attached.Quality = SendQuality.Original;
        Assert.AreEqual(MessageText.Size(4_600_000), video.SizeText, "as it is");
        Assert.AreEqual(MessageText.Size(3_000_000), photo.SizeText, "d17: Original sends the photo as it is, so its size is known");
        attached.Add([File("four.mp4")], MediaLimits.Fallback);
        Assert.AreEqual(SendQuality.Original, attached.Files[3].Quality, "a file added later follows the menu too");
    }

    [TestMethod]
    public void AsDocuments_CountsThePhotosAndVideosThatGoAsDocuments_AsTheMenuAndReadingChangeThem()
    {
        var attached = new Attachments();
        attached.Add([File("one.heic"), File("two.jpg"), File("three.mp4", 4_600_000), File("four.pdf")], MediaLimits.Fallback);
        var (heic, jpeg, video) = (attached.Files[0], attached.Files[1], attached.Files[2]);
        var changes = 0;
        attached.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(Attachments.AsDocuments) ? 1 : 0;
        attached.Read(heic, hdMatters: true, originalMatters: true, asItIs: false);
        attached.Read(jpeg, hdMatters: true, originalMatters: true, asItIs: true);
        Assert.AreEqual(0, attached.AsDocuments, "Standard sends every photo as one; a document the user chose isn't counted");

        attached.Quality = SendQuality.Original;
        Assert.AreEqual(1, attached.AsDocuments, "Original can't send a HEIC photo as a picture");
        Assert.IsGreaterThan(0, changes, "the InfoBar follows the menu");

        changes = 0;
        video.SentBytes = (2_700_000, 3_800_000, MediaLimits.Fallback.For(OutgoingKind.Video) + 1);
        Assert.AreEqual(2, attached.AsDocuments, "a video over the limit as it is");
        Assert.IsGreaterThan(0, changes, "and the estimate, which comes later");

        attached.Remove(video);
        changes = 0;
        video.SentBytes = (1, 1, 1);
        Assert.AreEqual(0, changes, "a file taken out is not followed");
        attached.Quality = SendQuality.Hd;
        Assert.AreEqual(0, attached.AsDocuments);
    }

    [TestMethod]
    public void Add_SkipsEmptyFiles()
    {
        var attached = new Attachments();

        attached.Add([File("empty.jpg", 0)], MediaLimits.Fallback);

        Assert.IsFalse(attached.IsOpen);
    }

    [TestMethod]
    public void Remove_ShowsTheNeighbourAndTheLastOneClosesThePanel()
    {
        var attached = new Attachments();
        attached.Add([File("1.jpg"), File("2.jpg")], MediaLimits.Fallback);
        attached.Selected = attached.Files[1];

        attached.Remove(attached.Files[1]);
        Assert.AreEqual("1.jpg", attached.Selected?.Name);
        attached.Remove(attached.Files[0]);

        Assert.IsFalse(attached.IsOpen);
        Assert.IsNull(attached.Selected);
    }

    [TestMethod]
    public void Clear_DeletesOnlyTheFilesTheAppWrote()
    {
        var folder = Directory.CreateTempSubdirectory("people-attach-test-");
        try
        {
            var pasted = Path.Combine(folder.FullName, "pasted.bmp");
            var users = Path.Combine(folder.FullName, "users.jpg");
            System.IO.File.WriteAllBytes(pasted, [1]);
            System.IO.File.WriteAllBytes(users, [1]);
            var attached = new Attachments();
            attached.Add([new CandidateFile(pasted, "Pasted", 1, Temporary: true), new CandidateFile(users, "users.jpg", 1)], MediaLimits.Fallback);

            attached.Clear();

            Assert.IsFalse(System.IO.File.Exists(pasted), "the pasted picture is gone");
            Assert.IsTrue(System.IO.File.Exists(users), "the user's own file is never touched");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>HD in the menu (31 Dec: say when HD can't be chosen; UX-CHAT-130).</summary>
    [TestMethod]
    public void CanHd_StaysWhileAFileIsntReadAndGreysOutWhenHdMakesNoDifferenceForAny()
    {
        var attached = new Attachments();
        attached.Add([File("one.jpg"), File("two.mp4"), File("notes.pdf")], MediaLimits.Fallback);
        var (photo, video) = (attached.Files[0], attached.Files[1]);
        Assert.IsTrue(attached.CanHd, "nothing read yet");
        Assert.IsNull(attached.NoHdKey);

        attached.Read(photo, hdMatters: false);
        Assert.IsTrue(attached.CanHd, "the video isn't read yet");
        attached.Read(video, hdMatters: true);
        Assert.IsTrue(attached.CanHd, "a mixed selection: HD makes a difference for one");
        Assert.IsNull(attached.NoHdKey);

        attached.Quality = SendQuality.Hd;
        attached.Read(video, hdMatters: false);
        Assert.IsFalse(attached.CanHd, "for none of them");
        Assert.AreEqual(SendQuality.Standard, attached.Quality, "the menu goes back to Standard");
        Assert.AreEqual(SendQuality.Standard, video.Quality, "and its files with it");
        Assert.AreEqual("EngineSendHdNoDifferenceBoth", attached.NoHdKey);
    }

    [TestMethod]
    public void CanHd_RemovingTheLastFileHdMattersFor_FallsBackToStandard()
    {
        var attached = new Attachments();
        attached.Add([File("small.jpg"), File("large.jpg")], MediaLimits.Fallback);
        var (small, large) = (attached.Files[0], attached.Files[1]);
        attached.Read(small, hdMatters: false);
        attached.Read(large, hdMatters: true);
        attached.Quality = SendQuality.Hd;
        var changed = new List<string?>();
        attached.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        attached.Remove(large);

        Assert.AreEqual(SendQuality.Standard, attached.Quality);
        Assert.IsFalse(attached.CanHd);
        Assert.AreEqual("EngineSendHdNoDifferencePhoto", attached.NoHdKey, "one photo left");
        Assert.Contains(nameof(Attachments.CanHd), changed, "the button hears it");
        Assert.Contains(nameof(Attachments.NoHdKey), changed);
    }

    [TestMethod]
    [DataRow(new[] { "a.jpg" }, "EngineSendHdNoDifferencePhoto")]
    [DataRow(new[] { "a.mp4" }, "EngineSendHdNoDifferenceVideo")]
    [DataRow(new[] { "a.jpg", "b.png" }, "EngineSendHdNoDifferencePhotos")]
    [DataRow(new[] { "a.mp4", "b.mov" }, "EngineSendHdNoDifferenceVideos")]
    [DataRow(new[] { "a.jpg", "b.mp4", "c.pdf" }, "EngineSendHdNoDifferenceBoth")]
    public void NoHdKey_SaysWhichFilesHdMakesNoDifferenceFor(string[] names, string expected)
    {
        var attached = new Attachments();
        attached.Add(names.Select(name => File(name)), MediaLimits.Fallback);
        foreach (var file in attached.Files) attached.Read(file, hdMatters: false);

        Assert.AreEqual(expected, attached.NoHdKey);
    }

    [TestMethod]
    public void NoHdKey_IsNoneWithoutPhotosOrVideos_AndAFileTakenOutIsntRead()
    {
        var attached = new Attachments();
        attached.Add([File("notes.pdf")], MediaLimits.Fallback);
        Assert.IsFalse(attached.HasVisual, "no button");
        Assert.IsNull(attached.NoHdKey);

        attached.Add([File("one.jpg")], MediaLimits.Fallback);
        var photo = attached.Files[1];
        attached.Remove(photo);
        attached.Read(photo, hdMatters: false);
        Assert.IsNull(photo.HdMatters, "a file no longer in the panel is left alone");
    }
}