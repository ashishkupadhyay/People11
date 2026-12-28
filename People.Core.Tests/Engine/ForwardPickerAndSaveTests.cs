using System.Globalization;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The forward picker's lists (fix 5) and a grid's Save all (UX-CHAT-44). Made-up data.</summary>
[TestClass]
public sealed class ForwardPickerAndSaveTests
{
    private static readonly Dictionary<string, string> Strings = new()
    {
        [SavedFiles.PhotoName] = "Photo {0}",
        [SavedFiles.VideoName] = "Video {0}",
        [SavedFiles.All] = "Saved {0}",
        [SavedFiles.NotDownloaded] = "Saved {0} of {1}. {2} couldn't be downloaded.",
        [SavedFiles.NotWritten] = "Saved {0} of {1}. {2} couldn't be saved in that folder.",
        ["EnginePreviewAlbumPhotoOne"] = "1 photo",
        ["EnginePreviewAlbumPhotoMany"] = "{0} photos",
        ["EnginePreviewAlbumVideoOne"] = "1 video",
        ["EnginePreviewAlbumVideoMany"] = "{0} videos",
        ["EnginePreviewAlbumBoth"] = "{0} and {1}",
    };

    private static string Text(string key) => Strings[key];

    private static MessageRow Photo(string? fileName = null) =>
        FakeEngine.Msg(1, 1_000) with { Kind = MessageKind.Image, Text = null, Media = new MediaRow(MediaState.Here, false, "image/jpeg", fileName, 1234, 4, 3, null, null, null) };

    [TestMethod]
    public void Sections_FrequentFirstInItsOrderThenTheRestOnce()
    {
        long[] chats = [10, 11, 12, 13, 14];
        var (frequent, recent) = Forwarding.Sections(chats, [13, 99, 11, 13], chat => chat);
        CollectionAssert.AreEqual(new long[] { 13, 11 }, frequent.ToArray(), "most written to first; a chat not listed (locked, can't write) isn't shown");
        CollectionAssert.AreEqual(new long[] { 10, 12, 14 }, recent.ToArray(), "the rest keep the list's order, none twice");
    }

    [TestMethod]
    public void Sections_NothingFrequentLeavesOneList()
    {
        var (frequent, recent) = Forwarding.Sections<long>([1, 2], [], chat => chat);
        Assert.IsEmpty(frequent);
        Assert.HasCount(2, recent);
    }

    [TestMethod]
    public void ReadFrequent_ReadsTheIds()
    {
        CollectionAssert.AreEqual(new long[] { 4, 2 }, EngineJson.ReadFrequent("""{"chats":[4,2]}""").ToArray());
        Assert.IsEmpty(EngineJson.ReadFrequent("""{"chats":[]}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadFrequent("""{"chats":[0]}"""));
    }

    [TestMethod]
    public void NameOf_TheSentNameElseTheKindAndTime()
    {
        Assert.AreEqual("made up.jpg", SavedFiles.NameOf(Photo("made up.jpg"), @"C:\x\1.jpg", Text));
        Assert.AreEqual("made up.jpg", SavedFiles.NameOf(Photo("made up"), @"C:\x\1.jpg", Text), "the file's extension when the name has none");
        Assert.AreEqual("a_b.png", SavedFiles.NameOf(Photo(@"..\dir\a:b.png"), @"C:\x\1.jpg", Text), "no folder, no character Windows refuses");
        var when = DateTimeOffset.FromUnixTimeMilliseconds(1_000).ToLocalTime().ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
        Assert.AreEqual($"Photo {when}.jpg", SavedFiles.NameOf(Photo(), @"C:\x\1.jpg", Text));
        Assert.AreEqual($"Video {when}.mp4", SavedFiles.NameOf(Photo() with { Kind = MessageKind.Video }, @"C:\x\1.mp4", Text));
    }

    [TestMethod]
    public void CreateFree_NeverReplacesAFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "people-save-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.jpg"), "kept");
            using (var first = SavedFiles.CreateFree(folder, "a.jpg")) Assert.AreEqual(Path.Combine(folder, "a (2).jpg"), first.Name);
            using (var second = SavedFiles.CreateFree(folder, "a.jpg")) Assert.AreEqual(Path.Combine(folder, "a (3).jpg"), second.Name);
            Assert.AreEqual("kept", File.ReadAllText(Path.Combine(folder, "a.jpg")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void Notice_OneLineThatSaysWhyTheRestWasnt()
    {
        Assert.AreEqual("Saved 8 photos", SavedFiles.Notice(8, 0, 0, 0, Text));
        Assert.AreEqual("Saved 2 photos and 1 video", SavedFiles.Notice(2, 1, 0, 0, Text));
        Assert.AreEqual("Saved 6 of 8. 2 couldn't be downloaded.", SavedFiles.Notice(5, 1, 2, 0, Text));
        Assert.AreEqual("Saved 5 of 8. 3 couldn't be saved in that folder.", SavedFiles.Notice(5, 0, 1, 2, Text));
    }
}
