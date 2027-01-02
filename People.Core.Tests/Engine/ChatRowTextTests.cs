using System.Collections.ObjectModel;
using System.Globalization;
using People.Core.Engine;
using People.Core.Helpers;

namespace People.Core.Tests.Engine;

/// <summary>The words of a row of the new chat list, with made-up people (SEC-REL-03).</summary>
[TestClass]
public sealed class ChatRowTextTests
{
    private static readonly Dictionary<string, string> Strings = new()
    {
        [ChatRowText.UnknownPerson] = "Unknown",
        [ChatRowText.UnnamedGroup] = "Group",
        [ChatRowText.You] = "You",
        [ChatRowText.SenderFormat] = "{0}: {1}",
        [ChatRowText.YouDeleted] = "You deleted this message",
        [ChatRowText.Deleted] = "This message was deleted",
        [ChatRowText.VoiceFormat] = "Voice message {0}",
        [ChatRowText.Yesterday] = "Yesterday",
        [ChatRowText.SelfTitle] = "Personal notes",
        [ChatRowText.SelfNameFormat] = "{0} (You)",
        [ChatRowText.BusinessAccount] = "Business Account",
        [ChatRowText.YouReacted] = "You reacted {0} to \"{1}\"",
        [ChatRowText.Reacted] = "{0} reacted {1} to \"{2}\"",
        [ChatRowText.SomeoneReacted] = "Reacted {0} to \"{1}\"",
        [KnownAccounts.WhatsApp] = "WhatsApp",
        [KnownAccounts.MetaAi] = "Meta AI",
        [ChatRowText.KindKey(MessageKind.Image)] = "Photo",
        [ChatRowText.KindKey(MessageKind.Document)] = "Document",
        [ChatRowText.KindKey(MessageKind.Video)] = "Video",
        [ChatRowText.AlbumPhotoOne] = "1 photo",
        [ChatRowText.AlbumPhotoMany] = "{0} photos",
        [ChatRowText.AlbumVideoOne] = "1 video",
        [ChatRowText.AlbumVideoMany] = "{0} videos",
        [ChatRowText.AlbumBoth] = "{0}, {1}",
        [ChatRowText.KindKey(MessageKind.Undecryptable)] = "Waiting for this message",
        [ChatRowText.KindKey(MessageKind.System)] = "Message",
        ["EngineCallMissedVoice"] = "Missed voice call",
        ["EngineCallMissedVideo"] = "Missed video call",
        ["EngineCallVoice"] = "Voice call",
        ["EngineCallVideo"] = "Video call",
        ["EngineCallNoAnswer"] = "No answer",
        ["EngineCallAnsweredElsewhere"] = "Answered on another device",
        ["EngineCallRingingVoice"] = "Incoming voice call",
        ["EngineCallRingingVideo"] = "Incoming video call",
        ["EngineNotice_pinned"] = "{0} pinned a message",
    };

    private static string Text(string key) => Strings[key];

    private static readonly PersonRow Me = new(0, null, null, false);
    private static readonly PersonRow Ana = new(3, "491111@s.whatsapp.net", "Ana Silva", true);
    private static readonly PersonRow Unsaved = new(4, "4915123456789@s.whatsapp.net", null, false);
    private static readonly PersonRow Ben = new(6, "4922222@s.whatsapp.net", "Ben", false);

    private static ChatRow Row(ChatKind kind = ChatKind.Person, PersonRow? person = null, string? title = null, PreviewRow? preview = null) =>
        new(1, kind, ChatFolder.Chats, 0, 1, kind == ChatKind.Person ? null : "1203630@g.us", title, null, 0, false, 0, 0, false,
            kind == ChatKind.Person ? person ?? Ana : null, preview);

    private static PreviewRow Message(MessageKind kind, PersonRow sender, string? text = null, string? file = null, long? ms = null, bool revoked = false) =>
        new(9, kind, text, file, ms, revoked, MessageAck.Server, null, sender);

