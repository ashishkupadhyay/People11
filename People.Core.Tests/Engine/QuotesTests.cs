using System.Text.Json;
using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>What a quote shows, in a bubble and in the reply bar (D2 test, UX-CHAT-98). Made-up people and words (SEC-REL-03).</summary>
[TestClass]
public sealed class QuotesTests
{
    private static readonly PersonRow Me = new(0, null, null, true);
    private static readonly PersonRow Ben = new(7, "49000007@s.whatsapp.net", "Ben Made", true, "Ben");

    private static string Text(string key) => key switch
    {
        ChatRowText.You => "You",
        ChatRowText.VoiceFormat => "Voice message ({0})",
        _ when key == ChatRowText.KindKey(MessageKind.Image) => "Photo",
        _ when key == ChatRowText.KindKey(MessageKind.Voice) => "Voice message",
        _ when key == ChatRowText.KindKey(MessageKind.Contacts) => "Contact",
        _ => key,
    };

    [TestMethod]
    public void Of_GivesAPhotoItsIconWordAndSmallPicture()
    {
        var quote = new QuoteRow("W1", MessageKind.Image, null, Ben, MsgId: 41, HasThumbnail: true);

        var shown = Quotes.Of(quote, null, group: true, mine: false, Text);

        Assert.AreEqual("Photo", shown.Words);
        Assert.AreEqual(PeopleIcons.Preview(MessageKind.Image), shown.Icon);
        Assert.AreEqual(41, shown.PictureOf, "the quoted message's own thumbnail");
        Assert.IsTrue(shown.HasPicture);
    }

    [TestMethod]
    public void Of_AWholeGrid_SaysItsPhotosWithoutAPicture()
    {
        string Count(string key) => key == ChatRowText.AlbumPhotoMany ? "{0} photos" : Text(key);
        var quote = new QuoteRow("H1", MessageKind.Image, null, Ben, MsgId: 51, HasThumbnail: true, Album: new QuotedAlbumRow(6, 0));

        var shown = Quotes.Of(quote, null, group: false, mine: false, Count);

        Assert.AreEqual("6 photos", shown.Words, "as the phone's quote of a grid (d9 retest)");
        Assert.AreEqual(PeopleIcons.Preview(MessageKind.Image), shown.Icon);
        Assert.IsFalse(shown.HasPicture, "the icon and the count only, as on the phone");
    }

    [TestMethod]
    public void OfAlbum_TheReplyBarForAGrid_SaysItsCountWithoutAPicture()
    {
        string Count(string key) => key switch
        {
            ChatRowText.AlbumPhotoMany => "{0} photos",
            ChatRowText.AlbumVideoMany => "{0} videos",
            ChatRowText.AlbumBoth => "{0}, {1}",
            _ => Text(key),
        };
        var first = FakeEngine.Msg(51, 1_000, kind: MessageKind.Image) with { HasThumbnail = true };

        var photos = Quotes.OfAlbum(first, 6, 0, group: false, Count);
        var videos = Quotes.OfAlbum(first, 0, 3, group: false, Count);

        Assert.AreEqual("6 photos", photos.Words);
        Assert.AreEqual(PeopleIcons.Preview(MessageKind.Image), photos.Icon);
        Assert.IsFalse(photos.HasPicture);
        Assert.AreEqual("3 videos", videos.Words);
        Assert.AreEqual(PeopleIcons.Preview(MessageKind.Video), videos.Icon, "a grid of videos only");
    }

    [TestMethod]
    public void Of_ShowsNoPictureWithoutAThumbnailOrForWords()
    {
        Assert.IsFalse(Quotes.Of(new QuoteRow("W1", MessageKind.Image, "a caption", Ben, MsgId: 41, HasThumbnail: false), null, true, false, Text).HasPicture);
        Assert.IsFalse(Quotes.Of(new QuoteRow("W1", MessageKind.Text, "words", Ben, MsgId: 41, HasThumbnail: true), null, true, false, Text).HasPicture);
        Assert.AreEqual(string.Empty, Quotes.Of(new QuoteRow("W1", MessageKind.Text, "words", Ben), null, true, false, Text).Icon, "words have no icon");
    }

    [TestMethod]
    public void Of_GivesAVoiceNoteItsLength()
    {
        var shown = Quotes.Of(new QuoteRow("W1", MessageKind.Voice, null, Ben, DurationMs: 8_000), null, false, false, Text);

        Assert.AreEqual("Voice message (0:08)", shown.Words);
        Assert.AreEqual(MessageText.KindWord(MessageKind.Voice, Text), Quotes.Of(new QuoteRow("W1", MessageKind.Voice, null, Ben), null, false, false, Text).Words, "without the note: its word");
    }

    [TestMethod]
    public void Of_NamesTheMentionsInTheWords()
    {
        var names = new Dictionary<string, string?> { ["49000009"] = "Cara" };

        var shown = Quotes.Of(new QuoteRow("W1", MessageKind.Text, "@49000009 look", Ben), names, true, false, Text);

        Assert.AreEqual("@Cara look", shown.Words);
    }

    [TestMethod]
    public void Seed_GivesOthersInAGroupTheirOwnColourAndTheUserTheBubbles()
    {
        Assert.AreEqual("I:G:49000007@s.whatsapp.net", Quotes.Seed(Ben, group: true, mine: true), "another person, in the user's bubble too");
        Assert.AreEqual("O:P:0", Quotes.Seed(Me, group: true, mine: true));
        Assert.AreEqual("I:P:49000007@s.whatsapp.net", Quotes.Seed(Ben, group: false, mine: false));
        Assert.AreEqual(string.Empty, Quotes.Seed(null, true, false));
    }

    [TestMethod]
    public void Of_TheReplyBarShowsAContactsName()
    {
        using var cards = JsonDocument.Parse("""[{"name":"Dana Made"}]""");
        var row = Msg(5, 1_000, sender: 7, text: null, kind: MessageKind.Contacts) with { Text = null, Details = cards.RootElement.Clone() };

        var shown = Quotes.Of(row, group: false, Text);

        Assert.AreEqual("Dana Made", shown.Words);
        Assert.AreEqual("Person 7", shown.Sender);
    }

    [TestMethod]
    public void ShownTsMs_IsTheWrittenTimeWhenTheCoreGivesOne()
    {
        var row = Msg(5, 79_000);

        Assert.AreEqual(79_000, row.ShownTsMs, "without one, WhatsApp's");
        Assert.AreEqual(58_000, (row with { ShownMs = 58_000 }).ShownTsMs);
        Assert.AreEqual(79_000, (row with { ShownMs = 58_000 }).Place.TsMs, "the order stays WhatsApp's time");
    }
}
