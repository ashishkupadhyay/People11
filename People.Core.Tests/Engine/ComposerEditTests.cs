using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Editing a sent text in the box (plan-09 D2b, UX-CHAT-43), on the fake core with made-up chats and words (SEC-REL-03).</summary>
[TestClass]
public sealed class ComposerEditTests
{
    private const long Ana = 5;
    private const long Group = 6;

    public ComposerEditTests() => Composer.SavePause = TimeSpan.FromMilliseconds(40);

    private static MessageRow Mine(long id, string text) => FakeEngine.Msg(id, 1_000, sender: 0, text: text);

    [TestMethod]
    public void StartEdit_TheWordsGoInTheBoxAndTheDraftComesBackAfter()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Group, ChatWriting.Yes);
        var answered = FakeEngine.Msg(40, 900, text: "made up");
        composer.Reply(answered);
        composer.Text = "a draft";

        Assert.IsTrue(composer.StartEdit(Mine(41, "sent words")));
        Assert.IsTrue(composer.IsEditing);
        Assert.AreEqual("sent words", composer.Text);
        Assert.IsNull(composer.Replying, "an edit answers nothing new");

        composer.CancelEdit();
        Assert.IsFalse(composer.IsEditing);
        Assert.AreEqual("a draft", composer.Text);
        Assert.AreSame(answered, composer.Replying);
    }

    [TestMethod]
    public async Task SendAsync_WhileEditingSavesTheEditAndNotASend()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "a draft";
        composer.StartEdit(Mine(42, "sent words"));
        composer.Text = "  new words \n";
        (EditResult? Result, EngineError? Error)? ended = null;
        composer.EditEnded += (_, e) => ended = e;

        await composer.SendAsync();

        Assert.AreEqual(("edit", 42L, "new words"), engine.Changes.Single());
        Assert.IsEmpty(engine.Sent, "Save is no send");
        Assert.AreEqual(EditResult.Done, ended?.Result);
        Assert.IsFalse(composer.IsEditing);
        Assert.AreEqual("a draft", composer.Text, "the draft is back at once");
    }

    [TestMethod]
    public async Task SendAsync_TheSameOrNoWordsChangeNothing()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.StartEdit(Mine(43, "sent words"));
        composer.Text = "sent words ";
        await composer.SendAsync();
        composer.StartEdit(Mine(43, "sent words"));
        composer.Text = "   ";
        await composer.SendAsync();
        Assert.IsEmpty(engine.Changes);
        Assert.IsFalse(composer.IsEditing);
    }

    [TestMethod]
    public async Task SendAsync_WhatsAppsTimeOverIsTold()
    {
        var engine = new FakeEngine { NextEdit = EditResult.TooLate };
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.StartEdit(Mine(44, "sent words"));
        composer.Text = "new words";
        (EditResult? Result, EngineError? Error)? ended = null;
        composer.EditEnded += (_, e) => ended = e;
        await composer.SendAsync();
        Assert.AreEqual(EditResult.TooLate, ended?.Result);
        Assert.IsNull(ended?.Error);
    }

    [TestMethod]
    public async Task Text_WhileEditingIsNoDraft()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.StartEdit(Mine(45, "sent words"));
        composer.Text = "new words";
        await Task.Delay(150);
        Assert.IsEmpty(engine.DraftsSaved, "the words of an edit aren't saved as the chat's draft");
    }

    [TestMethod]
    public async Task Leave_WhileEditingKeepsTheDraftFromBefore()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "a draft";
        composer.StartEdit(Mine(46, "sent words"));
        composer.Text = "new words";
        composer.Leave();
        for (var tries = 0; tries < 100 && !engine.DraftsSaved.Any(d => d.Leaving); tries++) await Task.Delay(20);
        Assert.AreEqual((Ana, "a draft", 0L, true), engine.DraftsSaved.Last(d => d.Leaving));
        Assert.IsFalse(composer.IsEditing);
        Assert.IsEmpty(engine.Changes, "leaving doesn't save the edit");
    }

    [TestMethod]
    public void StartEdit_NotWhereTheUserCantWriteOrWithoutWords()
    {
        var composer = new Composer(new FakeEngine());
        composer.Show(Group, ChatWriting.NotMember);
        Assert.IsFalse(composer.StartEdit(Mine(47, "sent words")));
        composer.Show(Ana, ChatWriting.Yes);
        Assert.IsFalse(composer.StartEdit(FakeEngine.Msg(48, 1_000, sender: 0, kind: MessageKind.Image) with { Text = null }));
        Assert.IsFalse(composer.IsEditing);
    }

    [TestMethod]
    public void Reply_EndsAnEdit()
    {
        var composer = new Composer(new FakeEngine());
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "a draft";
        composer.StartEdit(Mine(49, "sent words"));
        var answered = FakeEngine.Msg(50, 900, text: "made up");
        composer.Reply(answered);
        Assert.IsFalse(composer.IsEditing);
        Assert.AreEqual("a draft", composer.Text);
        Assert.AreSame(answered, composer.Replying);
    }
}
