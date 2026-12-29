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
    public void Add_AVideoOverItsLimitIsAddedAsADocumentAndNamedForTheDialog()
    {
        var attached = new Attachments();
        var limits = MediaLimits.Fallback;

        var added = attached.Add([File("big.mp4", limits.Video + 1), File("huge.zip", limits.Document + 1), File("one.jpg")], limits);

        var downgraded = Assert.ContainsSingle(added.Downgraded);
        Assert.AreEqual(OutgoingKind.Document, downgraded.Kind);
        Assert.IsTrue(added.DowngradedVideo);
        CollectionAssert.AreEqual(new[] { "huge.zip" }, added.TooLarge.ToArray());
        Assert.AreEqual(limits.Document, added.DocumentLimit);
        Assert.HasCount(2, attached.Files);
        Assert.IsTrue(attached.HasVisual);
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

        video.SentBytes = (2_700_000, 3_800_000);
        Assert.AreEqual(MessageText.Size(2_700_000), video.SizeText);
        attached.Hd = true;
        Assert.AreEqual(MessageText.Size(3_800_000), video.SizeText, "the HD button changes it");
        attached.Add([File("four.mp4")], MediaLimits.Fallback);
        Assert.IsTrue(attached.Files[3].Hd, "a file added later follows the button too");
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
}
