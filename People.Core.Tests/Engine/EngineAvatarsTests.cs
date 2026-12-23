using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Profile photos and Free up space on the app's side (plan-09 C3b), with made-up chats (SEC-REL-03).</summary>
[TestClass]
public sealed class EngineAvatarsTests
{
    private const string Folder = @"C:\made-up\avatars";

    [TestMethod]
    public void PathOf_TakesOnlyAPlainFileName()
    {
        var avatars = new EngineAvatars(new FakeEngine(), Folder);

        Assert.AreEqual(Path.Combine(Folder, "3-1.jpg"), avatars.PathOf(FakeEngine.Chat(1, 0) with { Picture = "3-1.jpg" }));
        Assert.IsNull(avatars.PathOf(FakeEngine.Chat(1, 0)), "none yet: the initials show");
        Assert.IsNull(avatars.PathOf(FakeEngine.Chat(1, 0) with { Picture = @"..\media\1.jpg" }));
        Assert.IsNull(avatars.PathOf(FakeEngine.Chat(1, 0) with { Picture = @"C:\elsewhere\1.jpg" }));
    }

    [TestMethod]
    public void Read_TakesTheOwnPhotoOnlyFromTheChatWithOneself()
    {
        var avatars = new EngineAvatars(new FakeEngine(), Folder);
        var other = FakeEngine.Chat(1, 0) with { Picture = "3-1.jpg" };
        var mine = FakeEngine.Chat(2, 0) with { Picture = "0-2.jpg", Person = new PersonRow(0, null, "Sam", false) };

        avatars.Read(other);
        Assert.IsNull(avatars.OwnPath, "another person's chat isn't the user's photo");
        avatars.Read(mine);
        Assert.AreEqual(Path.Combine(Folder, "0-2.jpg"), avatars.OwnPath);
        avatars.Read(mine with { Picture = null });
        Assert.IsNull(avatars.OwnPath, "the user removed theirs");
    }

    [TestMethod]
    public void Shown_AsksOncePerPhotoAndOnlyWhenDue()
    {
        var engine = new FakeEngine();
        var avatars = new EngineAvatars(engine, Folder);
        var due = FakeEngine.Chat(1, 0) with { PictureDue = true, AvatarId = "p1" };

        avatars.Shown(due);
        avatars.Shown(due);
        avatars.Shown(FakeEngine.Chat(2, 0));
        avatars.Shown(FakeEngine.Chat(3, 0) with { PictureDue = true, Kind = ChatKind.Broadcast });
        CollectionAssert.AreEqual(new long[] { 1 }, engine.Pictures, "once this run; a list without photos isn't asked");

        avatars.Shown(due with { AvatarId = "p2" });
        CollectionAssert.AreEqual(new long[] { 1, 1 }, engine.Pictures, "WhatsApp said it changed");
    }

    [TestMethod]
    public async Task FreeChatAsync_FreesOnlyThatChatsFiles()
    {
        var engine = new FakeEngine();
        engine.ChatFiles[1] = new ChatMedia(2, 300_000_000);
        engine.ChatFiles[2] = new ChatMedia(1, 5);
        var media = new EngineMedia(engine, @"C:\made-up\media");

        Assert.AreEqual(new ChatMedia(2, 300_000_000), await media.ChatSizeAsync(1));
        Assert.AreEqual(new ChatMedia(2, 300_000_000), await media.FreeChatAsync(1));
        Assert.AreEqual(new ChatMedia(0, 0), await media.ChatSizeAsync(1));
        Assert.AreEqual(new ChatMedia(1, 5), await media.ChatSizeAsync(2), "other chats keep theirs");
        CollectionAssert.AreEqual(new long[] { 1 }, engine.Freed);
    }
}
