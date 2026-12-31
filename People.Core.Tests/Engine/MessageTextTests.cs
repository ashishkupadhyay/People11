using System.Globalization;
using System.Text.Json;
using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>The words of an open chat's messages, with made-up people and messages (SEC-REL-03).</summary>
[TestClass]
public sealed class MessageTextTests
{
    private static readonly Dictionary<string, string> Strings = new()
    {
        [ChatRowText.UnknownPerson] = "Unknown",
        [ChatRowText.You] = "You",
        [ChatRowText.YouDeleted] = "You deleted this message",
        [ChatRowText.Deleted] = "This message was deleted",
        [ChatRowText.Yesterday] = "Yesterday",
        [ChatRowText.KindKey(MessageKind.Image)] = "Photo",
        [ChatRowText.KindKey(MessageKind.Document)] = "Document",
        // As in Resources.resw: the preview's words have a place for the length (C2 test found the card showing it).
        [ChatRowText.KindKey(MessageKind.Voice)] = "Voice message {0}",
        [MessageText.VoiceWord] = "Voice message",
        [ChatRowText.KindKey(MessageKind.Poll)] = "Poll",
        [ChatRowText.KindKey(MessageKind.Contacts)] = "Contact",
        [ChatRowText.KindKey(MessageKind.ViewOnce)] = "View once message",
        [ChatRowText.KindKey(MessageKind.Undecryptable)] = "Waiting for this message",
        [MessageText.Today] = "Today",
        [MessageText.UnreadOne] = "1 unread message",
        [MessageText.UnreadMany] = "{0} unread messages",
        [MessageText.Edited] = "edited",
        [MessageText.Forwarded] = "Forwarded",
        [MessageText.ForwardedMany] = "Forwarded many times",
        [MessageText.Starred] = "starred",
        [MessageText.Kept] = "kept in chat",
        [MessageText.ViewOnce] = "{0}, view once",
        [MessageText.Pages] = "{0} pages",
        [MessageText.OnePage] = "1 page",
        [ChatRowText.KindKey(MessageKind.Location)] = "Location",
        [MessageText.Options] = "{0} options",
        [MessageText.Reactions] = "reactions {0}",
        [MessageText.YouObject] = "you",
        [MessageText.NoticeOther] = "{0} changed the group",
        [MessageText.TimerOff] = "{0} turned off disappearing messages.",
        [MessageText.Days] = "{0} days",
        [MessageText.Hours] = "{0} hours",
        [MessageText.Hour] = "1 hour",
        [MessageText.Minutes] = "{0} minutes",
        [MessageText.Minute] = "1 minute",
        ["EngineNotice_add"] = "{0} added {1}",
        ["EngineNotice_joined"] = "{0} joined",
        ["EngineNotice_left"] = "{0} left",
        ["EngineNotice_remove"] = "{0} removed {1}",
        ["EngineNotice_subject"] = "{0} changed the group name to \u201C{1}\u201D",
        ["EngineNotice_ephemeral"] = "{0} updated the message timer. New messages will disappear from this chat {1} after they're sent, except when kept.",
        ["EngineNotice_default_timer"] = "{0} uses a default timer: {1}",
        ["EngineNotice_default_timer_you"] = "You use a default timer: {0}",
        ["EngineNotice_locked"] = "{0} let only admins edit",
        ["EngineNotice_not_announcement"] = "{0} let all members send",
        ["EngineNotice_icon"] = "{0} changed this group's icon",
        ["EngineNotice_joined_link"] = "{0} joined using this group's invite link",
        ["EngineNotice_joined_group_link"] = "{0} joined using a group link",
        ["EngineNotice_subject_from"] = "{0} changed the group name from \u201C{2}\u201D to \u201C{1}\u201D",
        ["EngineNotice_create_named"] = "{0} created group \u201C{1}\u201D",
        ["EngineNotice_pinned"] = "{0} pinned a message",
        ["EngineNotice_history_shared"] = "{0} shared recent messages with new members",
        ["EngineNotice_left_you"] = "You left the group.",
        ["EngineNotice_promote"] = "{0} made {1} an admin",
        ["EngineNotice_promote_you"] = "You're now an admin.",
        ["EngineNotice_invite_link"] = "{0} reset the group link to invite others to this group.",
        ["EngineNotice_add_mode_admins"] = "{0} changed this group's settings to allow only admins to add others to this group.",
        ["EngineNotice_member_link_mode"] = "{0} changed who can invite people to this group using a group link.",
        ["EngineNotice_member_share_group_history_mode"] = "{0} changed who can send message history to new members.",
        ["EngineNotice_add_mode_all"] = "{0} changed this group's settings to allow all members to add others to this group.",
        ["EngineNotice_approval_on"] = "{0} turned on admin approval to join this group.",
        ["EngineNotice_approval_off"] = "{0} turned off admin approval to join this group.",
        ["EngineMsgPhoneOnly"] = "Open WhatsApp on your phone to see this message",
        ["EngineNoticeSomeone"] = "Someone",
        ["EngineNoticeListAnd"] = "{0} and {1}",
        ["EngineUnknownPerson"] = "Unknown",
        ["EngineNotice_encrypted"] = "Messages are end-to-end encrypted.",
        ["EngineCallMissedVoice"] = "Missed voice call",
        ["EngineCallMissedGroupVideo"] = "Missed group video call",
        ["EngineCallVoice"] = "Voice call",
        ["EngineCallNoAnswer"] = "No answer",
        ["EngineCallVideo"] = "Video call",
        ["EngineCallAnsweredElsewhere"] = "Answered on another device",
        ["EngineCallRingingVoice"] = "Incoming voice call",
        ["EngineCallRingingVideo"] = "Incoming video call",
        ["EngineCallMissed"] = "Missed call",
        ["EngineCallMissedGroupVoice"] = "Missed group voice call",
        ["EngineCallMissedVideo"] = "Missed video call",
        ["EngineCallDeclinedElsewhere"] = "Declined on another device",
        ["MessageRowStatusSending"] = "sending",
        ["MessageRowStatusSent"] = "sent",
        ["MessageRowStatusDelivered"] = "delivered",
        ["MessageRowStatusRead"] = "read",
        ["MessageRowStatusNotSent"] = "not sent",
    };

