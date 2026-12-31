using System.Text;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The JSON of a message's changes (plan-09 D2b, <c>engine/ffi/changes.rs</c>), with made-up data (SEC-REL-03).</summary>
[TestClass]
public sealed class EngineJsonChangesTests
{
    private const string Sender = """{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana"}""";

    private static string Message(long id, string extra = "") => $$"""
        {"id":{{id}},"waId":"W{{id}}","tsMs":1700000001000,"tsSource":0,"kind":1,"text":"made up","caption":null,"details":null,"named":null,
         "forwarded":0,"ack":2,"sendError":null,"editedTsMs":0,"expiresMs":0,"revoked":false,"starred":false,"hasThumbnail":false,
         "sender":{{Sender}},"quote":null,"media":null,"preview":null,"reactions":[]{{extra}}}
        """;

    private static string Pin(long id, long endsMs) => $$"""
        {"id":{{id}},"tsMs":1700000001000,"kind":1,"text":"made up","caption":null,"details":null,"hasThumbnail":false,
         "sender":{{Sender}},"media":null,"pinnedMs":1700000005000,"endsMs":{{endsMs}}}
        """;

    private static string Opening(string extra) => $$"""
        {"rev":12,"read":{"tsMs":1700000000000,"id":40},"unread":0,"members":[],"movedTo":null,"more":false,"draft":null,
         "messages":[{{Message(41, ",\"pending\":5")}},{{Message(42)}}]{{extra}}}
        """;

    [TestMethod]
    public void ReadOpening_ReadsThePinsAndWhatTheUserMayDo()
    {
        var opening = EngineJson.ReadOpening(Opening($$""","admin":true,"canPin":true,"editLimitS":1200,"pins":[{{Pin(42, 1700604805000)}}]"""))!;

        Assert.IsTrue(opening.Admin);
        Assert.IsTrue(opening.CanPin);
        Assert.AreEqual(1200, opening.EditLimitS);
        var pin = Assert.ContainsSingle(opening.Pins!);
        Assert.AreEqual(42, pin.Id);
        Assert.AreEqual(1700604805000, pin.EndsMs);
        Assert.AreEqual("Ana Silva", pin.Sender.Name);
        Assert.AreEqual(PendingChange.React | PendingChange.DeleteForEveryone, opening.Messages[0].Pending);
        Assert.IsTrue(opening.Messages[0].IsDeleting, "a delete for everyone waits for WhatsApp");
        Assert.AreEqual(PendingChange.None, opening.Messages[1].Pending);
    }

    [TestMethod]
    public void ReadOpening_ACoreBeforeD2bGivesTheDefaults()
    {
        var opening = EngineJson.ReadOpening(Opening(string.Empty))!;
        Assert.IsFalse(opening.Admin);
        Assert.IsFalse(opening.CanPin);
        Assert.AreEqual(900, opening.EditLimitS, "WhatsApp's own default for the edit entry point");
        Assert.IsTrue(opening.Pins is null || opening.Pins.Count == 0);
    }

    [TestMethod]
    public void ReadMessageChanges_ReadsThePins()
    {
        var changes = EngineJson.ReadMessageChanges($$"""{"rev":13,"messages":[],"gone":[],"count":2,"people":[],"movedTo":null,"pins":[{{Pin(42, 0)}}]}""");
        Assert.AreEqual(42, Assert.ContainsSingle(changes.Pins!).Id);
        Assert.IsNull(EngineJson.ReadMessageChanges("""{"rev":13,"messages":[],"gone":[],"count":2,"people":[],"movedTo":null}""").Pins, "no pins: unchanged");
    }

