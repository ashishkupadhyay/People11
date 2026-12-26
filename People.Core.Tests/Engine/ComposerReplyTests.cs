using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Replies and the drafts the chat list shows (plan-09 D2), on the fake core with made-up chats and words (SEC-REL-03).</summary>
[TestClass]
public sealed class ComposerReplyTests
{
    private const long Ana = 5;
    private const long Group = 6;

    public ComposerReplyTests() => Composer.SavePause = TimeSpan.FromMilliseconds(40);

    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var tries = 0; tries < 100 && !done(); tries++) await Task.Delay(20);
        Assert.IsTrue(done(), "it happened in time");
    }

    [TestMethod]
    public async Task Leave_ListsTheDraftOnlyWhenTheUserLeaves()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";
        await WaitForAsync(() => engine.DraftsSaved.Count == 1);
        Assert.IsFalse(engine.DraftsSaved[0].Leaving, "a pause in typing doesn't move the row");

        composer.Show(Group, ChatWriting.Yes);
        await WaitForAsync(() => engine.DraftsSaved.Count == 2);
        Assert.AreEqual((Ana, "made up", 0L, true), engine.DraftsSaved[1]);
    }

    [TestMethod]
    public async Task Leave_WithNothingChangedWritesNothing()
    {
        var engine = new FakeEngine();
        engine.SetDraft(Ana, "made up");
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.DraftRead(Ana, engine.DraftOf(Ana));
        composer.Show(Group, ChatWriting.Yes);
        await composer.SaveNowAsync(leaving: true);
        await Task.Delay(100);
        Assert.IsEmpty(engine.DraftsSaved, "the row keeps its place and its time");
    }

    [TestMethod]
    public async Task Leave_AfterEmptyingTheBoxTellsTheCoreSo()
    {
        var engine = new FakeEngine();
        engine.SetDraft(Ana, "made up");
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.DraftRead(Ana, engine.DraftOf(Ana));
        composer.Text = string.Empty;
        composer.Leave();
        await WaitForAsync(() => engine.DraftsSaved.Count == 1);
        Assert.AreEqual((Ana, string.Empty, 0L, true), engine.DraftsSaved[0], "the list's line goes");
    }

    [TestMethod]
    public async Task SaveNowAsync_LeavingListsAndLosingFocusDoesNot()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";
        await composer.SaveNowAsync();
        Assert.IsFalse(engine.DraftsSaved.Single().Leaving, "the window only lost focus");
        await composer.SaveNowAsync(leaving: true);
        Assert.IsTrue(engine.DraftsSaved[^1].Leaving, "another page");
        Assert.AreEqual(Ana, composer.Chat, "the chat is still the box's");
    }

    [TestMethod]
    public async Task Reply_TheNextTextAnswersItAndTheBarGoesWithTheSend()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Group, ChatWriting.Yes);
        var answered = FakeEngine.Msg(41, 1_000, sender: 7, text: "made up");
        composer.Reply(answered);
        Assert.IsTrue(composer.IsReplying);
        Assert.AreSame(answered, composer.Replying);
        composer.Text = "an answer";
        await composer.SendAsync();
        Assert.AreEqual(41L, engine.SentQuoted.Single());
        Assert.IsFalse(composer.IsReplying, "the bar goes with the text");

        composer.Text = "on its own";
        await composer.SendAsync();
        Assert.AreEqual(0L, engine.SentQuoted[^1]);
    }

    [TestMethod]
    public async Task Reply_IsPartOfTheDraftAndComesBackWithIt()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        var answered = FakeEngine.Msg(42, 1_000, sender: 0, text: "mine");
        composer.Reply(answered);
        await WaitForAsync(() => engine.DraftsSaved.Count == 1);
        Assert.AreEqual((Ana, string.Empty, 42L, false), engine.DraftsSaved[0], "the bar alone is a draft");

        composer.Show(Group, ChatWriting.Yes);
        Assert.IsFalse(composer.IsReplying, "another chat's box has no bar");
        composer.Show(Ana, ChatWriting.Yes);
        composer.DraftRead(Ana, string.Empty, answered);
        Assert.AreSame(answered, composer.Replying, "back, as after a restart");
    }

    [TestMethod]
    public async Task CancelReply_TheTextStaysAndTheDraftLosesTheBar()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Reply(FakeEngine.Msg(43, 1_000, text: "made up"));
        composer.Text = "kept";
        composer.CancelReply();
        Assert.IsFalse(composer.IsReplying);
        Assert.AreEqual("kept", composer.Text);
        await WaitForAsync(() => engine.DraftsSaved.Count > 0 && engine.DraftsSaved[^1] == (Ana, "kept", 0L, false));
    }

    [TestMethod]
    public void Reply_NotWhereTheUserCantWrite()
    {
        var composer = new Composer(new FakeEngine());
        composer.Show(Group, ChatWriting.AdminsOnly);
        composer.Reply(FakeEngine.Msg(44, 1_000, text: "made up"));
        Assert.IsFalse(composer.IsReplying);
    }

    [TestMethod]
    public async Task SendAsync_AFailedReplyComesBackWithItsBar()
    {
        var engine = new FakeEngine { FailNextSend = EngineError.Io };
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        var answered = FakeEngine.Msg(45, 1_000, text: "made up");
        composer.Reply(answered);
        composer.Text = "an answer";
        await composer.SendAsync();
        Assert.AreEqual("an answer", composer.Text);
        Assert.AreSame(answered, composer.Replying);
    }
}