    [TestMethod]
    public void TheChatWithOneself_IsPersonalNotes_WithTheOwnNameAndYouBelow()
    {
        var self = Row(person: Me with { Name = "Sam Lee" });
        Assert.AreEqual("Personal notes", ChatRowText.Title(self, Text));
        Assert.AreEqual("Sam Lee (You)", ChatRowText.SelfLine(self, Text));
        Assert.AreEqual("Sam Lee", ChatRowText.OwnName(self), "for the initials");
        Assert.AreEqual("You", ChatRowText.SelfLine(Row(person: Me), Text), "no name known: just You");
        Assert.AreEqual("Sam (You)", ChatRowText.SelfLine(Row(person: Me with { Name = " Sam " }), Text), "the name the user chose, without the ~");
        Assert.IsNull(ChatRowText.SelfLine(Row(), Text), "only the chat with oneself has the line");
        Assert.IsNull(ChatRowText.OwnName(Row()));
    }

    [TestMethod]
    public void AVerifiedBusiness_IsTitledByItsVerifiedName_AndAnUnverifiedOneByItsNumber()
    {
        // UX-CHAT-61, Meta's order: a saved name, then the verified business name, then the number.
        var shop = new PersonRow(8, "4933333@s.whatsapp.net", "Pizza Place", false, Verified: true);
        Assert.AreEqual("Pizza Place", ChatRowText.Title(Row(person: shop), Text));
        Assert.IsTrue(ChatRowText.IsVerifiedBusiness(Row(person: shop)), "the blue badge");
        Assert.AreEqual("Business Account", ChatRowText.BusinessLine(Row(person: shop), Text));
        Assert.IsNull(ChatRowText.ChosenNameLine(Row(person: shop)), "no \"~name\" under it");
        Assert.AreEqual("Pizza Place", ChatRowText.PersonName(shop), "as a group sender: no \"~\" either");

        var unverified = shop with { Verified = false };
        Assert.AreEqual(PhoneNumberHelper.FormatPhoneNumber("4933333"), ChatRowText.Title(Row(person: unverified), Text));
        Assert.IsFalse(ChatRowText.IsVerifiedBusiness(Row(person: unverified)));
        Assert.IsNull(ChatRowText.BusinessLine(Row(person: unverified), Text));
        Assert.AreEqual("~Pizza Place", ChatRowText.ChosenNameLine(Row(person: unverified)));

        var saved = shop with { Name = "Pizza From Contacts", Saved = true };
        Assert.AreEqual("Pizza From Contacts", ChatRowText.Title(Row(person: saved), Text), "a saved name still wins");
        Assert.IsTrue(ChatRowText.IsVerifiedBusiness(Row(person: saved)), "and keeps the badge");
        Assert.IsFalse(ChatRowText.IsVerifiedBusiness(Row(ChatKind.Group, person: shop, title: "Book club")), "a group is no business");
    }

