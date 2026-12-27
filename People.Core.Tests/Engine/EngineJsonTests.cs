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
                      "sendError":null,"sender":{"id":0,"jid":null,"name":null,"saved":false},
                      "reaction":{"emoji":"👍","byMe":true,"kind":2,"text":"sunset","name":null}},
           "picture":"3-1700000000000.jpg","pictureDue":false},
          {"id":8,"kind":1,"folder":1,"pinnedTsMs":5,"lastTsMs":1,"jid":"1203630@g.us","title":"Group",
           "avatarId":null,"unread":0,"markedUnread":true,"mutedUntilMs":0,"ephemeralExpiryS":86400,"historyComplete":false,
           "person":null,"preview":null,"picture":null,"pictureDue":true,"writing":1,"draft":"made-up draft"}]}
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
        Assert.AreEqual(new PreviewReaction("👍", true, null, MessageKind.Image, "sunset"), ana.Preview.Reaction);
        var group = page.Chats[1];
        Assert.AreEqual(ChatKind.Group, group.Kind);
        Assert.IsTrue(group.IsPinned);
        Assert.IsTrue(group.MarkedUnread);
        Assert.IsNull(group.Preview);
        Assert.AreEqual("3-1700000000000.jpg", ana.Picture);
        Assert.IsFalse(ana.PictureDue);
        Assert.IsNull(group.Picture);
        Assert.IsTrue(group.PictureDue);
        Assert.AreEqual(ChatWriting.AdminsOnly, group.Writing);
        Assert.AreEqual(ChatWriting.Yes, ana.Writing, "a bridge before D1 says nothing: the user can write");
        Assert.AreEqual("made-up draft", group.Draft, "the draft the row shows (D2)");
        Assert.IsNull(ana.Draft);
    }

    [TestMethod]
    public void ReadOpening_ReadsTheMessageTheDraftAnswers()
    {
        const string quoted = """
            {"id":43,"waId":"W43","tsMs":1700000004000,"tsSource":0,"kind":1,"text":"made up","caption":null,"details":null,"named":null,
             "forwarded":0,"ack":0,"sendError":null,"editedTsMs":0,"expiresMs":0,"revoked":false,"starred":false,"hasThumbnail":false,
             "sender":{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana"},"quote":null,"media":null,"preview":null,"reactions":[]}
            """;
        var opening = EngineJson.ReadOpening(Opening.Replace("\"draft\":\"made-up draft\",", "\"draft\":\"\",\"draftQuoted\":" + quoted + ","))!;
        Assert.AreEqual(43, opening.DraftQuoted!.Id);
        Assert.AreEqual("made up", opening.DraftQuoted.Text);
        Assert.AreEqual(3, opening.DraftQuoted.Sender.Id);
        Assert.IsNull(EngineJson.ReadOpening(Opening)!.DraftQuoted, "none");
    }

    [TestMethod]
    public void ReadSent_ReadsTheNewMessagesId()
    {
        Assert.AreEqual(77, EngineJson.ReadSent("""{"id":77}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadSent("""{"id":0}"""), "an ID is positive");
    }

    [TestMethod]
    public void ReadPictureAndChatMedia_ReadTheirAnswers()
    {
        Assert.IsNull(EngineJson.ReadPicture("""{"path":null}"""), "no photo to show");
        Assert.AreEqual(@"C:\made-up\avatars\3-1.jpg", EngineJson.ReadPicture("""{"path":"C:\\made-up\\avatars\\3-1.jpg"}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadPicture("""{"path":"avatars\\3-1.jpg"}"""), "only a full path");
        Assert.AreEqual(new ChatMedia(2, 200), EngineJson.ReadChatMedia("""{"files":2,"bytes":200}"""));
    }

    /// <summary>D3: message info, with times not yet come as null; another's message has none.</summary>
    [TestMethod]
    public void ReadMessageInfo_ReadsWhoGotItAndWhen()
    {
        var json = """
            {"group":true,"sentMs":10000,"people":[
             {"person":{"id":5,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana","hiddenNumber":null,"verified":false},
              "deliveredMs":12000,"readMs":14000,"playedMs":null},
             {"person":{"id":6,"jid":null,"name":null,"saved":false,"firstName":null,"hiddenNumber":null,"verified":false},
              "deliveredMs":null,"readMs":null,"playedMs":null}]}
            """;

        var info = EngineJson.ReadMessageInfo(json);

        Assert.IsNotNull(info);
        Assert.IsTrue(info.Group);
        Assert.AreEqual(10000L, info.SentMs);
        Assert.HasCount(2, info.People);
        Assert.AreEqual("Ana Silva", info.People[0].Person.Name);
        Assert.AreEqual(14000L, info.People[0].ReadMs);
        Assert.IsNull(info.People[1].DeliveredMs);
        Assert.IsNull(EngineJson.ReadMessageInfo("null"));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadMessageInfo("""{"group":true,"sentMs":1,"people":[{"deliveredMs":1}]}"""), "a row without its person");
    }

    [TestMethod]
    public void ReadPersonPhoto_ReadsThePhotoAndTheirChat()
    {
        Assert.AreEqual(new PersonPhoto(null, null), EngineJson.ReadPersonPhoto("""{"path":null,"chat":null}"""));
        Assert.AreEqual(new PersonPhoto(@"C:\made-up\avatars\3-1.jpg", 7), EngineJson.ReadPersonPhoto("""{"path":"C:\\made-up\\avatars\\3-1.jpg","chat":7}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadPersonPhoto("""{"path":"3-1.jpg","chat":7}"""), "only a full path");
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadPersonPhoto("""{"path":null,"chat":0}"""), "a chat ID is positive");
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

    private const string Opening = """
        {"rev":12,"read":{"tsMs":1700000000000,"id":40},"unread":2,
         "members":[{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana"}],
         "movedTo":null,"more":true,"draft":"made-up draft","messages":[
          {"id":41,"waId":"W41","tsMs":1700000001000,"tsSource":0,"kind":7,"text":null,"caption":null,"details":null,"named":null,
           "forwarded":0,"ack":2,"sendError":null,"editedTsMs":0,"expiresMs":0,"revoked":false,"starred":true,"hasThumbnail":false,
           "sender":{"id":0,"jid":null,"name":null,"saved":false,"firstName":null},
           "quote":{"waId":"W40","kind":1,"preview":"hi","sender":{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana"},"msgId":40,"tsMs":1700000000000},
           "media":{"state":2,"hd":false,"mime":"audio/ogg","fileName":null,"size":5000,"width":null,"height":null,"durationMs":3000,"waveform":"AQID","localPath":null},
           "preview":{"state":2,"width":1200,"height":630,"localPath":"41.preview.jpg"},
           "reactions":[{"emoji":"👍","tsMs":1700000002000,"sender":{"id":3,"jid":null,"name":"Ana Silva","saved":true,"firstName":null}}],"kept":true},
          {"id":42,"waId":"W42","tsMs":1700000003000,"tsSource":3,"kind":16,"text":null,"caption":null,
           "details":{"type":"add","values":["491111@s.whatsapp.net","x"]},
           "named":[{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana"},null],
           "forwarded":0,"ack":0,"sendError":null,"editedTsMs":0,"expiresMs":0,"revoked":false,"starred":false,"hasThumbnail":false,
           "sender":{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true,"firstName":"Ana"},"quote":null,"media":null,"preview":null,"reactions":[]}]}
        """;

    [TestMethod]
    public void WarmUp_ReadsEveryPartOfItsSample()
    {
        Assert.IsTrue(EngineJson.WarmUp(), "a sample the reader can't read wouldn't warm it");
    }

    [TestMethod]
    public void ReadOpening_ReadsEveryField()
    {
        var opening = EngineJson.ReadOpening(Opening)!;

        Assert.AreEqual(new MessagePlace(1700000000000, 40), opening.Read);
        Assert.AreEqual(2, opening.Unread);
        Assert.AreEqual("Ana", opening.Members.Single().FirstName);
        Assert.IsTrue(opening.More);
        Assert.AreEqual("made-up draft", opening.Draft);
        var voice = opening.Messages[0];
        Assert.AreEqual(MessageKind.Voice, voice.Kind);
        Assert.IsTrue(voice.IsMine);
        Assert.IsTrue(voice.Starred);
        Assert.IsTrue(voice.Kept);
        Assert.IsFalse(opening.Messages[1].Kept, "a row without it");
        Assert.AreEqual(MessageAck.Delivered, voice.Ack);
        Assert.AreEqual("hi", voice.Quote!.Preview);
        Assert.AreEqual(40L, voice.Quote.MsgId);
        Assert.AreEqual(1700000000000L, voice.Quote.TsMs, "the quoted message's place, for a click on the quote");
        Assert.AreEqual(MediaState.Here, voice.Media!.State);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, voice.Media.Waveform);
        Assert.AreEqual(new SharpPreviewRow(MediaState.Here, 1200, 630, "41.preview.jpg"), voice.Preview);
        Assert.IsNull(opening.Messages[1].Preview, "a row without one");
        Assert.AreEqual("👍", voice.Reactions.Single().Emoji);
        var notice = opening.Messages[1];
        Assert.AreEqual(MessageKind.System, notice.Kind);
        Assert.AreEqual(TimeSource.LaterChange, notice.TsSource);
        Assert.AreEqual("add", notice.Details!.Value.GetProperty("type").GetString());
        Assert.AreEqual(3, notice.Named![0]!.Id);
        Assert.IsNull(notice.Named[1]);
        Assert.IsTrue(EngineJson.ReadOpening(Opening)!.Messages[0].SameAs(voice), "two reads of one row are the same");
    }

    [TestMethod]
    public void ReadMessageAnswers_ReadEveryField()
    {
        Assert.IsNull(EngineJson.ReadOpening(string.Empty), "no such chat");
        Assert.AreEqual(9, EngineJson.ReadOpening("""{"rev":1,"read":{"tsMs":0,"id":0},"unread":0,"members":[],"movedTo":9,"messages":[],"more":false}""")!.MovedTo);
        Assert.IsTrue(EngineJson.ReadOpening("""{"rev":1,"read":{"tsMs":0,"id":0},"unread":0,"markedUnread":true,"members":[],"movedTo":null,"messages":[],"more":false}""")!.MarkedUnread);
        Assert.IsFalse(EngineJson.ReadOpening("""{"rev":1,"read":{"tsMs":0,"id":0},"unread":0,"members":[],"movedTo":null,"messages":[],"more":false}""")!.MarkedUnread, "an older bridge");
        // C4 item 5: the mentions and numbers the core knows, by their digits.
        var mentioning = EngineJson.ReadOpening("""
            {"rev":1,"read":{"tsMs":0,"id":0},"unread":0,"members":[],"movedTo":null,"more":false,"messages":[{"id":1,"waId":"W1","tsMs":1,"tsSource":0,"kind":1,
             "text":"@491111 call +49 30 123456","caption":null,"details":{"mentions":["491111@s.whatsapp.net"]},"named":null,
             "mentioned":{"491111":{"person":{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true},"chat":5}},"numbers":{"4930123456":9},
             "forwarded":0,"ack":0,"sendError":null,"editedTsMs":0,"expiresMs":0,"revoked":false,"starred":false,"hasThumbnail":false,
             "sender":{"id":3,"jid":"491111@s.whatsapp.net","name":"Ana Silva","saved":true},"quote":null,"media":null,"preview":null,"reactions":[]}]}
            """)!.Messages[0];
        Assert.AreEqual(5, mentioning.Mentioned!["491111"].Chat);
        Assert.AreEqual("Ana Silva", mentioning.Mentioned["491111"].Person.Name);
        Assert.AreEqual(9, mentioning.Numbers!["4930123456"]);
        var changes = EngineJson.ReadMessageChanges("""{"rev":7,"messages":[],"gone":[4,5],"count":30,"people":[3],"movedTo":null}""");
        Assert.AreEqual(new MessageChanges(7, changes.Messages, changes.Gone, 30, changes.People, null), changes);
        CollectionAssert.AreEqual(new long[] { 4, 5 }, changes.Gone.ToArray());
        Assert.IsFalse(EngineJson.ReadMessagePage("""{"rev":2,"messages":[],"more":false}""").More);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, EngineJson.ReadThumbnail("""{"data":"AQID"}"""));
        Assert.IsNull(EngineJson.ReadThumbnail("""{"data":null}"""));
        Assert.IsTrue(EngineJson.ReadMarked("""{"marked":true}"""));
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
             {"type":"engineStatus","catchingUp":0,"phase":"ended","end":"loggedOut"},
             {"type":"engineStatus","catchingUp":0,"phase":"ended","end":"loggedOut","logoutCode":516,"onConnect":false,"deviceRemoved":true}]
            """);

        var events = EngineJson.ReadEvents(batch);

        Assert.HasCount(6, events);
        var linking = ((EngineEvent.StatusChanged)events[0]).Status;
        Assert.AreEqual(new EngineStatus(EnginePhase.Linking, 0, "made-up", 60000), linking);
        Assert.DoesNotContain("made-up", linking.ToString(), "the code never goes to a log");
        Assert.AreEqual(new EngineEvent.Revision(12), events[1]);
        Assert.AreEqual(240, ((EngineEvent.StatusChanged)events[2]).Status.CatchingUp);
        Assert.AreEqual(new EngineStatus(EnginePhase.Ended, End: EngineEnd.Banned, BannedForMs: 3000), ((EngineEvent.StatusChanged)events[3]).Status);
        Assert.AreEqual(EngineEnd.LoggedOut, ((EngineEvent.StatusChanged)events[4]).Status.End);
        Assert.IsNull(((EngineEvent.StatusChanged)events[4]).Status.Logout, "an older core gives no reason");
        // C3a test: the reason goes to the log as numbers only.
        var removed = ((EngineEvent.StatusChanged)events[5]).Status;
        Assert.AreEqual(new EngineLogout(516, false, true), removed.Logout);
        Assert.AreEqual("Ended (catching up 0, end LoggedOut, code 516, on connect False, device removed True)", removed.ToString());
    }

    [TestMethod]
    public void ReadEvents_MalformedBatch_GivesNothing()
    {
        Assert.IsEmpty(EngineJson.ReadEvents(Encoding.UTF8.GetBytes("[{\"type\":")));
        Assert.IsEmpty(EngineJson.ReadEvents(Encoding.UTF8.GetBytes("{\"type\":\"engineRev\",\"rev\":1}")));
    }
}
