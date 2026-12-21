using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>When the new core is started, started again and linked again (plan-09 C1).</summary>
[TestClass]
public sealed class EngineLifetimeTests
{
    private const string Folder = @"C:\made-up\engine";

    [TestMethod]
    public async Task StartAsync_StartsOnceAndAgainOnlyAfterAFailure()
    {
        var engine = new FakeEngine { FailNextStart = EngineError.Io };
        using var store = new ChatListStore(engine);
        var lifetime = new EngineLifetime(engine, store, Folder);

        await Assert.ThrowsExactlyAsync<EngineException>(lifetime.StartAsync);
        await lifetime.StartAsync();
        await lifetime.StartAsync();

        CollectionAssert.AreEqual(new[] { "start", "start" }, engine.Calls);
    }

    [TestMethod]
    public async Task StartAgainAsync_ShutsDownAndStartsWithTheSameAccount()
    {
        var engine = new FakeEngine();
        using var store = new ChatListStore(engine);
        var lifetime = new EngineLifetime(engine, store, Folder);
        await lifetime.StartAsync();

        await lifetime.StartAgainAsync();

        CollectionAssert.AreEqual(new[] { "start", "shut down", "start" }, engine.Calls);
    }

    [TestMethod]
    public async Task LinkAgainAsync_ForgetsTheAccountAndEmptiesTheList()
    {
        var engine = new FakeEngine();
        engine.Put(Chat(1, 100));
        using var store = new ChatListStore(engine);
        var lifetime = new EngineLifetime(engine, store, Folder);
        await lifetime.StartAsync();
        await store.LoadAsync(ChatFolder.Chats);

        await lifetime.LinkAgainAsync();

        CollectionAssert.AreEqual(new[] { "start", "shut down", "forget", "start" }, engine.Calls);
        Assert.IsEmpty(store.Rows(ChatFolder.Chats));
        Assert.IsFalse(store.IsLoaded(ChatFolder.Chats));
    }

    [TestMethod]
    public async Task ShutDownAsync_DoesNothingBeforeAStart()
    {
        var engine = new FakeEngine();
        using var store = new ChatListStore(engine);
        var lifetime = new EngineLifetime(engine, store, Folder);

        await lifetime.ShutDownAsync();

        Assert.IsEmpty(engine.Calls);
    }
}