    [TestMethod]
    public void Title_FollowsTheNameRules()
    {
        Assert.AreEqual("Ana Silva", ChatRowText.Title(Row(), Text));
        Assert.AreEqual(PhoneNumberHelper.FormatPhoneNumber("4915123456789"), ChatRowText.Title(Row(person: Unsaved), Text));
        Assert.AreEqual("Unknown", ChatRowText.Title(Row(person: new PersonRow(5, "71111@lid", null, false)), Text));
        // C3b retest 3: someone not in the contacts is titled by number, as on the phone, with "~name" under it.
        Assert.AreEqual(PhoneNumberHelper.FormatPhoneNumber("4922222"), ChatRowText.Title(Row(person: Ben), Text), "a name Ben chose, not saved");
        Assert.AreEqual("~Ben", ChatRowText.ChosenNameLine(Row(person: Ben)));
        var benByLid = Ben with { Jid = "76666@lid" };
        Assert.AreEqual("~Ben", ChatRowText.Title(Row(person: benByLid), Text), "no number known: the name they chose");
        Assert.IsNull(ChatRowText.ChosenNameLine(Row(person: benByLid)), "not twice");
        Assert.IsNull(ChatRowText.ChosenNameLine(Row()), "a saved name");
        Assert.IsNull(ChatRowText.ChosenNameLine(Row(person: Unsaved)), "no name chosen");
        Assert.IsNull(ChatRowText.ChosenNameLine(Row(ChatKind.Group, person: Ben, title: "Book club")));
        // C3b retest 3: a hidden number is no chosen name, so no "~", and only when no number is known.
        var hidden = new PersonRow(7, "72222@lid", null, false, HiddenNumber: "+49 ••••22");
        Assert.AreEqual("+49 ••••22", ChatRowText.Title(Row(person: hidden), Text));
        Assert.AreEqual("+49 ••••22", ChatRowText.PersonName(hidden));
        Assert.AreEqual(ChatRowText.PersonName(Unsaved), ChatRowText.PersonName(Unsaved with { HiddenNumber = "+49 ••••89" }), "the real number first");
        Assert.AreEqual("Book club", ChatRowText.Title(Row(ChatKind.Group, title: "Book club"), Text));
        Assert.AreEqual("Group", ChatRowText.Title(Row(ChatKind.Group, title: " "), Text));
    }

