using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The user's "typing…" and a link's preview in the message box (plan-09 D2), on the fake core, with made-up words and links.</summary>
[TestClass]
public sealed class ComposerTypingTests
{
    private const long Ana = 5;
    private const long Group = 6;

    public ComposerTypingTests()
    {
        Composer.SavePause = TimeSpan.FromMilliseconds(40);
        Composer.TypingPause = TimeSpan.FromMilliseconds(150);
        Composer.LinkPause = TimeSpan.FromMilliseconds(20);
        Composer.LinkWait = TimeSpan.FromMilliseconds(300);
    }

    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var tries = 0; tries < 100 && !done(); tries++) await Task.Delay(20);
        Assert.IsTrue(done(), "it happened in time");
    }

    private sealed class Links(SentLink? answer, TimeSpan? takes = null) : ILinkPreviews
    {
        public bool Enabled { get; set; } = true;
        public List<string> Asked { get; } = [];

        public async Task<SentLink?> FetchAsync(string link, CancellationToken ct)
        {
            lock (Asked) Asked.Add(link);
            if (takes is { } time) await Task.Delay(time, ct);
            return answer is null ? null : answer with { Link = link };
        }
    }

    [TestMethod]
    public async Task Typing_GoesOnceWhileTypingAndPausedAfterAPause()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "m";
        composer.Text = "ma";
        composer.Text = "mad";
        CollectionAssert.AreEqual(new[] { (Ana, true) }, engine.Typing, "one \"typing…\" for a few keys");
        await WaitForAsync(() => engine.Typing.Count == 2);
        Assert.AreEqual((Ana, false), engine.Typing[1], "a pause: \"paused\"");
        Assert.AreEqual(0, composer.TypingIn);
    }

    [TestMethod]
    public async Task Typing_EndsOnSendLeaveAndLostFocus_AndAnEmptyBox()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "made up";
        await composer.SendAsync();
        CollectionAssert.AreEqual(new[] { (Ana, true), (Ana, false) }, engine.Typing, "sent");

        composer.Text = "more";
        await composer.SaveNowAsync();
        Assert.AreEqual((Ana, false), engine.Typing[^1], "the window lost focus");

        composer.Text = "again";
        composer.Text = string.Empty;
        Assert.AreEqual((Ana, false), engine.Typing[^1], "the user deleted it all");

        composer.Text = "and again";
        composer.Show(Group, ChatWriting.Yes);
        Assert.AreEqual((Ana, false), engine.Typing[^1], "another chat opened");
        Assert.AreEqual(0, composer.TypingIn);
    }

    [TestMethod]
    public void Typing_NeverForADraftTheBoxGetsByItself()
    {
        var engine = new FakeEngine();
        var composer = new Composer(engine);
        composer.Show(Ana, ChatWriting.Yes);
        composer.DraftRead(Ana, "a draft from before");
        composer.Show(Group, ChatWriting.AdminsOnly);
        composer.Text = "can't write here";
        Assert.IsEmpty(engine.Typing, "a draft as the chat opens, and a chat where the user can't write");
    }

    [TestMethod]
    public async Task Link_TypedShowsItsPreviewAndGoesWithTheText()
    {
        var engine = new FakeEngine();
        var links = new Links(new SentLink("", "Made up title", "Made up words", [0xFF, 0xD8, 0xFF]));
        var composer = new Composer(engine) { Links = links };
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "look https://example.com/a.";
        await WaitForAsync(() => composer.HasLink);
        Assert.AreEqual("https://example.com/a", composer.Link!.Link, "without the full stop");
        Assert.AreEqual("example.com", composer.LinkHost);
        composer.Text = "look https://example.com/a. Really";
        Assert.HasCount(1, links.Asked, "the same link isn't fetched again");

        await composer.SendAsync();
        Assert.AreEqual("Made up title", engine.SentLinks.Single()?.Title);
        Assert.IsFalse(composer.HasLink, "the bar goes with the text");
    }

    [TestMethod]
    public async Task Link_ClosedDoesntComeBackOrGo()
    {
        var engine = new FakeEngine();
        var links = new Links(new SentLink("", "Made up", null, null));
        var composer = new Composer(engine) { Links = links };
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "https://example.com/b";
        await WaitForAsync(() => composer.HasLink);
        composer.CloseLink();
        composer.Text = "https://example.com/b and more";
        await Task.Delay(80);
        Assert.IsFalse(composer.HasLink);
        Assert.HasCount(1, links.Asked);
        await composer.SendAsync();
        Assert.IsNull(engine.SentLinks.Single(), "the user closed it");
    }

    [TestMethod]
    public async Task Link_ASendWaitsAMomentForAFetchStillRunning()
    {
        var engine = new FakeEngine();
        var slow = new Links(new SentLink("", "Late", null, null), TimeSpan.FromSeconds(5));
        var composer = new Composer(engine) { Links = slow };
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "https://example.com/slow";
        await WaitForAsync(() => slow.Asked.Count == 1);
        var started = Environment.TickCount64;
        await composer.SendAsync();
        Assert.IsLessThan(2_000, Environment.TickCount64 - started, "sending doesn't wait for a slow page");
        Assert.IsNull(engine.SentLinks.Single(), "it goes without");
        Assert.AreEqual("https://example.com/slow", engine.Sent.Single().Text);
    }

    [TestMethod]
    public async Task Link_NotForADraftPlainHttpOrWhenTurnedOff()
    {
        var engine = new FakeEngine();
        var links = new Links(new SentLink("", "Made up", null, null));
        var composer = new Composer(engine) { Links = links };
        composer.Show(Ana, ChatWriting.Yes);
        composer.DraftRead(Ana, "https://example.com/draft");
        composer.Text = "http://example.com/plain";
        links.Enabled = false;
        composer.Text = "https://example.com/off";
        await Task.Delay(80);
        Assert.IsEmpty(links.Asked, "a draft, plain http, and the setting off");
        Assert.IsFalse(composer.HasLink);
    }
}