    /// <summary>A whole album pinned by its header (joined-build test): its photos and videos come with the pin.</summary>
    [TestMethod]
    public void ReadMessageChanges_ReadsAnAlbumsPin()
    {
        var album = $$"""
            {"id":50,"tsMs":1700000002000,"album":{"photos":2,"videos":1,"items":[51,52,53]},"kind":0,"text":null,"caption":null,"details":null,
             "hasThumbnail":false,"sender":{{Sender}},"media":null,"pinnedMs":1700000005000,"endsMs":1700604805000}
            """;
        var changes = EngineJson.ReadMessageChanges($$"""{"rev":13,"messages":[],"gone":[],"count":2,"people":[],"movedTo":null,"pins":[{{album}},{{Pin(42, 0)}}]}""");

        var (grid, one) = (changes.Pins![0], changes.Pins[1]);
        Assert.AreEqual(2, grid.Album!.Photos);
        Assert.AreEqual(1, grid.Album.Videos);
        CollectionAssert.AreEqual(new long[] { 51, 52, 53 }, grid.Album.Items.ToArray());
        Assert.IsTrue(grid.Covers(52), "its photos are pinned with it");
        Assert.IsFalse(grid.Covers(42));
        Assert.IsNull(one.Album, "one message's pin has no album");
        Assert.IsTrue(one.Covers(42));
    }

    [TestMethod]
    public void ReadDoneAndReadEdited_ReadTheAnswers()
    {
        Assert.IsTrue(EngineJson.ReadDone("""{"done":true}"""));
        Assert.IsFalse(EngineJson.ReadDone("""{"done":false}"""));
        Assert.AreEqual(EditResult.Done, EngineJson.ReadEdited("""{"done":true}"""));
        Assert.AreEqual(EditResult.TooLate, EngineJson.ReadEdited("""{"done":false,"why":"tooLate"}"""));
        Assert.AreEqual(EditResult.BadText, EngineJson.ReadEdited("""{"done":false,"why":"badText"}"""));
        Assert.AreEqual(EditResult.NotEditable, EngineJson.ReadEdited("""{"done":false,"why":"somethingNew"}"""));
    }

    [TestMethod]
    public void ReadEvents_ReadsWhatWhatsAppRefused()
    {
        var events = EngineJson.ReadEvents(Encoding.UTF8.GetBytes("""
            [{"type":"engineRefused","refused":[{"chat":5,"id":41,"kind":"deleteForEveryone"},{"chat":5,"id":42,"kind":"somethingNew"},
                                                {"chat":0,"id":43,"kind":"star"},{"chat":6,"id":44,"kind":"unpin"}]}]
            """));

        var refused = ((EngineEvent.Refused)Assert.ContainsSingle(events)).Changes;
        CollectionAssert.AreEqual(
            new[] { new ChangeRefusal(5, 41, ChangeKind.DeleteForEveryone), new ChangeRefusal(6, 44, ChangeKind.Unpin) },
            refused.ToArray(),
            "unknown kinds and bad IDs are left out");
    }

    /// <summary>A mute or an unmute given up (E1) names the chat and no message.</summary>
    [TestMethod]
    public void ReadEvents_ReadsAChatChangeGivenUp()
    {
        var events = EngineJson.ReadEvents(Encoding.UTF8.GetBytes("""
            [{"type":"engineRefused","refused":[{"chat":7,"id":0,"kind":"mute"},{"chat":8,"id":0,"kind":"unmute"},
                                                {"chat":9,"id":45,"kind":"mute"},{"chat":10,"id":0,"kind":"star"}]}]
            """));

        var refused = ((EngineEvent.Refused)Assert.ContainsSingle(events)).Changes;
        CollectionAssert.AreEqual(
            new[] { new ChangeRefusal(7, 0, ChangeKind.Mute), new ChangeRefusal(8, 0, ChangeKind.Unmute) },
            refused.ToArray(),
            "a chat change names no message; a message change always does");
        Assert.IsTrue(refused[0].IsChatChange);
    }

    /// <summary>A Keep or Unkeep given up (E2) names its message, as the other message changes do.</summary>
    [TestMethod]
    public void ReadEvents_ReadsAKeepGivenUp()
    {
        var events = EngineJson.ReadEvents(Encoding.UTF8.GetBytes("""
            [{"type":"engineRefused","refused":[{"chat":7,"id":46,"kind":"keep"},{"chat":7,"id":47,"kind":"unkeep"},
                                                {"chat":8,"id":0,"kind":"keep"}]}]
            """));

        var refused = ((EngineEvent.Refused)Assert.ContainsSingle(events)).Changes;
        CollectionAssert.AreEqual(
            new[] { new ChangeRefusal(7, 46, ChangeKind.Keep), new ChangeRefusal(7, 47, ChangeKind.Unkeep) },
            refused.ToArray(),
            "a keep without its message is left out");
        Assert.IsFalse(refused[0].IsChatChange);
    }
}