    [TestMethod]
    public void PreviewLine_SaysWhoAndWhat()
    {
        Assert.AreEqual("hello there", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Text, Ana, "hello\nthere")), Text));
        Assert.AreEqual("You: hi", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Text, Me, "hi")), Text));
        Assert.AreEqual("Ana: Photo", ChatRowText.PreviewLine(Row(ChatKind.Group, title: "G", preview: Message(MessageKind.Image, Ana)), Text));
        Assert.AreEqual("~Ben: hi", ChatRowText.PreviewLine(Row(ChatKind.Group, title: "G", preview: Message(MessageKind.Text, Ben, "hi")), Text));
        Assert.AreEqual("Ana: sunset", ChatRowText.PreviewLine(Row(ChatKind.Group, title: "G", preview: Message(MessageKind.Image, Ana, "sunset")), Text));
        Assert.AreEqual("Voice message 0:12", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Voice, Ana, ms: 12_400)), Text));
        Assert.AreEqual("You: Voice message 1:02:03", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Voice, Me, ms: 3_723_000)), Text));
        Assert.AreEqual("notes.pdf", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Document, Ana, file: "notes.pdf")), Text));
        Assert.AreEqual("Waiting for this message", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Undecryptable, Ana)), Text));
        Assert.AreEqual(string.Empty, ChatRowText.PreviewLine(Row(), Text));
    }

    [TestMethod]
    public void PreviewLine_GroupSender_SavedByFirstName()
    {
        var group = (PersonRow sender) => ChatRowText.PreviewLine(Row(ChatKind.Group, title: "G", preview: Message(MessageKind.Text, sender, "hi")), Text);
        Assert.AreEqual("Ana: hi", group(Ana with { FirstName = "Ana" }));
        Assert.AreEqual("~Ben: hi", group(Ben with { FirstName = "Benny" }), "a first name counts only for a saved contact");
        Assert.AreEqual("Ana: hi", group(Ana with { Name = "Ana Lopez", FirstName = null }), "without a first name, the first word (C2 test)");
        Assert.AreEqual("Ana Maria: hi", group(Ana with { Name = "Ana Maria Lopez", FirstName = "Ana Maria" }), "the phone's first name wins");
        Assert.AreEqual("Ana: hi", group(Ana with { Name = "Ana Lopez", FirstName = "Ana Lopez" }), "a first name that is the whole name is no first name");
        Assert.AreEqual("hi", ChatRowText.PreviewLine(Row(person: Ana, preview: Message(MessageKind.Text, Ana with { FirstName = "Ana" }, "hi")), Text),
            "a chat of two shows no sender");
    }

    [TestMethod]
    public void Preview_Deleted_IsMarked()
    {
        Assert.AreEqual(("You", "You deleted this message", true), ChatRowText.Preview(Row(preview: Message(MessageKind.Image, Me, revoked: true)), Text));
        Assert.AreEqual((string.Empty, "This message was deleted", true), ChatRowText.Preview(Row(preview: Message(MessageKind.Text, Ana, "x", revoked: true)), Text));
    }

    [TestMethod]
    public void Time_TodayYesterdayWeekdayDate()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var now = new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.FromHours(5.5));
            long At(DateTimeOffset t) => t.ToUnixTimeMilliseconds();
            Assert.AreEqual("09:05", ChatRowText.Time(At(now.Date.AddHours(9).AddMinutes(5).ToDateTimeOffset(now)), now, Text));
            Assert.AreEqual("Yesterday", ChatRowText.Time(At(now.AddDays(-1)), now, Text));
            Assert.AreEqual("Thursday", ChatRowText.Time(At(now.AddDays(-4)), now, Text));
            Assert.AreEqual("12/01/2026", ChatRowText.Time(At(now.AddDays(-20)), now, Text));
            Assert.AreEqual(string.Empty, ChatRowText.Time(0, now, Text));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [TestMethod]
    public void KeyedListSync_ChangesInPlaceAndKeepsItems()
    {
        var list = new ObservableCollection<Item>([new(1, "a"), new(2, "b"), new(3, "c")]);
        var two = list[1];
        var resets = 0;
        list.CollectionChanged += (_, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };

        var changed = KeyedListSync.Apply(list, [(4, "d"), (2, "B"), (1, "a")], i => i.Id, r => r.Item1,
            r => new Item(r.Item1, r.Item2), (i, r) => i.Text = r.Item2);

        Assert.IsTrue(changed);
        CollectionAssert.AreEqual(new long[] { 4, 2, 1 }, list.Select(i => i.Id).ToArray());
        Assert.AreSame(two, list[1], "the item stays, its row changes");
        Assert.AreEqual("B", two.Text);
        Assert.AreEqual(0, resets);
        Assert.IsFalse(KeyedListSync.Apply(list, [(4, "d"), (2, "B"), (1, "a")], i => i.Id, r => r.Item1,
            r => new Item(r.Item1, r.Item2), (i, r) => i.Text = r.Item2));
    }

    /// <summary>C3c retest: in a group, "~name" has the number at the right of its line, as on the phone; a number never shows twice.</summary>
    [TestMethod]
    public void SideNumber_IsBesideAChosenNameOnly()
    {
        var chosen = new PersonRow(3, "4944444@s.whatsapp.net", "Mo", false);
        Assert.AreEqual(PhoneNumberHelper.FormatPhoneNumber("4944444"), ChatRowText.SideNumber(chosen));
        Assert.AreEqual("+49 ••••44", ChatRowText.SideNumber(new PersonRow(4, "74444@lid", "Mo", false, HiddenNumber: "+49 ••••44")), "the hidden number is all there is");
        Assert.IsNull(ChatRowText.SideNumber(new PersonRow(4, "74444@lid", "Mo", false)), "no number known");
        Assert.IsNull(ChatRowText.SideNumber(chosen with { Name = null }), "the line is the number already");
        Assert.IsNull(ChatRowText.SideNumber(chosen with { Saved = true }));
        Assert.IsNull(ChatRowText.SideNumber(chosen with { Verified = true }));
        Assert.IsNull(ChatRowText.SideNumber(new PersonRow(0, "490000@s.whatsapp.net", "Me", false)), "the user");
    }

    /// <summary>C3c retest: WhatsApp's own accounts by their exact address only; a chosen name never makes one.</summary>
    [TestMethod]
    public void Title_NamesWhatsAppsOwnAccountsByAddressOnly()
    {
        Assert.AreEqual("WhatsApp", ChatRowText.Title(Row(person: new PersonRow(9, "0@s.whatsapp.net", null, false)), Text));
        var ai = new PersonRow(10, "13135550002@s.whatsapp.net", "Meta AI", false);
        Assert.AreEqual("Meta AI", ChatRowText.Title(Row(person: ai), Text));
        Assert.IsNull(ChatRowText.ChosenNameLine(Row(person: ai)), "no \"~name\" under it");

        var pretender = new PersonRow(11, "4955555@s.whatsapp.net", "WhatsApp", false);
        Assert.AreEqual(PhoneNumberHelper.FormatPhoneNumber("4955555"), ChatRowText.Title(Row(person: pretender), Text));
        Assert.AreEqual("~WhatsApp", ChatRowText.ChosenNameLine(Row(person: pretender)), "shown as a name they chose");
        Assert.IsFalse(ChatRowText.IsVerifiedBusiness(Row(person: pretender)));
        Assert.AreEqual(PhoneNumberHelper.FormatPhoneNumber("13135550003"),
            ChatRowText.Title(Row(person: new PersonRow(12, "13135550003@s.whatsapp.net", null, false)), Text), "another bot keeps its number");
        Assert.AreEqual("Saved Name", ChatRowText.Title(Row(person: new PersonRow(9, "0@s.whatsapp.net", "Saved Name", true)), Text), "a saved name still wins");
    }

    [TestMethod]
    public void Preview_ShowsTextWithoutFormattingMarks()
    {
        var preview = new PreviewRow(1, MessageKind.Text, "*Sale:* _today_ only", null, null, false, MessageAck.Read, null, new PersonRow(3, "4944444@s.whatsapp.net", "Mo", true));
        Assert.AreEqual("Sale: today only", ChatRowText.Preview(Row(preview: preview), Text).Body);
    }

    /// <summary>
    /// C5 retest: a chat without messages has a notice the phone shows as a line as its line, with the
    /// notice's own date; the row keeps its place. A chat without a line has no date either.
    /// </summary>
    [TestMethod]
    public void Preview_ANoticeIsTheLineOfAChatWithoutMessages()
    {
        string Words(string key) => key switch
        {
            "EngineNotice_username_created" => "{0} created the username @{1}",
            _ => Strings.TryGetValue(key, out var value) ? value : key,
        };
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        using var details = System.Text.Json.JsonDocument.Parse("""{"type":"CHANGE_USERNAME","values":["","newname","1","Cleo"]}""");
        var at = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var notice = new PreviewRow(9, MessageKind.System, "CHANGE_USERNAME", null, null, false, MessageAck.Server, null, Me,
            Notice: new PreviewNotice(at, details.RootElement.Clone()));
        var row = Row(preview: notice) with { LastTsMs = now.AddDays(-400).ToUnixTimeMilliseconds() };
        Assert.AreEqual((string.Empty, "Cleo created the username @newname", false), ChatRowText.Preview(row, Words));
        Assert.AreEqual(ChatRowText.Time(at, now, Words), ChatRowText.RowTime(row, now, Words), "the notice's date, not the row's place");
        Assert.AreEqual(string.Empty, ChatRowText.PreviewIcon(row, Words));
        Assert.AreEqual(string.Empty, ChatRowText.RowTime(Row() with { LastTsMs = at }, now, Words), "no line, no date");
        Assert.AreEqual(ChatRowText.Time(1, now, Words), ChatRowText.RowTime(Row(preview: Message(MessageKind.Text, Ana, "hi")), now, Words));
    }
    /// <summary>C5 retest: a mention in the list line reads as the name, not the digits.</summary>
    [TestMethod]
    public void Preview_AMentionReadsAsTheName()
    {
        var mentions = new Dictionary<string, string?> { ["491111"] = "Ana", ["490000"] = "Me Myself", ["493333"] = null };
        var preview = Message(MessageKind.Text, Ben, "hi @491111 and @490000, @493333 and @4911112") with { Mentions = mentions };
        Assert.AreEqual("hi @Ana and @Me Myself, @493333 and @4911112", ChatRowText.Preview(Row(ChatKind.Group, preview: preview), Text).Body);
        Assert.AreEqual("a$1 @Ana", ChatRowText.Named("a$1 @491111", mentions), "the words stay as they are");
    }
    /// <summary>C5 retest: an album is counted as WhatsApp Web has it; a caption or a single item keeps its line.</summary>
    [TestMethod]
    public void Preview_AnAlbumIsCounted()
    {
        string Line(int photos, int videos, MessageKind kind = MessageKind.Video, string? caption = null) =>
            ChatRowText.Preview(Row(preview: Message(kind, Ana, caption) with { Album = new PreviewAlbum(photos, videos) }), Text).Body;
        Assert.AreEqual("1 photo, 1 video", Line(1, 1));
        Assert.AreEqual("3 photos", Line(3, 0, MessageKind.Image));
        Assert.AreEqual("2 videos", Line(0, 2));
        Assert.AreEqual("2 photos, 3 videos", Line(2, 3));
        Assert.AreEqual("Video", Line(0, 1), "one item is a video");
        Assert.AreEqual("look", Line(1, 1, caption: "look"), "the caption says more");
        var mixed = Row(preview: Message(MessageKind.Video, Ana) with { Album = new PreviewAlbum(1, 1) });
        Assert.AreEqual(PeopleIcons.Photo, ChatRowText.PreviewIcon(mixed, Text), "an album with photos has the photo's icon");
    }

    /// <summary>The same count in the list, the album's bubble and the pinned bar (joined-build test: "2 photos").</summary>
    [TestMethod]
    public void AlbumCount_CountsPhotosAndVideos()
    {
        Assert.AreEqual("2 photos", ChatRowText.AlbumCount(2, 0, Text));
        Assert.AreEqual("1 photo, 1 video", ChatRowText.AlbumCount(1, 1, Text));
        Assert.AreEqual("3 videos", ChatRowText.AlbumCount(0, 3, Text));
        Assert.AreEqual(string.Empty, ChatRowText.AlbumCount(0, 0, Text), "an album whose items all went");
    }

    /// <summary>C4 item 4: a reaction newer than the last message is the row's whole line.</summary>
    [TestMethod]
    public void Preview_ANewerReactionIsTheLine()
    {
        var last = Message(MessageKind.Text, Me, "see you");
        var mine = last with { Reaction = new PreviewReaction("👍", true, null, MessageKind.Text, "*see* you") };
        Assert.AreEqual((string.Empty, "You reacted 👍 to \"see you\"", false), ChatRowText.Preview(Row(preview: mine), Text));
        var theirs = last with { Reaction = new PreviewReaction("❤", false, "Ana", MessageKind.Image, null) };
        Assert.AreEqual("Reacted ❤ to \"Photo\"", ChatRowText.PreviewLine(Row(preview: theirs), Text), "a chat of two has their name as its title");
        Assert.AreEqual("Ana reacted ❤ to \"Photo\"", ChatRowText.PreviewLine(Row(ChatKind.Group, preview: theirs), Text));
        var unnamed = theirs with { Reaction = theirs.Reaction! with { Name = null } };
        Assert.AreEqual("Unknown reacted ❤ to \"Photo\"", ChatRowText.PreviewLine(Row(ChatKind.Group, preview: unnamed), Text));
    }

    /// <summary>
    /// C4 retest: the phone quotes what was reacted to with its icon inside the quote, a contact by
    /// name and a voice note with its length; the list had "Cont…". Three parts, for the icon.
    /// </summary>
    [TestMethod]
    public void ReactionParts_QuoteTheMessageWithItsIcon()
    {
        var last = Message(MessageKind.Text, Me, "see you");
        var contact = last with { Reaction = new PreviewReaction("👍", true, null, MessageKind.Contacts, "Ben Ito") };
        Assert.AreEqual(("You reacted 👍 to \"", MessageKind.Contacts, "Ben Ito\""), ChatRowText.ReactionParts(Row(preview: contact), Text));
        var voice = last with { Reaction = new PreviewReaction("❤", false, "Ana", MessageKind.Voice, null, DurationMs: 8_000) };
        Assert.AreEqual(("Ana reacted ❤ to \"", MessageKind.Voice, "Voice message 0:08\""), ChatRowText.ReactionParts(Row(ChatKind.Group, preview: voice), Text));
        var file = last with { Reaction = new PreviewReaction("❤", true, null, MessageKind.Document, null, FileName: "plan.pdf") };
        Assert.AreEqual("You reacted ❤ to \"plan.pdf\"", ChatRowText.PreviewLine(Row(preview: file), Text));
        Assert.IsNull(ChatRowText.ReactionParts(Row(preview: last), Text));
    }

    /// <summary>d17 test: the words reacted to showed a mention as its digits; the phone has "@" and the name.</summary>
    [TestMethod]
    public void ReactionParts_AMentionReadsAsTheName()
    {
        var last = Message(MessageKind.Text, Me, "see you");
        var named = new Dictionary<string, string?> { ["491111"] = "Ana" };
        var reaction = last with { Reaction = new PreviewReaction("👍", false, "Ben", MessageKind.Text, "@491111 I will call", Mentions: named) };
        Assert.AreEqual(("Ben reacted 👍 to \"", MessageKind.Text, "@Ana I will call\""), ChatRowText.ReactionParts(Row(ChatKind.Group, preview: reaction), Text));
        Assert.AreEqual("Ben reacted 👍 to \"@Ana I will call\"", ChatRowText.PreviewLine(Row(ChatKind.Group, preview: reaction), Text));
    }

    /// <summary>
    /// d10 test of 2026-12-29: a reaction to a whole grid reads as the phone has it, with the photo's icon:
    /// "You reacted 😮 to "🖼 6 photos""; a grid of videos only has the video's icon.
    /// </summary>
    [TestMethod]
    public void ReactionParts_AGridIsCounted()
    {
        var last = Message(MessageKind.Text, Me, "see you");
        var grid = last with { Reaction = new PreviewReaction("😮", true, null, MessageKind.Missing, null, Album: new PreviewAlbum(6, 0)) };
        Assert.AreEqual(("You reacted 😮 to \"", MessageKind.Image, "6 photos\""), ChatRowText.ReactionParts(Row(preview: grid), Text));
        Assert.AreEqual(PeopleIcons.ListPreview(MessageKind.Image), ChatRowText.PreviewIcon(Row(preview: grid), Text));
        Assert.AreEqual("You reacted 😮 to \"6 photos\"", ChatRowText.PreviewLine(Row(preview: grid), Text));
        var videos = last with { Reaction = new PreviewReaction("❤", false, "Ana", MessageKind.Missing, null, Album: new PreviewAlbum(0, 2)) };
        Assert.AreEqual(("Ana reacted ❤ to \"", MessageKind.Video, "2 videos\""), ChatRowText.ReactionParts(Row(ChatKind.Group, preview: videos), Text));
    }

    /// <summary>D2b test, look 7: a played voice note's microphone is blue in the list, as on the phone.</summary>
    [TestMethod]
    public void PreviewPlayed_OnlyForAPlayedVoiceNote()
    {
        var voice = Message(MessageKind.Voice, Ana);
        Assert.IsFalse(ChatRowText.PreviewPlayed(Row(preview: voice)));
        Assert.IsTrue(ChatRowText.PreviewPlayed(Row(preview: voice with { Ack = MessageAck.Played })), "the user played it, here or on the phone");
        Assert.IsTrue(ChatRowText.PreviewPlayed(Row(preview: Message(MessageKind.Voice, Me) with { Ack = MessageAck.Played })), "the user's own, played");
        Assert.IsFalse(ChatRowText.PreviewPlayed(Row(preview: Message(MessageKind.Video, Ana) with { Ack = MessageAck.Played })));
        Assert.IsFalse(ChatRowText.PreviewPlayed(Row(preview: voice with { Ack = MessageAck.Played, Revoked = true })));
    }

    /// <summary>
    /// C4 retest 2: the list's icons are filled, and a call's has the shape of its card's icon: in
    /// the row, and inside a reaction line's quote.
    /// </summary>
    [TestMethod]
    public void PreviewIcon_IsFilled_AndACallHasItsCardsShape()
    {
        Assert.AreEqual(PeopleIcons.Photo, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.Image, Ana)), Text), "filled in the list (Ashish, 27 Dec)");
        Assert.AreEqual(string.Empty, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.Text, Ana, "hi")), Text));
        Assert.AreEqual(string.Empty, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.Image, Ana, revoked: true)), Text), "deleted: its own icon");
        Assert.AreEqual(PeopleIcons.CallOutbound, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.System, Me, "CALL_MISSED_VOICE")), Text), "the user's call: outgoing");
        Assert.AreEqual(PeopleIcons.CallMissed, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.System, Ana, "CALL_MISSED_VOICE")), Text), "missed: its own shape, as the card (C5 retest)");
        Assert.AreEqual(PeopleIcons.VideoMissed, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.System, Ana, "CALL_MISSED_VIDEO")), Text));
        Assert.AreEqual(PeopleIcons.CallInbound, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.System, Ana, "call_answered_voice")), Text), "answered: the incoming call");
        Assert.AreEqual(PeopleIcons.Video, ChatRowText.PreviewIcon(Row(preview: Message(MessageKind.System, Ana, "call_answered_video")), Text));
        var place = Message(MessageKind.Text, Me, "see you") with { Reaction = new PreviewReaction("👍", true, null, MessageKind.Location, "A made-up cafe") };
        Assert.AreEqual(PeopleIcons.Location, ChatRowText.PreviewIcon(Row(preview: place), Text), "the icon of what was reacted to");
    }

    /// <summary>C4 retest: a call is a chat's newest line, as on the phone (UX-CHAT-70).</summary>
    [TestMethod]
    public void Preview_ACallSaysWhatItWas()
    {
        Assert.AreEqual("Missed voice call", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.System, Ana, "CALL_MISSED_VOICE")), Text));
        Assert.AreEqual("Incoming voice call", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.System, Ana, "call_ringing_voice")), Text), "C4 retest 3: not missed while it rings");
        Assert.AreEqual("~Ben pinned a message", ChatRowText.PreviewLine(Row(ChatKind.Group, title: "G", preview: Message(MessageKind.System, Ben, "pinned")), Text), "C4 retest 3: as the phone has it");
        Assert.AreEqual("You pinned a message", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.System, Me, "pinned")), Text));
        Assert.AreEqual("You: Video call", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.System, Me, "CALL_MISSED_VIDEO")), Text));
        Assert.AreEqual("Message", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.System, Ana, "something_else")), Text));
    }

    /// <summary>UX-CHAT-69: the user's own newest message in a chat of two has its ticks and no "You:".</summary>
    [TestMethod]
    public void ShowsSender_NotTheUsersOwnInAChatOfTwo()
    {
        Assert.IsFalse(ChatRowText.ShowsSender(Row(preview: Message(MessageKind.Text, Me, "hi"))));
        Assert.IsTrue(ChatRowText.ShowsSender(Row(ChatKind.Group, preview: Message(MessageKind.Text, Me, "hi"))));
        Assert.AreEqual("You: hi", ChatRowText.PreviewLine(Row(preview: Message(MessageKind.Text, Me, "hi")), Text), "Narrator still hears who");
    }

    public sealed class Item(long id, string text)
    {
        public long Id { get; } = id;
        public string Text { get; set; } = text;
    }
}

internal static class DateTimeExtensions
{
    public static DateTimeOffset ToDateTimeOffset(this DateTime date, DateTimeOffset like) => new(date, like.Offset);
}
