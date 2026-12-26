using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The message box (plan-09 D1) on the fake core, with made-up chats and words (SEC-REL-03).</summary>
[TestClass]
public sealed class ComposerTests
{
    private const long Ana = 5;
    private const long Group = 6;

    public ComposerTests() => Composer.SavePause = TimeSpan.FromMilliseconds(40);

    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var tries = 0; tries < 100 && !done(); tries++) await Task.Delay(20);
        Assert.IsTrue(done(), "it happened in time");
    }

    [TestMethod]
    public async Task SendAsync_StoresTheTrimmedTextInItsChatAndEmptiesTheBox()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        long? sent = null;
        composer.Sent += (_, id) => sent = id;
        composer.Show(Ana, ChatWriting.Yes);

        composer.Text = "  made up\n\n";
        Assert.IsTrue(composer.CanSend);
        await composer.SendAsync();

        Assert.AreEqual((Ana, "made up"), engine.Sent.Single());
        Assert.AreEqual(string.Empty, composer.Text);
        Assert.IsFalse(composer.CanSend, "the button goes with the text");
        Assert.IsNotNull(sent);
        Assert.HasCount(1, engine.MessageTruth(Ana), "the bubble is in the chat it was written in");
    }

    [TestMethod]
    public async Task SendAsync_OnlySpacesOrNoChat_SendsNothing()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Text = "nothing open";
        await composer.SendAsync();
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = " \n ";
        Assert.IsFalse(composer.CanSend);
        await composer.SendAsync();

        Assert.IsEmpty(engine.Sent);
    }

    [TestMethod]
    public async Task SendAsync_NotStored_PutsTheTextBackAndSaysWhy()
    {
        var engine = new FakeEngine { FailNextSend = EngineError.Io };
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";

        await composer.SendAsync();

        Assert.AreEqual("made up", composer.Text);
        Assert.AreEqual(EngineError.Io, composer.Problem);
        composer.Text = "made up again";
        Assert.IsNull(composer.Problem, "typing clears it");
    }

    [TestMethod]
    public async Task SendAsync_TwoQuickEnters_SendTheTextOnce()
    {
        var engine = new FakeEngine { HoldSends = new TaskCompletionSource() };
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";

        // A held or doubled Enter: the second comes before the first send is stored.
        var first = composer.SendAsync();
        var second = composer.SendAsync();
        engine.HoldSends.SetResult();
        await Task.WhenAll(first, second);

        Assert.HasCount(1, engine.Sent);
    }

    [TestMethod]
    public async Task SendAsync_NotStoredAndTheUserLeaves_TheTextStaysAsTheDraft()
    {
        var engine = new FakeEngine { FailNextSend = EngineError.Io };
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";

        await composer.SendAsync();
        composer.Show(Group, ChatWriting.Yes);

        await WaitForAsync(() => engine.DraftOf(Ana) == "made up");
    }

    [TestMethod]
    public async Task Show_KeepsEachChatsDraft()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "for Ana";
        composer.Show(Group, ChatWriting.Yes);

        Assert.AreEqual(string.Empty, composer.Text);
        await WaitForAsync(() => engine.DraftOf(Ana) == "for Ana");
        composer.Text = "for all";
        composer.Show(Ana, ChatWriting.Yes);
        composer.DraftRead(Ana, engine.DraftOf(Ana));

        Assert.AreEqual("for Ana", composer.Text);
        await WaitForAsync(() => engine.DraftOf(Group) == "for all");
    }

    [TestMethod]
    public async Task Text_APauseInTypingSavesTheDraft()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "h";
        composer.Text = "he";
        composer.Text = "hello";

        await WaitForAsync(() => engine.DraftOf(Ana) == "hello");
        Assert.AreEqual("hello", engine.DraftsSaved.Last().Text);
        Assert.IsFalse(engine.DraftsSaved.Any(saved => saved.Text == "h"), "only after a pause");
    }

    [TestMethod]
    public void DraftRead_NeverOverwritesWhatTheUserTyped()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "typed while it opened";
        composer.DraftRead(Ana, "an older draft");
        composer.DraftRead(Group, "another chat's");

        Assert.AreEqual("typed while it opened", composer.Text);
    }

    [TestMethod]
    public async Task SendAsync_TheSentTextNeverComesBackAsADraft()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";
        await composer.SendAsync();
        await Task.Delay(200);

        Assert.IsNull(engine.DraftOf(Ana));
        composer.Show(Group, ChatWriting.Yes);
        composer.Show(Ana, ChatWriting.Yes);
        Assert.AreEqual(string.Empty, composer.Text);
    }

    [TestMethod]
    public async Task Writing_WhereTheUserCantWrite_ThereIsNoBox()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Group, ChatWriting.AdminsOnly);
        composer.Text = "made up";

        Assert.IsFalse(composer.CanWrite);
        Assert.IsTrue(composer.CantWrite);
        Assert.IsFalse(composer.CanSend);
        await composer.SendAsync();
        Assert.IsEmpty(engine.Sent);

        composer.WritingChanged(Group, ChatWriting.Yes);
        Assert.IsTrue(composer.CanSend, "made an admin while the chat is open");
        composer.WritingChanged(Ana, ChatWriting.NotMember);
        Assert.IsTrue(composer.CanWrite, "another chat's change");
    }
}
