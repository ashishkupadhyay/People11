using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>
/// The new core's message notifications (plan-09 D5a, UX-NOTIF-04 to UX-NOTIF-07), with made-up people
/// (SEC-REL-03) and a fake notifier instead of Windows'.
/// </summary>
[TestClass]
public sealed class EngineNotificationsTests
{
    private sealed class FakeNotifier : IMessageNotifier
    {
        public List<MessageNotice> Shown { get; } = [];

        public List<(long Chat, string Title)> Failed { get; } = [];

        public List<long> Cleared { get; } = [];

        public void Show(MessageNotice notice) => Shown.Add(notice);

        public void ShowReplyFailed(long chat, string title) => Failed.Add((chat, title));

        public void Clear(long chat) => Cleared.Add(chat);

        public List<long> MessagesCleared { get; } = [];

        public void ClearMessage(long chat) => MessagesCleared.Add(chat);
    }

    private static readonly Dictionary<string, string> Strings = new()
    {
        ["EngineNotifyLockedTitle"] = "WhatsApp",
        ["EngineNotifyNewMessage"] = "New message",
        ["EngineNotifySenderLine"] = "{0}: {1}",
        ["EngineNotifyReacted"] = "Reacted {0} to your message",
        ["EngineNotifyReactedBy"] = "{0} reacted to your message",
        ["EngineNotifyReactedHidden"] = "Reacted to your message",
        [ChatRowText.Reacted] = "{0} reacted {1} to \"{2}\"",
        [ChatRowText.SomeoneReacted] = "Reacted {0} to \"{1}\"",
        [ChatRowText.You] = "You",
        [ChatRowText.UnknownPerson] = "Unknown",
        [ChatRowText.UnnamedGroup] = "Group",
        [ChatRowText.KindKey(MessageKind.Image)] = "Photo",
    };

    private static string Text(string key) => Strings.TryGetValue(key, out var text) ? text : key;

    private static readonly PersonRow Ana = new(3, "491111@s.whatsapp.net", "Ana Silva", true);
    private static readonly PersonRow Ben = new(6, "492222@s.whatsapp.net", "Ben", true);
    private static readonly PersonRow Me = new(0, null, null, false);

    private static PreviewRow Said(PersonRow sender, string text, MessageKind kind = MessageKind.Text) =>
        new(9, kind, text, null, null, false, MessageAck.Server, null, sender);

    private static ChatRow Person(long id, PreviewRow? preview) => FakeEngine.Chat(id, 1_000, unread: 1) with { Person = Ana, Preview = preview };

    private static ChatRow Group(long id, PreviewRow? preview) =>
        FakeEngine.Chat(id, 1_000, unread: 1) with { Kind = ChatKind.Group, Person = null, Jid = "1203630@g.us", Title = "Made-up group", Preview = preview };

    private static (FakeEngine Engine, FakeNotifier Notifier, EngineNotifications Notifications) Open()
    {
        var engine = new FakeEngine();
        var notifier = new FakeNotifier();
        return (engine, notifier, new EngineNotifications(engine, notifier, Text));
    }

    [TestMethod]
    public async Task ArrivedAsync_OneNoticePerChatForItsNewestMessage()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")), Group(7, Said(Ben, "made up too")));

        await notifications.ArrivedAsync([new(5, 11, 2_000, false), new(5, 12, 3_000, false), new(7, 13, 2_500, false)]);

