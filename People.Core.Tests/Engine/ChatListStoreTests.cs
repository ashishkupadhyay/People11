using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

[TestClass]
public sealed class ChatListStoreTests
{
    private static long[] Ids(ChatListStore store, ChatFolder folder) => store.Rows(folder).Select(r => r.Id).ToArray();

    private static async Task LoadAll(ChatListStore store, ChatFolder folder)
    {
        await store.LoadAsync(folder);
        while (store.HasMore(folder)) await store.LoadMoreAsync(folder);
    }

    [TestMethod]
    public async Task LoadAsync_PinnedFirstThenNewest()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100), Chat(2, 300), Chat(3, 200, pinnedTsMs: 5), Chat(4, 50, pinnedTsMs: 9), Chat(5, 400, ChatFolder.Archived));
        using var store = new ChatListStore(engine);

        await store.LoadAsync(ChatFolder.Chats);

        CollectionAssert.AreEqual(new long[] { 4, 3, 2, 1 }, Ids(store, ChatFolder.Chats));
        Assert.IsFalse(store.HasMore(ChatFolder.Chats));
        Assert.IsEmpty(store.Rows(ChatFolder.Archived), "the archive is read only when it is opened");
        Assert.AreEqual(1, store.Unread.Archived);
    }

    [TestMethod]
    public async Task RefreshAsync_ChatMovesToTheArchiveAndBack()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100), Chat(2, 200), Chat(3, 300, ChatFolder.Archived));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);
        await store.LoadAsync(ChatFolder.Archived);

        engine.Put(Chat(2, 200, ChatFolder.Archived));
        await store.RefreshAsync();
        CollectionAssert.AreEqual(new long[] { 1 }, Ids(store, ChatFolder.Chats));
        CollectionAssert.AreEqual(new long[] { 3, 2 }, Ids(store, ChatFolder.Archived));
        Assert.AreEqual(2, store.Unread.Archived);

        engine.Put(Chat(2, 500, ChatFolder.Chats, unread: 1));
        await store.RefreshAsync();
        CollectionAssert.AreEqual(new long[] { 2, 1 }, Ids(store, ChatFolder.Chats));
        CollectionAssert.AreEqual(new long[] { 3 }, Ids(store, ChatFolder.Archived));
        Assert.AreEqual(new UnreadCounts(1, 1, 1, 0), store.Unread);
    }

    [TestMethod]
    public async Task RefreshAsync_TwoChatsBecomeOne()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100), Chat(2, 200), Chat(3, 300));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);

        engine.Merge(gone: 3, into: 1);
        engine.Put(Chat(1, 300));
        await store.RefreshAsync();

        CollectionAssert.AreEqual(new long[] { 1, 2 }, Ids(store, ChatFolder.Chats));
    }

    [TestMethod]
    public async Task RefreshAsync_HiddenChatLeaves()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100), Chat(2, 200));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);

        engine.Put(Chat(2, 200, ChatFolder.Hidden));
        await store.RefreshAsync();

        CollectionAssert.AreEqual(new long[] { 1 }, Ids(store, ChatFolder.Chats));
    }

    [TestMethod]
    public async Task LoadMoreAsync_NoChatSkippedOrRepeatedWhileMessagesArrive()
    {
        var engine = new FakeEngine();
        engine.Put(Enumerable.Range(1, 130).Select(i => Chat(i, i * 10)).ToArray());
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);
        Assert.HasCount(ChatListStore.PageSize, store.Rows(ChatFolder.Chats));

        // A chat below the last row read gets a message, and one above it falls below.
        engine.Put(Chat(5, 5000), Chat(100, 1));
        await store.RefreshAsync();
        Assert.AreEqual(5, store.Rows(ChatFolder.Chats)[0].Id);
        Assert.IsFalse(Ids(store, ChatFolder.Chats).Contains(100), "it comes with a later page");

        await store.LoadMoreAsync(ChatFolder.Chats);
        engine.Put(Chat(40, 6000));
        await store.RefreshAsync();
        await LoadAll(store, ChatFolder.Chats);

        CollectionAssert.AreEqual(engine.Truth(ChatFolder.Chats).ToArray(), Ids(store, ChatFolder.Chats));
    }

    [TestMethod]
    public async Task LoadMoreAsync_ChangeDuringThePageRead_IsApplied()
    {
        var engine = new FakeEngine();
        engine.Put(Enumerable.Range(1, 80).Select(i => Chat(i, i * 10)).ToArray());
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);

        // Committed after the page was read, without an event yet.
        engine.AfterPageRead = () =>
        {
            engine.AfterPageRead = null;
            engine.Put(Chat(3, 9000, unread: 2), Chat(70, 9100, ChatFolder.Archived));
        };
        await store.LoadMoreAsync(ChatFolder.Chats);

        CollectionAssert.AreEqual(engine.Truth(ChatFolder.Chats).ToArray(), Ids(store, ChatFolder.Chats));
        Assert.AreEqual(2, store.Rows(ChatFolder.Chats).Single(r => r.Id == 3).Unread);
    }

    [TestMethod]
    public async Task RevisionChanged_ReadsTheChangesByItself()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100), Chat(2, 200));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Changed += (_, folder) =>
        {
            if (folder == ChatFolder.Chats && store.Rows(folder)[0].Id == 1) changed.TrySetResult();
        };

        engine.Put(tell: true, Chat(1, 300));

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new long[] { 1, 2 }, Ids(store, ChatFolder.Chats));
    }

    [TestMethod]
    public async Task RevisionChanged_HistoryDoneWithoutAChatOnScreen_IsTold()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);
        engine.SetHistoryWaiting(1);
        await store.RefreshAsync();
        Assert.AreEqual(1, store.HistoryWaiting);
        var told = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.HistoryWaitingChanged += (_, waiting) => told.TrySetResult(waiting);

        // The last piece of history is stored in a commit that changes no chat that was read.
        engine.SetHistoryWaiting(0);

        Assert.AreEqual(0, await told.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(0, store.HistoryWaiting);
    }

    [TestMethod]
    public async Task RefreshAsync_ArchivedChatChangesBeforeTheArchiveIsOpened_CountsItAgain()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100), Chat(2, 50, ChatFolder.Archived));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);
        Assert.AreEqual(0, store.Unread.ArchivedUnread);

        engine.Put(Chat(2, 60, ChatFolder.Archived, unread: 1));
        await store.RefreshAsync();

        Assert.AreEqual(1, store.Unread.ArchivedUnread, "the Archived row's number follows a chat that isn't read yet");
    }

    [TestMethod]
    public async Task RevisionChanged_BeforeTheFirstPage_ReadsNothing()
    {
        var engine = new FakeEngine();
        using var store = new ChatListStore(engine);

        engine.Put(tell: true, Chat(1, 100));
        await Task.Delay(50);

        Assert.AreEqual(0, engine.ChangeReads);
        await store.LoadAsync(ChatFolder.Chats);
        CollectionAssert.AreEqual(new long[] { 1 }, Ids(store, ChatFolder.Chats));
    }

    [TestMethod]
    public async Task RevisionChanged_ReadFails_TriesAgainOnlyAtTheNextRevision()
    {
        // d16: while quitting, the stopped core's NotStarted was read 9742 times in 1.3 s.
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);
        var reads = engine.ChangeReads;

        engine.Stopped = true;
        engine.Put(tell: true, Chat(2, 200));
        await Task.Delay(200);
        Assert.AreEqual(reads + 1, engine.ChangeReads, "one failed read, not a loop");

        engine.Stopped = false;
        engine.Put(tell: true, Chat(3, 300));
        for (var i = 0; i < 100 && Ids(store, ChatFolder.Chats).Length < 3; i++) await Task.Delay(20);
        CollectionAssert.AreEqual(new long[] { 3, 2, 1 }, Ids(store, ChatFolder.Chats), "the next revision reads both");
    }

    [TestMethod]
    public async Task Clear_ForgetsEverything()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100, unread: 3));
        using var store = new ChatListStore(engine);
        await store.LoadAsync(ChatFolder.Chats);

        store.Clear();

        Assert.IsEmpty(store.Rows(ChatFolder.Chats));
        Assert.IsFalse(store.IsLoaded(ChatFolder.Chats));
        Assert.AreEqual(UnreadCounts.None, store.Unread);
    }
}
