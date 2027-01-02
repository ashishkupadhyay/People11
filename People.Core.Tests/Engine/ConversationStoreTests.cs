using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>An open chat of the new core, on the fake core with made-up messages (SEC-REL-03).</summary>
[TestClass]
public sealed class ConversationStoreTests
{
    private const long ChatId = 5;

    private static long[] Ids(ConversationStore store) => store.Rows().Select(r => r.Id).ToArray();

    private static FakeEngine WithMessages(int count)
    {
        var engine = new FakeEngine();
        engine.PutMessages(ChatId, false, Enumerable.Range(1, count).Select(i => Msg(i, i * 1000)).ToArray());
        return engine;
    }

    [TestMethod]
    public async Task OpenAsync_NewestPageThenOlderPages()
    {
        var engine = WithMessages(100);
        using var store = new ConversationStore(engine, ChatId);

        await store.OpenAsync();
        CollectionAssert.AreEqual(Enumerable.Range(61, 40).Select(i => (long)i).ToArray(), Ids(store));
        Assert.IsTrue(store.HasOlder);

        await store.LoadOlderAsync();
        await store.LoadOlderAsync();
        CollectionAssert.AreEqual(engine.MessageTruth(ChatId), Ids(store));
        Assert.IsFalse(store.HasOlder);
    }

    /// <summary>E3: the phone's older messages come in above the oldest row, which stays in the window; nothing else is read again.</summary>
    [TestMethod]
    public async Task RequestOlderAsync_MessagesCame_ComeInAbove()
    {
        var engine = WithMessages(10);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        Assert.IsFalse(store.HasOlder, "every message here shows: the button's place");
        engine.OlderAnswers.Enqueue((new OlderAnswer(OlderFromPhone.Got, 2), [Msg(-2, -2000), Msg(-1, -1000)]));

        var answer = await store.RequestOlderAsync();

        Assert.AreEqual(new OlderAnswer(OlderFromPhone.Got, 2), answer);
        CollectionAssert.AreEqual(new long[] { -2, -1 }.Concat(Enumerable.Range(1, 10).Select(i => (long)i)).ToArray(), Ids(store));
        Assert.IsFalse(store.HasOlder);
        CollectionAssert.AreEqual(new[] { ChatId }, engine.OlderRequests);
    }

    [TestMethod]
    [DataRow(OlderFromPhone.NothingOlder)]
    [DataRow(OlderFromPhone.NoAnswer)]
    [DataRow(OlderFromPhone.Offline)]
    public async Task RequestOlderAsync_NothingCame_ReadsNothing(OlderFromPhone kind)
    {
        var engine = WithMessages(10);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        engine.OlderAnswers.Enqueue((new OlderAnswer(kind), []));
        var reads = engine.MessageChangeReads;

        Assert.AreEqual(kind, (await store.RequestOlderAsync()).Kind);
        Assert.HasCount(10, store.Rows());
        Assert.AreEqual(reads, engine.MessageChangeReads, "no page read");
    }