        Assert.HasCount(2, notifier.Shown);
        var person = notifier.Shown.Single(notice => notice.Chat == 5);
        Assert.AreEqual(12, person.Message, "the newest replaces the others");
        Assert.AreEqual(("Ana Silva", "made up", false), (person.Title, person.Body, person.IsGroup));
        var group = notifier.Shown.Single(notice => notice.Chat == 7);
        Assert.AreEqual(("Made-up group", "Ben: made up too", true), (group.Title, group.Body, group.IsGroup));
        Assert.AreEqual("1203630@g.us", group.ColorSeed, "the list's colours (UX-NOTIF-18)");
    }

    [TestMethod]
    public async Task ArrivedAsync_AnArchivedChat_StaysQuiet()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")) with { Folder = ChatFolder.Archived }, Person(6, Said(Ana, "made up")));

        await notifications.ArrivedAsync([new(5, 11, 2_000, false), new(5, 12, 2_100, false, Reactor: 3, Emoji: "x"), new(6, 13, 2_200, false)]);

        Assert.AreEqual(6, notifier.Shown.Single().Chat, "no message or reaction from the archived chat (d9 retest)");
    }

    [TestMethod]
    public async Task ArrivedAsync_NothingForTheChatOnScreenOrWhileOff()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")), Person(6, Said(Ana, "made up")));
        notifications.IsShown = chat => chat == 5;

        await notifications.ArrivedAsync([new(5, 11, 2_000, false), new(6, 12, 2_000, false)]);
        Assert.AreEqual(6, Assert.ContainsSingle(notifier.Shown).Chat);

        notifications.AreOn = () => false;
        await notifications.ArrivedAsync([new(6, 13, 3_000, false)]);
        Assert.HasCount(1, notifier.Shown, "Settings turned them off");
    }

    [TestMethod]
    public async Task ArrivedAsync_ALockedChatNamesNoOneAndAChatGoneShowsNothing()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")));
        notifications.PictureOf = _ => @"C:\made-up\picture.jpg";

        await notifications.ArrivedAsync([new(5, 11, 2_000, true), new(99, 12, 2_000, false)]);

        var locked = Assert.ContainsSingle(notifier.Shown);
        Assert.AreEqual(("WhatsApp", "New message", true), (locked.Title, locked.Body, locked.Locked));
        Assert.IsNull(locked.PicturePath, "not even the picture");
    }

    [TestMethod]
    public void Word_TheUsersOwnNewestLineSaysOnlyNewMessage()
    {
        var (_, _, notifications) = Open();

        var notice = notifications.Word(Person(5, Said(Me, "mine")), new(5, 11, 2_000, false));

        Assert.AreEqual("New message", notice.Body);
    }

    [TestMethod]
    public async Task ReplyAsync_SendsTheTypedTextToAChatOfTheStoreOnly()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")));

        Assert.IsTrue(await notifications.ReplyAsync(5, "  made-up reply  "));
        Assert.IsFalse(await notifications.ReplyAsync(99, "to a chat that isn't there"));
        Assert.IsFalse(await notifications.ReplyAsync(5, "   "));

        Assert.AreEqual((5L, "made-up reply"), Assert.ContainsSingle(engine.Sent));
        Assert.Contains(5L, notifier.Cleared);
    }

    [TestMethod]
    public async Task ReplyAsync_ACoreThatCantStoreItSaysSo()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")));
        engine.FailNextSend = EngineError.Io;

        Assert.IsFalse(await notifications.ReplyAsync(5, "made-up reply"));

        Assert.AreEqual((5L, "Ana Silva"), Assert.ContainsSingle(notifier.Failed));
        Assert.IsEmpty(engine.Sent);
    }

    [TestMethod]
    public async Task MarkReadAsync_ReadsUpToThatMessageAndClears()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")));

        Assert.IsTrue(await notifications.MarkReadAsync(5, new MessagePlace(2_000, 11)));
        Assert.IsFalse(await notifications.MarkReadAsync(5, new MessagePlace(0, 0)), "no message named");

        Assert.AreEqual((5L, new MessagePlace(2_000, 11)), Assert.ContainsSingle(engine.MarkedRead));
        Assert.Contains(5L, notifier.Cleared);
    }

    [TestMethod]
    public void Opened_ClearsThatChatsNotices()
    {
        var (_, notifier, notifications) = Open();

        notifications.Opened(5);
        notifications.Opened(0);

        Assert.AreEqual(5, Assert.ContainsSingle(notifier.Cleared));
    }

    [TestMethod]
    public void TheCore_HandsOverWhatArrived()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")));

        engine.Arrive(new IncomingMessage(5, 11, 2_000, false));

        // The fake reads at once; the handler runs to its end before Arrive returns.
        Assert.AreEqual(11, Assert.ContainsSingle(notifier.Shown).Message);
        GC.KeepAlive(notifications);
    }

    [TestMethod]
    public void ReadEvents_ReadsTheMessagesToNotify()
    {
        var events = EngineJson.ReadEvents(System.Text.Encoding.UTF8.GetBytes("""
            [{"type":"engineIncoming","messages":[{"chat":5,"id":41,"tsMs":2000,"locked":false},{"chat":0,"id":42,"tsMs":1},
                                                 {"chat":6,"id":43,"tsMs":3000,"locked":true},{"chat":7,"id":-1},
                                                 {"chat":8,"id":44,"tsMs":1000,"reactor":3,"emoji":"x","atMs":4000},
                                                 {"chat":8,"id":45,"tsMs":1000,"reactor":3,"emoji":""}]}]
            """));

        var incoming = ((EngineEvent.Incoming)Assert.ContainsSingle(events)).Messages;
        CollectionAssert.AreEqual(
            new[] { new IncomingMessage(5, 41, 2000, false), new IncomingMessage(6, 43, 3000, true), new IncomingMessage(8, 44, 1000, false, 3, "x", 4000) },
            incoming.ToArray(),
            "bad IDs and a reaction without an emoji are left out");
    }

    private const string Thumbs = "\U0001F44D";

    private static PreviewReaction Reacted(string? name) => new(Thumbs, false, name, MessageKind.Text, "mine");

    [TestMethod]
    public async Task ArrivedAsync_AReactionToTheUsersMessageHasItsOwnNotice()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(
            Person(5, Said(Me, "mine") with { Reaction = Reacted(null) }),
            Group(7, Said(Me, "mine") with { Reaction = Reacted("Ben") }),
            Person(8, Said(Me, "mine")));

        await notifications.ArrivedAsync([
            new(5, 11, 2_000, false), new(5, 10, 1_000, false, 3, Thumbs, 3_000),
            new(7, 12, 1_000, false, 6, Thumbs, 3_000), new(8, 13, 1_000, false, 3, Thumbs, 3_000)]);

        var reactions = notifier.Shown.Where(notice => notice.IsReaction).ToDictionary(notice => notice.Chat);
        Assert.HasCount(3, reactions);
        Assert.HasCount(1, notifier.Shown.Where(notice => notice.Chat == 5 && !notice.IsReaction), "the message keeps its own");
        Assert.AreEqual("Reacted \U0001F44D to \"mine\"", reactions[5].Body);
        Assert.AreEqual("Ben reacted \U0001F44D to \"mine\"", reactions[7].Body);
        Assert.AreEqual("Reacted \U0001F44D to your message", reactions[8].Body, "the list doesn't show it");
        Assert.AreEqual(10, reactions[5].Message, "a click opens the reacted message");
    }

    [TestMethod]
    public async Task ArrivedAsync_PreviewsOffSayWhoWroteButNothingOfWhat()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(
            Person(5, Said(Ana, "made up")),
            Group(7, Said(Ben, "made up too")),
            Group(8, Said(Me, "mine") with { Reaction = Reacted("Ben") }),
            Person(9, Said(Me, "mine") with { Reaction = Reacted(null) }));
        notifications.PictureOf = _ => @"C:\made-up\picture.jpg";
        notifications.PreviewsAreOn = () => false;

        await notifications.ArrivedAsync([
            new(5, 11, 2_000, false), new(7, 12, 2_000, false),
            new(8, 13, 1_000, false, 6, Thumbs, 3_000), new(9, 14, 1_000, false, 3, Thumbs, 3_000)]);

        var shown = notifier.Shown.ToDictionary(notice => notice.Chat);
        Assert.AreEqual(("Ana Silva", "New message"), (shown[5].Title, shown[5].Body));
        Assert.AreEqual(("Made-up group", "Ben: New message"), (shown[7].Title, shown[7].Body));
        Assert.AreEqual("Ben reacted to your message", shown[8].Body, "who reacted, not the emoji");
        Assert.AreEqual("Reacted to your message", shown[9].Body);
        Assert.IsTrue(shown.Values.All(notice => notice.PicturePath is null), "no picture: the initials' circle");
        Assert.IsTrue(shown[8].IsReaction && shown[9].IsReaction);
    }

    [TestMethod]
    public async Task ArrivedAsync_ReactionsOffOrALockedChat()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Me, "mine") with { Reaction = Reacted(null) }));

        await notifications.ArrivedAsync([new(5, 10, 1_000, true, 3, Thumbs, 3_000)]);
        var locked = Assert.ContainsSingle(notifier.Shown);
        Assert.AreEqual(("WhatsApp", "New message", true), (locked.Title, locked.Body, locked.IsReaction));

        notifications.ReactionsAreOn = () => false;
        await notifications.ArrivedAsync([new(5, 10, 1_000, false, 3, Thumbs, 4_000), new(5, 11, 4_000, false)]);
        Assert.HasCount(2, notifier.Shown);
        Assert.IsFalse(notifier.Shown[1].IsReaction, "messages still notify");
    }

    [TestMethod]
    public async Task CheckReadAsync_AChatReadOnThePhoneLosesItsMessageNotice()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")), Person(6, Said(Ana, "made up")));
        await notifications.ArrivedAsync([new(5, 11, 2_000, false), new(6, 12, 2_000, false)]);

        engine.Put(true, FakeEngine.Chat(5, 1_000) with { Person = Ana });
        await notifications.CheckReadAsync();

        Assert.AreEqual(5, Assert.ContainsSingle(notifier.MessagesCleared), "chat 6 is still unread");
        await notifications.CheckReadAsync();
        Assert.HasCount(1, notifier.MessagesCleared, "once");
    }

    /// <summary>
    /// The parts docs/whatsapp-docs/01-architecture/notifications.md found without a test (30 Dec): a
    /// chat marked unread on the phone keeps its notice, a reaction's notice stays until the chat opens
    /// here, and a reply longer than the limit goes cut to it.
    /// </summary>
    [TestMethod]
    public async Task CheckReadAsync_MarkedUnreadKeepsItAReactionsStaysAndALongReplyIsCut()
    {
        var (engine, notifier, notifications) = Open();
        engine.Put(Person(5, Said(Ana, "made up")), Person(6, Said(Me, "mine") with { Reaction = Reacted(null) }));
        await notifications.ArrivedAsync([new(5, 11, 2_000, false), new(6, 10, 1_000, false, 3, Thumbs, 3_000)]);

        engine.Put(true, FakeEngine.Chat(5, 1_000) with { Person = Ana, MarkedUnread = true }, FakeEngine.Chat(6, 1_000) with { Person = Ana });
        await notifications.CheckReadAsync();
        Assert.IsEmpty(notifier.MessagesCleared, "marked unread is still unread; a reaction's notice isn't a message's");

        Assert.IsTrue(await notifications.ReplyAsync(5, new string('x', EngineNotifications.MaxReply + 10)));
        Assert.AreEqual(EngineNotifications.MaxReply, Assert.ContainsSingle(engine.Sent).Item2.Length);
    }

    [TestMethod]
    public void Presence_ShowsOnlyTheOpenChatInTheFocusedWindow()
    {
        var presence = new EnginePresence(new FakeEngine());
        presence.ChatOpen(5);
        Assert.IsFalse(presence.Shows(5), "the window hasn't the focus");

        presence.WindowActive(true);
        Assert.IsTrue(presence.Shows(5));
        Assert.IsFalse(presence.Shows(6));

        presence.WindowActive(false);
        Assert.IsFalse(presence.Shows(5), "at once, without the online grace");
    }
}
