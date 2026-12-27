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

    /// <summary>A made-up page: its words after <paramref name="takes"/>, its picture after <paramref name="pictureTakes"/>.</summary>
    private sealed class Links(SentLink? answer, TimeSpan? takes = null, TimeSpan? pictureTakes = null) : ILinkPreviews
    {
        public bool Enabled { get; set; } = true;
        public List<string> Asked { get; } = [];

        public async Task<LinkWords?> ReadAsync(string link, CancellationToken ct)
        {
            lock (Asked) Asked.Add(link);
            if (takes is { } time) await Task.Delay(time, ct);
            if (answer is null) return null;
            var words = answer with { Link = link, Thumbnail = null, Picture = null };
            return new LinkWords(words, answer.Thumbnail is null ? null : new Uri("https://example.com/picture.jpg"), 0);
        }

        public async Task<SentLink> AddPictureAsync(LinkWords words, CancellationToken ct)
        {
            if (pictureTakes is { } time) await Task.Delay(time, ct);
            return answer! with { Link = words.Shown.Link };
        }
    }

    [TestMethod]
    public Task Typing_GoesOnceWhileTypingAndPausedAfterAPause() => UiThread.RunAsync(async () =>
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
    });

    [TestMethod]
    public Task Typing_EndsOnSendLeaveAndLostFocus_AndAnEmptyBox() => UiThread.RunAsync(async () =>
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
    });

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
    public Task Link_TypedShowsItsPreviewAndGoesWithTheText() => UiThread.RunAsync(async () =>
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
    });

    [TestMethod]
    public Task Link_ThePlaceholderThenTheWordsThenThePicture() => UiThread.RunAsync(async () =>
    {
        var engine = new FakeEngine();
        var links = new Links(new SentLink("", "Made up title", null, [0xFF, 0xD8, 0xFF]), pictureTakes: TimeSpan.FromMilliseconds(400));
        var composer = new Composer(engine) { Links = links };
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "https://example.com/steps";
        Assert.IsTrue(composer.ShowsLinkBar, "the placeholder shows as soon as the link is found");
        Assert.IsTrue(composer.LinkShimmers);
        Assert.IsFalse(composer.HasLink);

        await WaitForAsync(() => composer.HasLink);
        Assert.IsFalse(composer.LinkLoading);
        Assert.IsTrue(composer.LinkPictureComing, "the words first, the picture still coming");
        Assert.IsTrue(composer.LinkShimmers);
        Assert.IsNull(composer.Link!.Thumbnail);

        await WaitForAsync(() => !composer.LinkPictureComing);
        Assert.IsNotNull(composer.Link!.Thumbnail);
        Assert.IsFalse(composer.LinkShimmers);
        Assert.IsTrue(composer.ShowsLinkBar);
    });

    [TestMethod]
    public Task Link_NoPreviewThePlaceholderGoesQuietly() => UiThread.RunAsync(async () =>
    {
        var engine = new FakeEngine();
        var links = new Links(null);
        var composer = new Composer(engine) { Links = links };
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "https://example.com/nothing";
        Assert.IsTrue(composer.ShowsLinkBar);
        await WaitForAsync(() => !composer.ShowsLinkBar);
        Assert.IsFalse(composer.LinkShimmers);
        Assert.IsFalse(composer.HasLink);
    });

    [TestMethod]
    public Task Link_ASendWhileThePictureComesTakesTheWords() => UiThread.RunAsync(async () =>
    {
        var engine = new FakeEngine();
        var links = new Links(new SentLink("", "Words only", null, [0xFF, 0xD8, 0xFF]), pictureTakes: TimeSpan.FromSeconds(5));
        var composer = new Composer(engine) { Links = links };
        composer.Show(Ana, ChatWriting.Yes);
        composer.Text = "https://example.com/late-picture";
        await WaitForAsync(() => composer.HasLink);
        var started = Environment.TickCount64;
        await composer.SendAsync();
        Assert.IsLessThan(2_000, Environment.TickCount64 - started, "sending doesn't wait for a slow picture");
        Assert.AreEqual("Words only", engine.SentLinks.Single()?.Title);
        Assert.IsNull(engine.SentLinks.Single()?.Thumbnail);
        Assert.IsFalse(composer.ShowsLinkBar, "the bar goes with the text");
    });

    [TestMethod]
    public Task Link_ClosedDoesntComeBackOrGo() => UiThread.RunAsync(async () =>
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
    });

    [TestMethod]
    public Task Link_ASendWaitsAMomentForAFetchStillRunning() => UiThread.RunAsync(async () =>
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
    });

    [TestMethod]
    public Task Link_NotForADraftPlainHttpOrWhenTurnedOff() => UiThread.RunAsync(async () =>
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
    });
}