    [TestMethod]
    public void OlderMessages_TheButtonAndItsLines()
    {
        Assert.IsTrue(OlderMessages.Offered(reachedOldest: true, phoneHasNoMore: false));
        Assert.IsFalse(OlderMessages.Offered(reachedOldest: false, phoneHasNoMore: false), "older pages here come first");
        Assert.IsFalse(OlderMessages.Offered(reachedOldest: true, phoneHasNoMore: true), "the phone said it has no more");
        Assert.IsTrue(OlderMessages.AsksAgain(new OlderAnswer(OlderFromPhone.TooSoon)), "d17: asked again after the gap, not 'wait'");
        Assert.IsTrue(OlderMessages.AsksAgain(new OlderAnswer(OlderFromPhone.Waiting)));
        Assert.IsFalse(OlderMessages.AsksAgain(new OlderAnswer(OlderFromPhone.NoAnswer)));
        Assert.IsTrue(OlderMessages.Ends(new OlderAnswer(OlderFromPhone.NothingOlder)));
        Assert.IsTrue(OlderMessages.Ends(new OlderAnswer(OlderFromPhone.Got, 0)));
        Assert.IsFalse(OlderMessages.Ends(new OlderAnswer(OlderFromPhone.Got, 3)));
        Assert.IsFalse(OlderMessages.Ends(new OlderAnswer(OlderFromPhone.Offline)), "a try later may work");
        Assert.IsNull(OlderMessages.NoteKey(new OlderAnswer(OlderFromPhone.Got, 3)), "the messages say it");
        Assert.AreEqual("EngineOlderNone", OlderMessages.NoteKey(new OlderAnswer(OlderFromPhone.Got, 0)), "only messages here already");
        Assert.AreEqual("EngineOlderNone", OlderMessages.NoteKey(new OlderAnswer(OlderFromPhone.NothingOlder)));
        Assert.AreEqual("EngineOlderNoAnswer", OlderMessages.NoteKey(new OlderAnswer(OlderFromPhone.NoAnswer)));
        Assert.AreEqual("EngineOlderOffline", OlderMessages.NoteKey(new OlderAnswer(OlderFromPhone.Offline)));
        Assert.AreEqual("EngineOlderTooSoon", OlderMessages.NoteKey(new OlderAnswer(OlderFromPhone.TooSoon)));
        Assert.AreEqual(new OlderAnswer(OlderFromPhone.Got, 7), EngineJson.ReadOlder("""{"older":"got","added":7}"""));
        Assert.AreEqual(new OlderAnswer(OlderFromPhone.NothingOlder), EngineJson.ReadOlder("""{"older":"none","added":0}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadOlder("""{"older":"maybe","added":0}"""));
    }

    [TestMethod]
    public async Task LoadBackToAsync_FarMessage_ReadsBackToItInOneGoWithAPageAbove()
    {
        var engine = WithMessages(2000);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        var older = new List<ConversationChangeKind>();
        store.Changed += (_, change) => older.Add(change.Kind);

        var result = await store.LoadBackToAsync(new MessagePlace(300 * 1000, 300));

        Assert.AreEqual(JumpResult.Here, result);
        var ids = Ids(store);
        // A page of 40 above the target, then everything to the newest, with no gap.
        CollectionAssert.AreEqual(Enumerable.Range(260, 2000 - 260 + 1).Select(i => (long)i).ToArray(), ids);
        Assert.IsTrue(store.HasOlder);
        Assert.HasCount(1, older.Where(kind => kind == ConversationChangeKind.Older).ToList(), "one change, not one per page");
    }

    [TestMethod]
    public async Task LoadBackToAsync_MessageAlreadyShown_ReadsNothing()
    {
        var engine = WithMessages(100);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        Assert.AreEqual(JumpResult.Here, await store.LoadBackToAsync(new MessagePlace(90 * 1000, 90)));
        Assert.HasCount(40, store.Rows());
    }

    [TestMethod]
    public async Task LoadBackToAsync_MessageThisPcDoesNotHave_SaysSoAndKeepsTheWindow()
    {
        var engine = WithMessages(100);
        engine.DeleteForMe(10);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        Assert.AreEqual(JumpResult.NotHere, await store.LoadBackToAsync(new MessagePlace(10 * 1000, 10)));
        Assert.HasCount(40, store.Rows());
    }

    [TestMethod]
    public async Task LoadBackToAsync_FurtherBackThanTheMost_SaysTooFar()
    {
        var engine = WithMessages(ConversationStore.MostRowsToJump + 100);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        Assert.AreEqual(JumpResult.TooFar, await store.LoadBackToAsync(new MessagePlace(1000, 1)));
        Assert.HasCount(40, store.Rows());
    }

    [TestMethod]
    public async Task OpenAsync_NoSuchChat_SaysMissing()
    {
        var engine = new FakeEngine();
        using var store = new ConversationStore(engine, 99);
        var changes = new List<ConversationChangeKind>();
        store.Changed += (_, change) => changes.Add(change.Kind);

        await store.OpenAsync();

        CollectionAssert.AreEqual(new[] { ConversationChangeKind.Missing }, changes);
        Assert.IsFalse(store.IsOpen);
    }

    [TestMethod]
    public async Task OpenAsync_ChatThatBecamePartOfAnother_SaysWhere()
    {
        var engine = WithMessages(3);
        engine.MoveChat(ChatId, 8);
        using var store = new ConversationStore(engine, ChatId);

        await store.OpenAsync();

        Assert.AreEqual(8, store.MovedTo);
        Assert.IsFalse(store.IsOpen);
    }

    [TestMethod]
    public async Task RefreshAsync_NewEditedAndDeletedMessages()
    {
        var engine = WithMessages(5);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        var lastChange = default(ConversationChange);
        store.Changed += (_, change) => lastChange = change;

        engine.PutMessages(ChatId, false, Msg(6, 6000), Msg(7, 7000, sender: 0), Msg(2, 2000, text: "edited"));
        engine.DeleteForMe(4);
        await store.RefreshAsync();

        CollectionAssert.AreEqual(new long[] { 1, 2, 3, 5, 6, 7 }, Ids(store));
        Assert.AreEqual("edited", store.Rows()[1].Text);
        Assert.AreEqual(new ConversationChange(ConversationChangeKind.Live, 1), lastChange, "only the other person's new message counts");
    }

    [TestMethod]
    public async Task RefreshAsync_TwiceInARow_ChangesNothing()
    {
        var engine = WithMessages(5);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        engine.PutMessages(ChatId, false, Msg(6, 6000));
        await store.RefreshAsync();
        var changed = 0;
        store.Changed += (_, _) => changed++;

        await store.RefreshAsync();

        Assert.AreEqual(0, changed);
    }

    [TestMethod]
    public async Task RefreshAsync_MessageThatMovesInTime_GoesToItsPlace()
    {
        var engine = WithMessages(5);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        engine.PutMessages(ChatId, false, Msg(2, 4500));
        await store.RefreshAsync();

        CollectionAssert.AreEqual(new long[] { 1, 3, 4, 2, 5 }, Ids(store));
    }

    [TestMethod]
    public async Task RefreshAsync_ClearedChat_ReadsTheWindowAgain()
    {
        var engine = WithMessages(10);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        engine.Clear(ChatId, 7000);
        await store.RefreshAsync();

        CollectionAssert.AreEqual(new long[] { 8, 9, 10 }, Ids(store));
    }

    [TestMethod]
    public async Task RefreshAsync_RenamedPerson_ShowsTheNewName()
    {
        var engine = WithMessages(3);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        engine.Rename(7, "Someone else");
        await store.RefreshAsync();

        Assert.IsTrue(store.Rows().All(r => r.Sender.Name == "Someone else"));
    }

    [TestMethod]
    public async Task RevisionChanged_WhileActive_CatchesUp_AndWhileInactiveWaits()
    {
        var engine = WithMessages(3);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        var live = new TaskCompletionSource();
        store.Changed += (_, change) => { if (change.Kind == ConversationChangeKind.Live) live.TrySetResult(); };

        engine.PutMessages(ChatId, true, Msg(4, 4000));
        await Task.Delay(50);
        Assert.HasCount(3, store.Rows(), "an inactive chat reads nothing");

        store.SetActive(true);
        await live.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new long[] { 1, 2, 3, 4 }, Ids(store));
    }

    [TestMethod]
    public async Task RevisionChanged_ReadFails_TriesAgainOnlyAtTheNextRevision()
    {
        // As the chat list (d16): a stopped core's NotStarted isn't read again in a loop.
        var engine = WithMessages(3);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        store.SetActive(true);
        await Task.Delay(50);
        var reads = engine.MessageChangeReads;

        engine.Stopped = true;
        engine.PutMessages(ChatId, true, Msg(4, 4000));
        await Task.Delay(200);
        Assert.AreEqual(reads + 1, engine.MessageChangeReads, "one failed read, not a loop");

        var live = new TaskCompletionSource();
        store.Changed += (_, change) => { if (change.Kind == ConversationChangeKind.Live) live.TrySetResult(); };
        engine.Stopped = false;
        engine.PutMessages(ChatId, true, Msg(5, 5000));
        await live.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new long[] { 1, 2, 3, 4, 5 }, Ids(store), "the next revision reads both");
    }

    [TestMethod]
    public async Task LoadOlderAsync_ChangeWhilePageIsRead_IsNotLost()
    {
        var engine = WithMessages(60);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        engine.AfterPageRead = () =>
        {
            engine.AfterPageRead = null;
            engine.PutMessages(ChatId, false, Msg(5, 5000, text: "edited meanwhile"), Msg(61, 61_000));
        };

        await store.LoadOlderAsync();

        CollectionAssert.AreEqual(engine.MessageTruth(ChatId), Ids(store));
        Assert.AreEqual("edited meanwhile", store.Rows().Single(r => r.Id == 5).Text);
    }

    [TestMethod]
    public async Task ManyRandomChanges_ShowTheSameAsAFreshRead()
    {
        var random = new Random(9);
        var engine = WithMessages(80);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        await store.LoadOlderAsync();
        long next = 81;

        for (int round = 0; round < 40; round++)
        {
            var shown = engine.MessageTruth(ChatId);
            var some = shown[random.Next(shown.Length)];
            switch (random.Next(5))
            {
                case 0: engine.PutMessages(ChatId, false, Msg(next, next++ * 1000)); break;
                case 1: engine.PutMessages(ChatId, false, Msg(some, some * 1000, text: $"edit {round}")); break;
                case 2: engine.DeleteForMe(shown[^(1 + random.Next(Math.Min(shown.Length, 30)))]); break;
                case 3: engine.Rename(7, $"name {round}"); break;
                // A message that shows later than it was, as one that comes after a change to it.
                case 4: engine.PutMessages(ChatId, false, Msg(some, (next * 1000) - 500)); break;
            }
            if (random.Next(3) == 0) await store.RefreshAsync();
        }
        await store.RefreshAsync();

        var rows = store.Rows();
        var truth = (await engine.ReadMessagesAsync(ChatId, MessagePart.From, rows[0].Place, 500)).Messages;
        CollectionAssert.AreEqual(truth.Select(r => r.Id).ToArray(), rows.Select(r => r.Id).ToArray());
        Assert.IsTrue(truth.Zip(rows).All(pair => pair.First.SameAs(pair.Second)), "every row as stored");
    }
    [TestMethod]
    public async Task MarkReadAsync_MarksUpToTheNewestOnce()
    {
        var engine = WithMessages(3);
        engine.SetRead(ChatId, new MessagePlace(1000, 1), unread: 2);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        Assert.IsTrue(await store.MarkReadAsync());
        Assert.IsFalse(await store.MarkReadAsync(), "nothing new since");
        Assert.AreEqual((ChatId, new MessagePlace(3000, 3)), engine.MarkedRead.Single());
        Assert.AreEqual(new MessagePlace(1000, 1), store.ReadAtOpen, "the unread line stays where it was");
    }

    [TestMethod]
    public async Task OpenAsync_Again_ReadsTheNewReadPlaceAndWhatCameMeanwhile()
    {
        var engine = WithMessages(50);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        await store.LoadOlderAsync();

        engine.PutMessages(ChatId, false, Msg(51, 51_000));
        engine.SetRead(ChatId, new MessagePlace(50_000, 50), unread: 1);
        await store.OpenAsync();

        CollectionAssert.AreEqual(engine.MessageTruth(ChatId), Ids(store), "the older page stays");
        Assert.AreEqual(new MessagePlace(50_000, 50), store.ReadAtOpen);
        Assert.AreEqual(1, store.UnreadAtOpen);
    }

    [TestMethod]
    public async Task MarkReadAsync_AllRead_AsksNothing()
    {
        var engine = WithMessages(3);
        engine.SetRead(ChatId, new MessagePlace(3000, 3), unread: 0);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        Assert.IsFalse(await store.MarkReadAsync());
        Assert.IsEmpty(engine.MarkedRead);
    }

    /// <summary>
    /// C4 (Ashish's yes of 25 Dec): a chat marked unread on the phone is read by opening it, though
    /// nothing is new; once. A mark from the phone while it stays open stands until it is opened again.
    /// </summary>
    [TestMethod]
    public async Task MarkReadAsync_MarkedUnread_ReadsItOnOpenOnlyAndOnce()
    {
        var engine = WithMessages(3);
        engine.SetRead(ChatId, new MessagePlace(3000, 3), unread: 0);
        engine.SetMarkedUnread(ChatId);
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();

        Assert.IsTrue(store.MarkedAtOpen);
        Assert.IsTrue(await store.MarkReadAsync());
        Assert.IsFalse(await store.MarkReadAsync(), "once");

        // Marked unread on the phone while the chat stays open here: People doesn't undo it.
        engine.SetMarkedUnread(ChatId);
        Assert.IsFalse(await store.MarkReadAsync());
        Assert.HasCount(1, engine.MarkedRead);

        // Opened again: that reads it.
        await store.OpenAsync();
        Assert.IsTrue(await store.MarkReadAsync());
        Assert.HasCount(2, engine.MarkedRead);
    }
}
