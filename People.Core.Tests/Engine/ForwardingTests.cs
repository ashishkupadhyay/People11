using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Forwarding one message (plan-09 D5c, UX-CHAT-42): what can go, where, and the bar's words. Made-up data.</summary>
[TestClass]
public sealed class ForwardingTests
{
    private static readonly Dictionary<string, string> Strings = new()
    {
        ["EngineForwardedTo"] = "Forwarded to {0}",
        ["EngineForwardedToChats"] = "Forwarded to {0} chats",
    };

    private static string Text(string key) => Strings[key];

    private static MessageRow Photo(MediaState state = MediaState.Remote) =>
        FakeEngine.Msg(1, 1_000) with { Kind = MessageKind.Image, Text = null, Media = new MediaRow(state, false, "image/jpeg", null, 1234, 4, 3, null, null, null) };

    [TestMethod]
    public void CanForward_TextsAndFilesTheCoreSends()
    {
        Assert.IsTrue(Forwarding.CanForward(FakeEngine.Msg(1, 1_000, text: "made up")));
        Assert.IsTrue(Forwarding.CanForward(Photo()));
        Assert.IsTrue(Forwarding.CanForward(Photo(MediaState.Here)));
        Assert.IsTrue(Forwarding.CanForward(FakeEngine.Msg(1, 1_000, sender: 0) with { Ack = MessageAck.Read }), "the user's own once it went");
    }

    [TestMethod]
    public void Gone_NamesWhatCouldntBeDownloadedToGoAgain()
    {
        Assert.AreEqual("EngineForwardGonePhoto", Forwarding.Gone(MessageKind.Image));
        Assert.AreEqual("EngineForwardGoneVideo", Forwarding.Gone(MessageKind.Video));
        Assert.AreEqual("EngineForwardGoneVideo", Forwarding.Gone(MessageKind.Gif));
        Assert.AreEqual("EngineForwardGoneFile", Forwarding.Gone(MessageKind.Document));
        Assert.AreEqual("EngineForwardGoneFile", Forwarding.Gone(MessageKind.Voice));
    }

    [TestMethod]
    public void CanForward_NotWhatThePhoneKeepsBack()
    {
        var text = FakeEngine.Msg(1, 1_000, text: "made up");
        Assert.IsFalse(Forwarding.CanForward(text with { Revoked = true }), "deleted");
        Assert.IsFalse(Forwarding.CanForward(text with { Kind = MessageKind.ViewOnce }), "view-once");
        Assert.IsFalse(Forwarding.CanForward(text with { Kind = MessageKind.System }), "a notice");
        Assert.IsFalse(Forwarding.CanForward(text with { Kind = MessageKind.Undecryptable }), "waiting for its copy");
        Assert.IsFalse(Forwarding.CanForward(text with { Kind = MessageKind.Sticker }), "not sent by this core yet");
        Assert.IsFalse(Forwarding.CanForward(text with { Text = " " }), "no words");
        Assert.IsFalse(Forwarding.CanForward(FakeEngine.Msg(1, 1_000, sender: 0) with { Ack = MessageAck.Pending }), "the user's own, not sent yet");
        Assert.IsFalse(Forwarding.CanForward(FakeEngine.Msg(1, 1_000, sender: 0) with { SendError = -1 }), "not sent");
        Assert.IsFalse(Forwarding.CanForward(Photo(MediaState.Expired)), "gone from the server");
        Assert.IsFalse(Forwarding.CanForward(Photo() with { Media = null }), "no file");
    }

    [TestMethod]
    [DataRow(0L, 5)]
    [DataRow(4L, 5)]
    [DataRow(5L, 1)]
    [DataRow(9L, 1)]
    public void MostChatsFor_OneForAMessageForwardedManyTimes(long forwarded, int most) =>
        Assert.AreEqual(most, Forwarding.MostChatsFor(FakeEngine.Msg(1, 1_000) with { Forwarded = forwarded }));

    [TestMethod]
    public void IsTarget_OnlyChatsTheUserCanWriteIn()
    {
        var chat = FakeEngine.Chat(1, 1_000);
        Assert.IsTrue(Forwarding.IsTarget(chat));
        Assert.IsFalse(Forwarding.IsTarget(chat with { Writing = ChatWriting.AdminsOnly }));
        Assert.IsFalse(Forwarding.IsTarget(chat with { Writing = ChatWriting.NotMember }));
        Assert.IsFalse(Forwarding.IsTarget(chat with { Kind = ChatKind.Broadcast }));
    }

