using People.Core.Engine;

namespace People.Core.Tests.Engine;

[TestClass]
public sealed class ChatTrailTests
{
    [TestMethod]
    public void TryBack_GoesBackThroughTheChatsLeftNewestFirst()
    {
        var trail = new ChatTrail();
        Assert.IsFalse(trail.TryBack(out _), "nothing to go back to yet");

        trail.Leave(3);
        trail.Leave(8);
        trail.Leave(8); // the same chat twice in a row is one step
        trail.Leave(0); // no chat was open

        Assert.AreEqual(2, trail.Count);
        Assert.IsTrue(trail.TryBack(out var first));
        Assert.AreEqual(8, first);
        Assert.IsTrue(trail.TryBack(out var second));
        Assert.AreEqual(3, second);
        Assert.IsFalse(trail.HasAny);
    }

    [TestMethod]
    public void Leave_ForgetsTheOldestPastTheLimit_AndClearForgetsAll()
    {
        var trail = new ChatTrail();
        for (long chat = 1; chat <= ChatTrail.MaxSteps + 2; chat++) trail.Leave(chat);
        Assert.AreEqual(ChatTrail.MaxSteps, trail.Count);

        var back = new List<long>();
        while (trail.TryBack(out var chat)) back.Add(chat);
        Assert.AreEqual(ChatTrail.MaxSteps + 2, back[0]);
        Assert.AreEqual(3, back[^1], "chats 1 and 2 were forgotten");

        trail.Leave(5);
        trail.Clear();
        Assert.IsFalse(trail.HasAny);
    }

    [TestMethod]
    public async Task ReadChatAsync_FindsAnArchivedChatTheListNeverRead()
    {
        var engine = new FakeEngine();
        var archived = FakeEngine.Chat(42, 1_000, ChatFolder.Archived);
        engine.Put(archived);

        Assert.AreEqual(archived, await engine.ReadChatAsync(42));
        Assert.IsNull(await engine.ReadChatAsync(43));
    }
}