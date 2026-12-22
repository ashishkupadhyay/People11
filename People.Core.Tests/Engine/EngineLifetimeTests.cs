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

    /// <summary>C3a retest: offline, a download kept trying until the connection gave up, minutes later.</summary>
    [TestMethod]
    public async Task StartAsync_PassesWindowsNetworkOnToTheCore()
    {
        var engine = new FakeEngine();
        using var store = new ChatListStore(engine);
        var network = new FakeNetwork { HasNetwork = false };
        var lifetime = new EngineLifetime(engine, store, Folder, network: network);

        network.Raise(false);
        Assert.IsEmpty(engine.Networks, "nothing before the start");

        await lifetime.StartAsync();
        CollectionAssert.AreEqual(new[] { false }, engine.Networks, "no network at the start");
        network.Raise(true);
        network.Raise(false);
        await lifetime.StartAgainAsync();
        CollectionAssert.AreEqual(new[] { false, true, false, false }, engine.Networks, "each change, and again after a new start");
    }

    [TestMethod]
    public async Task StartAsync_SaysNothingWhenThereIsANetwork()
    {
        var engine = new FakeEngine();
        using var store = new ChatListStore(engine);
        var lifetime = new EngineLifetime(engine, store, Folder, network: new FakeNetwork { HasNetwork = true });

        await lifetime.StartAsync();

        Assert.IsEmpty(engine.Networks, "the core connects anyway");
    }

    private sealed class FakeNetwork : INetworkWatch
    {
        public bool HasNetwork { get; set; }

        public event EventHandler<bool>? Changed;

        public void Raise(bool hasNetwork)
        {
            HasNetwork = hasNetwork;
            Changed?.Invoke(this, hasNetwork);
        }
    }
}