    [TestMethod]
    public void Matches_ANameOrTheDigitsOfANumber()
    {
        var ana = FakeEngine.Chat(1, 1_000) with { Person = new PersonRow(3, "491111@s.whatsapp.net", "Ana Silva", true) };
        Assert.IsTrue(Forwarding.Matches(ana, "Ana Silva", ""));
        Assert.IsTrue(Forwarding.Matches(ana, "Ana Silva", "silva"));
        Assert.IsTrue(Forwarding.Matches(ana, "Ana Silva", "+49 111"));
        Assert.IsFalse(Forwarding.Matches(ana, "Ana Silva", "Ben"));
        Assert.IsFalse(Forwarding.Matches(ana, "Ana Silva", "11"), "too few digits");
        var hidden = ana with { Person = ana.Person! with { Jid = "123456@lid" } };
        Assert.IsFalse(Forwarding.Matches(hidden, "Ana Silva", "123"), "a hidden number never matches");
    }

    [TestMethod]
    public void Notice_SaysWhereItWentButNotForTheOpenChatAlone()
    {
        Assert.AreEqual("Forwarded to Ana", Forwarding.Notice([(2, "Ana")], openChat: 1, Text));
        Assert.IsNull(Forwarding.Notice([(1, "Ben")], openChat: 1, Text), "the bubble shows it");
        Assert.AreEqual("Forwarded to 3 chats", Forwarding.Notice([(1, "Ben"), (2, "Ana"), (3, "Cy")], openChat: 1, Text));
        Assert.IsNull(Forwarding.Notice([], openChat: 1, Text));
    }

    [TestMethod]
    public void ReadForwarded_EachChatInOrder()
    {
        var sent = EngineJson.ReadForwarded("""{"sent":[{"chat":2,"id":90},{"chat":3,"refused":"cant_write"},{"chat":4,"refused":"no_chat"}]}""");
        CollectionAssert.AreEqual(new[] { new ForwardedTo(2, 90, false), new ForwardedTo(3, 0, true), new ForwardedTo(4, 0, true) }, sent.ToArray());
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadForwarded("""{"sent":[{"chat":2}]}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadForwarded("""{"sent":[{"chat":2,"refused":"other"}]}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadForwarded("""{}"""));
    }
}

/// <summary>"Add to group" (plan-09 D6): when it shows and the bar's words. Made-up data.</summary>
[TestClass]
public sealed class GroupAddingTests
{
    private static string Text(string key) => key switch
    {
        "EngineAddedToGroup" => "Added {0} to the group.",
        "EngineAddPrivacy" => "Couldn't add {0}. Their privacy settings don't allow it.",
        "EngineAddFull" => "Couldn't add {0}. This group is full.",
        _ => key + " {0}",
    };

    [TestMethod]
    public void Offered_OnlyToAnAdminForSomeoneNotInTheGroup()
    {
        const string ana = "491111@s.whatsapp.net";
        Assert.IsTrue(GroupAdding.Offered(admin: true, inGroup: true, ana, member: false));
        Assert.IsFalse(GroupAdding.Offered(admin: false, inGroup: true, ana, member: false), "not an admin");
        Assert.IsFalse(GroupAdding.Offered(admin: true, inGroup: false, ana, member: false), "left the group");
        Assert.IsFalse(GroupAdding.Offered(admin: true, inGroup: true, ana, member: true), "a member");
        Assert.IsFalse(GroupAdding.Offered(admin: true, inGroup: true, ana, member: null), "not known yet");
        Assert.IsFalse(GroupAdding.Offered(admin: true, inGroup: true, null, member: false), "no number on WhatsApp");
    }

    [TestMethod]
    public void Notice_SaysWhatWhatsAppAnswered()
    {
        Assert.AreEqual(("Added Ana to the group.", false), GroupAdding.Notice(MemberAdded.Done, "Ana", Text));
        Assert.AreEqual(("Couldn't add Ana. Their privacy settings don't allow it.", true), GroupAdding.Notice(MemberAdded.Privacy, "Ana", Text));
        Assert.AreEqual(("Couldn't add Ana. This group is full.", true), GroupAdding.Notice(MemberAdded.Full, "Ana", Text));
        Assert.IsTrue(GroupAdding.Notice(MemberAdded.Offline, "Ana", Text).IsError);
    }

    [TestMethod]
    public void ReadAdded_AndReadMember()
    {
        Assert.AreEqual(MemberAdded.Privacy, EngineJson.ReadAdded("""{"added":"privacy"}"""));
        Assert.AreEqual(MemberAdded.NotAdmin, EngineJson.ReadAdded("""{"added":"notAdmin"}"""));
        Assert.ThrowsExactly<EngineException>(() => EngineJson.ReadAdded("""{"added":"other"}"""));
        Assert.IsTrue(EngineJson.ReadMember("""{"member":true}"""));
    }
}
