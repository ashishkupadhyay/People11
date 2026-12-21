using System.Text;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The JSON of <c>engine/ffi/rows.rs</c>, with made-up data (SEC-REL-03).</summary>
[TestClass]
public sealed class EngineJsonTests
{
    private const string Page = """
        {"rev":42,"chats":[
          {"id":7,"kind":0,"folder":1,"pinnedTsMs":0,"lastTsMs":1700000000000,"jid":null,"title":null,
           "avatarId":"a1","unread":2,"markedUnread":false,"mutedUntilMs":-1,"ephemeralExpiryS":0,"historyComplete":true,
           "person":{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana","saved":true},
           "preview":{"msgId":9,"kind":7,"text":null,"fileName":null,"durationMs":12000,"revoked":false,"ack":3,
                      "sendError":null,"sender":{"id":0,"jid":null,"name":null,"saved":false}}},
          {"id":8,"kind":1,"folder":1,"pinnedTsMs":5,"lastTsMs":1,"jid":"1203630@g.us","title":"Group",
           "avatarId":null,"unread":0,"markedUnread":true,"mutedUntilMs":0,"ephemeralExpiryS":86400,"historyComplete":false,
           "person":null,"preview":null}]}
        """;

    [TestMethod]
    public void ReadPage_ReadsEveryField()
    {
        var page = EngineJson.ReadPage(Page);

        Assert.AreEqual(42, page.Rev);
        Assert.HasCount(2, page.Chats);
        var ana = page.Chats[0];
        Assert.AreEqual(ChatKind.Person, ana.Kind);
        Assert.AreEqual(ChatFolder.Chats, ana.Folder);
        Assert.AreEqual("491111@s.whatsapp.net", ana.Person!.Jid);
        Assert.IsTrue(ana.IsMutedAt(0));
        Assert.AreEqual(MessageKind.Voice, ana.Preview!.Kind);
        Assert.AreEqual(12000, ana.Preview.DurationMs);
        Assert.AreEqual(MessageAck.Read, ana.Preview.Ack);
        Assert.IsTrue(ana.Preview.Sender.IsMe);
        var group = page.Chats[1];
        Assert.AreEqual(ChatKind.Group, group.Kind);
        Assert.IsTrue(group.IsPinned);
        Assert.IsTrue(group.MarkedUnread);
        Assert.IsNull(group.Preview);
    }

    [TestMethod]
    public void ReadChangesAndUnread_ReadEveryField()
    {
        var changes = EngineJson.ReadChanges("""{"rev":5,"chats":[],"merged":[{"gone":3,"into":1}],"people":[4],"historyWaiting":2}""");
        Assert.AreEqual(new MergedChat(3, 1), changes.Merged.Single());
        Assert.AreEqual(4, changes.People.Single());
        Assert.AreEqual(2, changes.HistoryWaiting);

        Assert.AreEqual(new UnreadCounts(2, 5, 382, 122), EngineJson.ReadUnread("""{"chats":2,"messages":5,"archived":382,"archivedUnread":122}"""));
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("""{"rev":1}""")]
    [DataRow("""{"rev":1,"chats":[{"id":1}]}""")]
    [DataRow("null")]
    public void ReadPage_Malformed_Throws(string json)
    {
        var ex = Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadPage(json));
        Assert.AreEqual(EngineError.InvalidResponse, ex.Error);
    }

    [TestMethod]
    public void ReadEvents_KeepsTheNewCoresEventsOnly()
    {
        var batch = Encoding.UTF8.GetBytes("""
            [{"type":"syncProgress","progress":50},
             {"type":"engineStatus","catchingUp":0,"phase":"linking","code":"made-up","validMs":60000},
             {"type":"engineStatus","phase":"linking"},
             {"type":"engineStatus","phase":"somethingNew"},
             {"type":"engineRev","rev":12},
             {"type":"engineStatus","catchingUp":240,"phase":"connected"},
             {"type":"engineStatus","catchingUp":0,"phase":"ended","end":"banned","bannedForMs":3000},
             {"type":"engineStatus","catchingUp":0,"phase":"ended","end":"loggedOut"}]
            """);

        var events = EngineJson.ReadEvents(batch);

        Assert.HasCount(5, events);
        var linking = ((EngineEvent.StatusChanged)events[0]).Status;
        Assert.AreEqual(new EngineStatus(EnginePhase.Linking, 0, "made-up", 60000), linking);
        Assert.DoesNotContain("made-up", linking.ToString(), "the code never goes to a log");
        Assert.AreEqual(new EngineEvent.Revision(12), events[1]);
        Assert.AreEqual(240, ((EngineEvent.StatusChanged)events[2]).Status.CatchingUp);
        Assert.AreEqual(new EngineStatus(EnginePhase.Ended, End: EngineEnd.Banned, BannedForMs: 3000), ((EngineEvent.StatusChanged)events[3]).Status);
        Assert.AreEqual(EngineEnd.LoggedOut, ((EngineEvent.StatusChanged)events[4]).Status.End);
    }

    [TestMethod]
    public void ReadEvents_MalformedBatch_GivesNothing()
    {
        Assert.IsEmpty(EngineJson.ReadEvents(Encoding.UTF8.GetBytes("[{\"type\":")));
        Assert.IsEmpty(EngineJson.ReadEvents(Encoding.UTF8.GetBytes("{\"type\":\"engineRev\",\"rev\":1}")));
    }
}
