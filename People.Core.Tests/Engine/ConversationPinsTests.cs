using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>The open chat's pins and what the user may change there (plan-09 D2b), on the fake core with made-up messages (SEC-REL-03).</summary>
[TestClass]
public sealed class ConversationPinsTests
{
    private const long ChatId = 5;

    [TestMethod]
    public async Task OpenAsync_ReadsThePinsAndWhoMayPin()
    {
        var engine = new FakeEngine { Admin = true, CanPinHere = true };
        engine.PutMessages(ChatId, false, Msg(1, 1_000), Msg(2, 2_000));
        engine.SetPins(ChatId, false, Pinned(2, 9_000_000), Pinned(1, 8_000_000));
        using var store = new ConversationStore(engine, ChatId);

        await store.OpenAsync();

        Assert.IsTrue(store.Admin);
        Assert.IsTrue(store.CanPin);
        CollectionAssert.AreEqual(new long[] { 2, 1 }, store.Pins.Select(p => p.Id).ToArray());
    }

    [TestMethod]
    public async Task RefreshAsync_APinAloneIsAChange()
    {
        var engine = new FakeEngine();
        engine.PutMessages(ChatId, false, Msg(1, 1_000));
        using var store = new ConversationStore(engine, ChatId);
        await store.OpenAsync();
        Assert.IsEmpty(store.Pins);
        var changes = new List<ConversationChangeKind>();
        store.Changed += (_, change) => changes.Add(change.Kind);

        engine.SetPins(ChatId, false, Pinned(1, 9_000_000));
        await store.RefreshAsync();

        Assert.AreEqual(1, Assert.ContainsSingle(store.Pins).Id);
        CollectionAssert.AreEqual(new[] { ConversationChangeKind.Live }, changes, "the bar shows it");

        engine.PutMessages(ChatId, false, Msg(1, 1_000, text: "changed"));
        await store.RefreshAsync();
        Assert.AreEqual(1, Assert.ContainsSingle(store.Pins).Id, "a change without pins keeps them");

        engine.SetPins(ChatId, false);
        await store.RefreshAsync();
        Assert.IsEmpty(store.Pins, "unpinned");
    }

    [TestMethod]
    public void IsDeleting_OnlyWhileADeleteForEveryoneWaits()
    {
        var row = Msg(1, 1_000, sender: 0, text: "made up");
        Assert.IsFalse(row.IsDeleting);
        Assert.IsTrue((row with { Pending = PendingChange.DeleteForEveryone | PendingChange.Star }).IsDeleting);
        Assert.IsFalse((row with { Pending = PendingChange.DeleteForEveryone, Revoked = true }).IsDeleting, "WhatsApp has it: deleted");
        Assert.IsFalse((row with { Pending = PendingChange.DeleteForMe }).IsDeleting);
    }

    [TestMethod]
    public void AsMessage_APinShowsAsItsMessage()
    {
        var pin = Pinned(7, 9_000_000, text: "made up");
        var row = pin.AsMessage();
        Assert.AreEqual(7, row.Id);
        Assert.AreEqual("made up", row.Text);
        Assert.AreEqual(MessageKind.Text, row.Kind);
        Assert.AreEqual(3, row.Sender.Id);
        Assert.IsTrue(pin.SameAs(Pinned(7, 9_000_000, text: "made up")));
        Assert.IsFalse(pin.SameAs(Pinned(7, 9_500_000, text: "made up")), "pinned again for longer");
    }

    /// <summary>An album's pin changes when a photo of it comes or goes (joined-build test): the bar counts them.</summary>
    [TestMethod]
    public void SameAs_AnAlbumsPinWithOtherPhotosIsAnother()
    {
        var pin = Pinned(7, 9_000_000) with { Album = new PinnedAlbum(2, 0, [8, 9]) };
        Assert.IsTrue(pin.SameAs(Pinned(7, 9_000_000) with { Album = new PinnedAlbum(2, 0, [8, 9]) }));
        Assert.IsFalse(pin.SameAs(Pinned(7, 9_000_000) with { Album = new PinnedAlbum(3, 0, [8, 9, 10]) }), "a third photo came");
        Assert.IsFalse(pin.SameAs(Pinned(7, 9_000_000)), "no album now");
        Assert.IsFalse(Pinned(7, 9_000_000).SameAs(pin));
    }
}