    private static string Text(string key) => Strings[key];

    private static readonly PersonRow Ana = new(3, "491111@s.whatsapp.net", "Ana Silva", true, "Ana");
    private static readonly PersonRow Ben = new(6, "4922222@s.whatsapp.net", "Ben", false);
    private static readonly PersonRow Me = new(0, null, null, false);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static MessageRow Notice(PersonRow actor, string details, params PersonRow?[] named) =>
        Msg(1, 1000, kind: MessageKind.System) with { Text = null, Sender = actor, Details = Json(details), Named = named.Length == 0 ? null : named };

    /// <summary>UX-CHAT-77: shared history and a message the phone keeps from linked devices.</summary>
    /// <summary>A call's card: drawn as a card of its own (UX-CHAT-70).</summary>
    private static MessageCard CallCard(string glyph, string title, string detail, string icon = "", bool Missed = false) =>
        new(glyph, title, detail, icon, Missed, Call: true);

    /// <summary>
    /// The group settings in the phone's words (d15, from Ashish's phone): who may add others, admin
    /// approval, a new link, joining by a link, leaving, and being made an admin. These read "You changed
    /// the group settings", "You created this group" and "Ana made you an admin" before.
    /// </summary>
    [TestMethod]
    public void Notice_GroupSettingsInThePhonesWords()
    {
        Assert.AreEqual("You changed this group's settings to allow only admins to add others to this group.",
            MessageText.Notice(Notice(Me, """{"type":"member_add_mode","values":["admin_add"]}"""), Text));
        Assert.AreEqual("Ana Silva changed this group's settings to allow all members to add others to this group.",
            MessageText.Notice(Notice(Ana, """{"type":"member_add_mode","values":["all_member_add"]}"""), Text));
        Assert.AreEqual("You changed the group", MessageText.Notice(Notice(Me, """{"type":"member_add_mode","values":[]}"""), Text), "stored before d15: the fallback");
        Assert.AreEqual("You turned on admin approval to join this group.", MessageText.Notice(Notice(Me, """{"type":"membership_approval_mode","values":["on"]}"""), Text));
        Assert.AreEqual("~Ben turned off admin approval to join this group.", MessageText.Notice(Notice(Ben, """{"type":"membership_approval_mode","values":["off"]}"""), Text));
        Assert.AreEqual("You reset the group link to invite others to this group.", MessageText.Notice(Notice(Me, """{"type":"invite_link","values":[]}"""), Text));
        Assert.AreEqual("You joined using this group's invite link", MessageText.Notice(Notice(Me, """{"type":"joined_link","values":[]}"""), Text));
        // Worded by what changed: the library doesn't say which way (31 Dec).
        Assert.AreEqual("You changed who can invite people to this group using a group link.", MessageText.Notice(Notice(Me, """{"type":"member_link_mode","values":[]}"""), Text));
        Assert.AreEqual("Ana Silva changed who can invite people to this group using a group link.", MessageText.Notice(Notice(Ana, """{"type":"member_link_mode","values":[]}"""), Text));
        Assert.AreEqual("You changed who can send message history to new members.", MessageText.Notice(Notice(Me, """{"type":"member_share_group_history_mode","values":[]}"""), Text));
        Assert.AreEqual("~Ben changed who can send message history to new members.", MessageText.Notice(Notice(Ben, """{"type":"member_share_group_history_mode","values":[]}"""), Text));
        Assert.AreEqual("~Ben joined using a group link", MessageText.Notice(Notice(Ben, """{"type":"joined_link","values":[]}"""), Text));
        Assert.AreEqual("You left the group.", MessageText.Notice(Notice(Me, """{"type":"remove","values":["me"]}""", Me), Text));
        Assert.AreEqual("You left the group.", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_LEAVE","values":["me@lid"]}""", Me), Text));
        Assert.AreEqual("You're now an admin.", MessageText.Notice(Notice(Ana, """{"type":"promote","values":["me"]}""", Me), Text));
        Assert.AreEqual("Ana Silva made ~Ben an admin", MessageText.Notice(Notice(Ana, """{"type":"promote","values":["b"]}""", Ben), Text));
    }

    [TestMethod]
    public void NoticeAndBody_SharedHistoryAndPhoneOnly()
    {
        Assert.AreEqual("Ana Silva shared recent messages with new members", MessageText.Notice(Notice(Ana, """{"type":"history_shared","values":[],"count":12}"""), Text));
        var kept = Msg(2, 2000, kind: MessageKind.Unsupported) with { Text = null, Details = Json("""{"fields":[80]}""") };
        Assert.AreEqual("Open WhatsApp on your phone to see this message", MessageText.Body(kept, Text));
        var other = kept with { Details = Json("""{"fields":[99]}""") };
        Assert.AreNotEqual(MessageText.PhoneOnly, MessageText.Body(other, key => key), "another field: can't be shown");
    }

    [TestMethod]
    [DataRow(86400L, "24 hours")]
    [DataRow(604800L, "7 days")]
    [DataRow(7776000L, "90 days")]
    [DataRow(172800L, "2 days")]
    [DataRow(90000L, "25 hours")]
    [DataRow(3600L, "1 hour")]
    [DataRow(300L, "5 minutes")]
    [DataRow(30L, "1 minute")]
    public void TimerLength_AsThePhoneSaysIt(long seconds, string expected) =>
        Assert.AreEqual(expected, MessageText.TimerLength(seconds, Text));

    [TestMethod]
    public void Notice_TimerInAndroidsWordsForTheUserAndOthers()
    {
        // UX-CHAT-108, the same words in a group and a one-to-one chat; "Change timer" waits until People can change it.
        Assert.AreEqual("You updated the message timer. New messages will disappear from this chat 24 hours after they're sent, except when kept.",
            MessageText.Notice(Notice(Me, """{"type":"ephemeral","values":["86400"]}"""), Text));
        Assert.AreEqual("~Ben updated the message timer. New messages will disappear from this chat 90 days after they're sent, except when kept.",
            MessageText.Notice(Notice(Ben, """{"type":"ephemeral","values":["7776000"]}"""), Text));
        Assert.AreEqual("~Ben turned off disappearing messages.", MessageText.Notice(Notice(Ben, """{"type":"CHANGE_EPHEMERAL_SETTING","values":["0"]}"""), Text));
        Assert.IsTrue(NoticeTypes.IsTimer(Notice(Ben, """{"type":"ephemeral","values":["0"]}""")));
        Assert.IsTrue(NoticeTypes.IsTimer(Notice(Me, """{"type":"DISAPPEARING_MODE","values":["7776000","b@lid"]}""")));
        Assert.IsFalse(NoticeTypes.IsTimer(Notice(Ana, """{"type":"add","values":["b"]}""")));
    }

    [TestMethod]
    public void Notice_SaysWhoDidWhatToWhom()
    {
        Assert.AreEqual("Ana Silva added ~Ben", MessageText.Notice(Notice(Ana, """{"type":"add","values":["b@s.whatsapp.net"]}""", Ben), Text));
        Assert.AreEqual("You added Ana Silva and ~Ben", MessageText.Notice(Notice(Me, """{"type":"add","values":["a","b"]}""", Ana, Ben), Text));
        Assert.AreEqual("Ana Silva removed you", MessageText.Notice(Notice(Ana, """{"type":"remove","values":["me"]}""", Me), Text));
        Assert.AreEqual("~Ben joined", MessageText.Notice(Notice(Ben, """{"type":"add","values":["b"]}""", Ben), Text));
        Assert.AreEqual("~Ben left", MessageText.Notice(Notice(Ben, """{"type":"remove","values":["b"]}""", Ben), Text));
        Assert.AreEqual("Ana Silva changed the group name to \u201CTrip\u201D", MessageText.Notice(Notice(Ana, """{"type":"subject","values":["Trip"]}""", [null]), Text));
        Assert.AreEqual("Ana Silva updated the message timer. New messages will disappear from this chat 7 days after they're sent, except when kept.",
            MessageText.Notice(Notice(Ana, """{"type":"ephemeral","values":["604800"]}"""), Text));
        Assert.AreEqual("You turned off disappearing messages.", MessageText.Notice(Notice(Me, """{"type":"ephemeral","values":["0"]}"""), Text));
        // C5 retest 2: the history's default timer, its seconds and who set it; the history marks it the user's.
        Assert.AreEqual("~Ben uses a default timer: 90 days", MessageText.Notice(Notice(Me, """{"type":"DISAPPEARING_MODE","values":["7776000","b@lid"]}""", null, Ben), Text));
        Assert.AreEqual("You use a default timer: 90 days", MessageText.Notice(Notice(Me, """{"type":"DISAPPEARING_MODE","values":["7776000","m@lid"]}""", null, Me), Text));
        Assert.AreEqual("Someone uses a default timer: 90 days", MessageText.Notice(Notice(Me, """{"type":"DISAPPEARING_MODE","values":["7776000","x@lid"]}"""), Text));
        Assert.IsFalse(NoticeTypes.IsHidden(Notice(Me, """{"type":"DISAPPEARING_MODE","values":["7776000","b@lid"]}""")));
        Assert.AreEqual("Ana Silva changed the group", MessageText.Notice(Notice(Ana, """{"type":"something_new","values":[]}"""), Text));
        Assert.AreEqual("Ana Silva changed the group", MessageText.Notice(Notice(Ana, "null"), Text), "no details at all");
    }

    /// <summary>
    /// C4 retest: the history marks every group notice "from me", so they all read "You …". The core now
    /// names the participant; who joined, left or pinned is the first value; without either it is
    /// "Someone" (UX-CHAT-68). The name change and the creation read as on the phone.
    /// </summary>
    [TestMethod]
    public void Notice_FromTheHistory_NamesWhoDidIt()
    {
        Assert.AreEqual("~Ben joined using a group link", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_INVITE","values":["b@lid"]}""", Ben), Text), "stored before the fix, as the user's");
        Assert.AreEqual("You joined using this group's invite link", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_INVITE","values":["me@lid"]}""", Me), Text));
        Assert.AreEqual("~Ben left", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_LEAVE","values":["b@lid"]}""", Ben), Text));
        Assert.AreEqual("Ana Silva pinned a message", MessageText.Notice(Notice(Me, """{"type":"PINNED_MESSAGE_IN_CHAT","values":["a@lid"]}""", Ana), Text));
        Assert.AreEqual("Someone left", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_LEAVE","values":["x@lid"]}""", [null]), Text), "nobody known: never You");
        Assert.AreEqual("Someone added ~Ben", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_ADD","values":["b@lid"],"by":"unknown"}""", Ben), Text));
        Assert.AreEqual("Someone created group \u201CTrip\u201D", MessageText.Notice(Notice(Me, """{"type":"GROUP_CREATE","values":["Trip"],"by":"unknown"}""", [null]), Text));
        Assert.AreEqual("Ana Silva created group \u201CTrip\u201D", MessageText.Notice(Notice(Ana, """{"type":"GROUP_CREATE","values":["Trip"]}""", [null]), Text));
        Assert.AreEqual("Ana Silva changed the group name from \u201COld\u201D to \u201CNew\u201D", MessageText.Notice(Notice(Ana, """{"type":"GROUP_CHANGE_SUBJECT","values":["New","Old"]}""", [null, null]), Text));
        Assert.AreEqual("You added Ana Silva, ~Ben and Unknown", MessageText.Notice(Notice(Me, """{"type":"GROUP_PARTICIPANT_ADD","values":["a@lid","b@lid","c@lid"]}""", Ana, Ben, null), Text), "an ID is never shown");
    }

    /// <summary>C4 item 2: notices from the phone's history read as the live ones do, not "changed the group".</summary>
    [TestMethod]
    public void Notice_FromHistory_HasTheLiveWords()
    {
        Assert.AreEqual("Ana Silva added ~Ben", MessageText.Notice(Notice(Ana, """{"type":"GROUP_PARTICIPANT_ADD","values":["b"]}""", Ben), Text));
        Assert.AreEqual("~Ben left", MessageText.Notice(Notice(Ben, """{"type":"GROUP_PARTICIPANT_LEAVE","values":["b"]}""", Ben), Text));
        Assert.AreEqual("Ana Silva changed the group name to \u201CTrip\u201D", MessageText.Notice(Notice(Ana, """{"type":"GROUP_CHANGE_SUBJECT","values":["Trip"]}""", [null]), Text));
        Assert.AreEqual("Ana Silva let only admins edit", MessageText.Notice(Notice(Ana, """{"type":"GROUP_CHANGE_RESTRICT","values":["on"]}""", [null]), Text));
        Assert.AreEqual("Ana Silva let all members send", MessageText.Notice(Notice(Ana, """{"type":"GROUP_CHANGE_ANNOUNCE","values":["off"]}""", [null]), Text));
        Assert.AreEqual("Ana Silva updated the message timer. New messages will disappear from this chat 7 days after they're sent, except when kept.",
            MessageText.Notice(Notice(Ana, """{"type":"CHANGE_EPHEMERAL_SETTING","values":["604800"]}"""), Text));
        Assert.AreEqual("Ana Silva changed this group's icon", MessageText.Notice(Notice(Ana, """{"type":"GROUP_CHANGE_ICON","values":[]}"""), Text));
        Assert.AreEqual("~Ben joined using a group link", MessageText.Notice(Notice(Ben, """{"type":"GROUP_PARTICIPANT_INVITE","values":["b"]}""", Ben), Text));
        Assert.AreEqual("Messages are end-to-end encrypted.", MessageText.Notice(Notice(Ana, """{"type":"E2E_ENCRYPTED","values":[]}"""), Text));
    }

    /// <summary>C4 items 1 and 2: a missed call is a bubble; a history notice without words doesn't show.</summary>
    [TestMethod]
    public void HistoryCallsAndHiddenNotices()
    {
        var missed = Notice(Ana, """{"type":"CALL_MISSED_VOICE","values":[]}""");
        Assert.IsFalse(ConversationLayout.IsNotice(missed), "a call is a bubble");
        Assert.AreEqual(CallCard("", "Missed voice call", "", PeopleIcons.CardCallMissed, Missed: true), MessageText.Card(missed, Text));
        Assert.AreEqual("Missed group video call", MessageText.Card(Notice(Ana, """{"type":"CALL_MISSED_GROUP_VIDEO","values":[]}"""), Text).Title);
        Assert.AreEqual(CallCard("", "Voice call", "No answer", PeopleIcons.CardCallOutbound), MessageText.Card(Notice(Me, """{"type":"CALL_MISSED_VOICE","values":[]}"""), Text));

        Assert.IsTrue(NoticeTypes.IsHidden(Notice(Ana, """{"type":"E2E_IDENTITY_CHANGED","values":[]}""")), "no words for it: hidden");
        Assert.IsTrue(NoticeTypes.IsHidden(Notice(Ana, """{"type":"BIZ_PRIVACY_MODE_TO_BSP","values":[]}""")));
        Assert.IsFalse(NoticeTypes.IsHidden(Notice(Ana, """{"type":"something_new","values":[]}""")), "a live change keeps its fallback");
        Assert.IsFalse(NoticeTypes.IsHidden(missed));
        Assert.IsFalse(NoticeTypes.IsHidden(Msg(1, 1, text: "hello")));
    }

    /// <summary>C4 item 1: a call that rang here, answered on the phone, or replayed without its kind.</summary>
    [TestMethod]
    public void LiveCalls()
    {
        var answered = Notice(Ana, """{"type":"call_answered_video","values":[]}""");
        Assert.IsFalse(ConversationLayout.IsNotice(answered), "a call is a bubble");
        Assert.IsFalse(NoticeTypes.IsHidden(answered));
        Assert.AreEqual(CallCard("\uE714", "Video call", "Answered on another device"), MessageText.Card(answered, Text));
        Assert.AreEqual(CallCard("", "Missed call", "", PeopleIcons.CardCallMissed, Missed: true), MessageText.Card(Notice(Ana, """{"type":"call_missed","values":[]}"""), Text));
    }

    /// <summary>
    /// C4 retest: an icon for each case (IncomingCall, DeclineCall, Video, VideoChat, or a drawn one),
    /// red only when missed (UX-CHAT-70), and no length, also where one was stored (C5 retest, UX-CHAT-82).
    /// </summary>
    [TestMethod]
    public void Calls_HaveAnIconForEachCaseAndNoLength()
    {
        MessageCard Card(PersonRow who, string details) => MessageText.Card(Notice(who, details), Text);
        Assert.AreEqual(CallCard("\uE77E", "Voice call", "Answered on another device"), Card(Ana, """{"type":"call_answered_voice","values":[],"seconds":8}"""));
        Assert.AreEqual(CallCard("\uE77E", "Voice call", "Answered on another device"), Card(Ana, """{"type":"call_answered_voice","values":[]}"""));
        // C4 retest 3: while it rings, not yet missed, and not red.
        Assert.AreEqual(CallCard("\uE77E", "Incoming voice call", ""), Card(Ana, """{"type":"call_ringing_voice","values":[]}"""));
        Assert.AreEqual(CallCard("\uE714", "Incoming video call", "", ""), Card(Ana, """{"type":"call_ringing_video","values":[]}"""));
        Assert.AreEqual(CallCard("\uF405", "Voice call", "Declined on another device"), Card(Ana, """{"type":"call_declined_voice","values":[]}"""));
        Assert.AreEqual(CallCard("", "Missed video call", "", PeopleIcons.CardVideoMissed, Missed: true), Card(Ana, """{"type":"CALL_MISSED_VIDEO","values":[]}"""));
        Assert.AreEqual(CallCard("", "Missed group voice call", "", PeopleIcons.CardCallMissed, Missed: true), Card(Ana, """{"type":"CALL_MISSED_GROUP_VOICE","values":[]}"""));
        Assert.AreEqual(CallCard("", "Missed group video call", "", PeopleIcons.CardVideoMissed, Missed: true), Card(Ana, """{"type":"CALL_MISSED_GROUP_VIDEO","values":[]}"""));
        Assert.AreEqual(CallCard("\uE714", "Video call", "No answer"), Card(Me, """{"type":"CALL_MISSED_VIDEO","values":[],"seconds":10}"""));
    }

    [TestMethod]
    public void Body_TextCaptionDeleted()
    {
        Assert.AreEqual("hello", MessageText.Body(Msg(1, 1, text: "hello"), Text));
        Assert.AreEqual("You deleted this message", MessageText.Body(Msg(1, 1, sender: 0) with { Revoked = true }, Text));
        Assert.AreEqual("This message was deleted", MessageText.Body(Msg(1, 1) with { Revoked = true }, Text));
        Assert.AreEqual("sunset", MessageText.Body(Msg(1, 1, kind: MessageKind.Image) with { Text = null, Caption = "sunset" }, Text));
        Assert.AreEqual("Waiting for this message", MessageText.Body(Msg(1, 1, kind: MessageKind.Undecryptable), Text));
    }

    [TestMethod]
    public void Card_DocumentPollContactsViewOnce()
    {
        var document = Msg(1, 1, kind: MessageKind.Document) with
        {
            Details = Json("""{"pages":3}"""),
            Media = new MediaRow(MediaState.Remote, false, "application/pdf", "notes.pdf", 2048, null, null, null, null, null),
        };
        Assert.AreEqual(new MessageCard("\uE8A5", "notes.pdf", "3 pages · 2.0 kB · PDF"), MessageText.Card(document, Text));
        // C3a test: "1 pages".
        var onePage = document with { Details = Json("""{"pages":1}""") };
        StringAssert.StartsWith(MessageText.Card(onePage, Text).Detail, "1 page · ");

        var poll = Msg(1, 1, text: "Lunch?", kind: MessageKind.Poll) with { Details = Json("""{"options":["Pizza","Soup"],"choices":1}""") };
        Assert.AreEqual(new MessageCard("\uE9D2", "Lunch?", "2 options\nPizza\nSoup"), MessageText.Card(poll, Text));

        var contacts = Msg(1, 1, kind: MessageKind.Contacts) with { Details = Json("""[{"name":"Ana","vcard":"x"},{"name":"Ben","vcard":"y"}]""") };
        Assert.AreEqual("Ana, Ben", MessageText.Card(contacts, Text).Title);

        var viewOnce = Msg(1, 1, kind: MessageKind.ViewOnce) with { Details = Json("""{"kind":2}""") };
        Assert.AreEqual("Photo, view once", MessageText.Card(viewOnce, Text).Title);

        var voice = Msg(1, 1, kind: MessageKind.Voice) with { Media = new MediaRow(MediaState.Here, false, null, null, null, null, null, 75_000, null, null) };
        Assert.AreEqual(new MessageCard("\uE720", "Voice message", "1:15"), MessageText.Card(voice, Text));
    }

    [TestMethod]
    public void Card_PlaceShowsItsAddressAndOnlyAWebsitesHost()
    {
        var place = Msg(1, 1, kind: MessageKind.Location) with
        {
            Details = Json("""{"latitude":1.5,"longitude":2.5,"name":"Made-up Cafe","address":"1 Test Road","url":"https://example.test/menu?x=1"}"""),
        };
        Assert.AreEqual(new MessageCard("\uE707", "Made-up Cafe", "1 Test Road\nexample.test"), MessageText.Card(place, Text));

        var notWeb = place with { Details = Json("""{"name":"Made-up Cafe","url":"file:///C:/x"}""") };
        Assert.AreEqual(string.Empty, MessageText.Card(notWeb, Text).Detail, "only http and https (SEC-FILE-05)");

        var addressOnly = place with { Details = Json("""{"address":"1 Test Road"}""") };
        Assert.AreEqual(new MessageCard("\uE707", "1 Test Road", string.Empty), MessageText.Card(addressOnly, Text));
    }

    [TestMethod]
    [DataRow(0L, "0 B")]
    [DataRow(999L, "999 B")]
    [DataRow(1000L, "1.0 kB")]
    [DataRow(138_000L, "138 kB")]
    [DataRow(141_312L, "141 kB")]
    [DataRow(9_949L, "9.9 kB")]
    [DataRow(9_950L, "10 kB")]
    [DataRow(999_499L, "999 kB")]
    [DataRow(999_950L, "1.0 MB")]
    [DataRow(2_400_000L, "2.4 MB")]
    [DataRow(12_400_000L, "12 MB")]
    [DataRow(2_000_000_000L, "2.0 GB")]
    public void Size_CountsInThousandsAsThePhoneDoes(long bytes, string expected)
    {
        Assert.AreEqual(expected, MessageText.Size(bytes, CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void MemberLine_FirstNamesThenYou()
    {
        var cara = new PersonRow(7, "4933333@s.whatsapp.net", "Cara Lee", true);
        // The core gives the user last; the line keeps "You" last whatever the order.
        Assert.AreEqual("Ana, Cara, ~Ben, You", MessageText.MemberLine([Me, Ana, cara, Ben], Text));
        Assert.AreEqual("Ana", MessageText.MemberLine([Ana], Text), "a group the user left");
        Assert.AreEqual(string.Empty, MessageText.MemberLine([], Text));
    }

    [TestMethod]
    public void AccessibleName_ReadsItAllInOneGo()
    {
        var zone = TimeZoneInfo.Utc;
        var time = MessageText.Time(1000, zone);
        var mine = Msg(1, 1000, sender: 0, text: "hi") with { Ack = MessageAck.Read, EditedTsMs = 2000 };
        Assert.AreEqual($"You, hi, {time}, read, edited", MessageText.AccessibleName(mine, zone, Text));

        var theirs = Msg(2, 1000, text: "hello") with { Sender = Ana, Forwarded = 9, Reactions = [new ReactionRow("👍", 1, Ben), new ReactionRow("👍", 2, Me)] };
        Assert.AreEqual($"Ana Silva, Forwarded many times, hello, {time}, reactions 👍 2", MessageText.AccessibleName(theirs, zone, Text));

        var photo = Msg(3, 1000, kind: MessageKind.Image) with { Text = null, Caption = "sunset", Sender = Ben };
        Assert.AreEqual($"~Ben, Photo, sunset, {time}", MessageText.AccessibleName(photo, zone, Text));

        // A disappearing message someone kept (UX-CHAT-102).
        var kept = Msg(4, 1000, text: "stays") with { Sender = Ana, Starred = true, Kept = true };
        Assert.AreEqual($"Ana Silva, stays, {time}, starred, kept in chat", MessageText.AccessibleName(kept, zone, Text));
    }

    [TestMethod]
    public void Status_InWords()
    {
        var mine = Msg(1, 1, sender: 0);
        Assert.AreEqual("sending", MessageText.Status(mine with { Ack = MessageAck.Pending }, Text));
        Assert.AreEqual("delivered", MessageText.Status(mine with { Ack = MessageAck.Delivered }, Text));
        Assert.AreEqual("read", MessageText.Status(mine with { Ack = MessageAck.Played }, Text));
        Assert.AreEqual("not sent", MessageText.Status(mine with { SendError = 1 }, Text));
    }

    [TestMethod]
    public void Day_TodayYesterdayWeekdayDate()
    {
        var today = new DateOnly(2026, 12, 21);
        Assert.AreEqual("Today", MessageText.Day(today, today, Text));
        Assert.AreEqual("Yesterday", MessageText.Day(today.AddDays(-1), today, Text));
        Assert.AreEqual(today.AddDays(-3).ToString("dddd", CultureInfo.CurrentCulture), MessageText.Day(today.AddDays(-3), today, Text));
        Assert.AreEqual(new DateOnly(2025, 3, 1).ToString("D", CultureInfo.CurrentCulture), MessageText.Day(new DateOnly(2025, 3, 1), today, Text));
        Assert.AreEqual("3 unread messages", MessageText.UnreadLine(3, Text));
        Assert.AreEqual("1 unread message", MessageText.UnreadLine(1, Text));
    }

    [TestMethod]
    [DataRow("😀", 1)]
    [DataRow("😀😀😀", 3)]
    [DataRow("👍🏽", 1)]
    [DataRow("👨‍👩‍👧", 1)]
    [DataRow("🇮🇳", 1)]
    [DataRow("❤️", 1)]
    [DataRow("😀😀😀😀", 0)]
    [DataRow("hi 😀", 0)]
    [DataRow("123", 0)]
    [DataRow("", 0)]
    public void EmojiCount_OnlyShortEmojiTexts(string value, int expected)
    {
        Assert.AreEqual(expected, MessageText.EmojiCount(value));
    }

    [TestMethod]
    public void SenderName_FollowsTheNameRules()
    {
        Assert.AreEqual("Ana Silva", MessageText.SenderName(Ana, Text));
        Assert.AreEqual("~Ben", MessageText.SenderName(Ben, Text));
        Assert.AreEqual("You", MessageText.SenderName(Me, Text));
        Assert.AreEqual("Unknown", MessageText.SenderName(new PersonRow(9, "9@lid", null, false), Text));
    }
}
