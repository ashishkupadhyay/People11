using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Message info's words (plan-09 D3, UX-CHAT-115). The people are made up.</summary>
[TestClass]
public sealed class MessageInfoTextTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static readonly long Noon = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static string Text(string key) => key switch
    {
        MessageInfoText.When => "{0} at {1}",
        MessageInfoText.Remaining => "{0} remaining",
        _ => key,
    };

    private static MessageInfoPerson Got(long id, string name, long? delivered, long? read = null, long? played = null) =>
        new(new PersonRow(id, null, name, true), delivered, read, played);

    private static string Shape(IReadOnlyList<InfoSection> sections) =>
        string.Join(" | ", sections.Select(s => $"{s.Title}: {string.Join(", ", s.Lines.Select(l => l.Name))}"));

    [TestMethod]
    public void Sections_GroupListsEachPersonOnceAtTheFurthestTheyWent()
    {
        var info = new MessageInfo(true, Noon, [
            Got(1, "Ana Silva", Noon + 1000, Noon + 5000),
            Got(2, "Ben", Noon + 2000),
            Got(3, "Cy", null),
            Got(4, "Dee", Noon + 1500, Noon + 3000),
        ]);

        var sections = MessageInfoText.Sections(info, voice: false, Today, TimeZoneInfo.Utc, Text);

        Assert.AreEqual("EngineInfoReadBy: Dee, Ana Silva, 2 remaining | EngineInfoDeliveredTo: Ben, 1 remaining", Shape(sections),
            "earliest first; how many haven't got that far, as on the phone (d9 retest)");
        Assert.AreEqual(string.Empty, sections[1].Lines[^1].When, "no time on the remaining line");
        StringAssert.StartsWith(sections[0].Lines[0].When, "EngineMsgToday at ");
    }

    [TestMethod]
    public void Sections_AVoiceNoteHasWhoPlayedIt()
    {
        var info = new MessageInfo(true, Noon, [Got(1, "Ana Silva", Noon, Noon, Noon + 9000), Got(2, "Ben", Noon, Noon)]);

        Assert.AreEqual("EngineInfoPlayedBy: Ana Silva, 1 remaining | EngineInfoReadBy: Ben", Shape(MessageInfoText.Sections(info, voice: true, Today, TimeZoneInfo.Utc, Text)));
        Assert.AreEqual("EngineInfoReadBy: Ana Silva, Ben", Shape(MessageInfoText.Sections(info, voice: false, Today, TimeZoneInfo.Utc, Text)), "not a voice note");
    }

    [TestMethod]
    public void Sections_AChatOfTwoHasTheTimesThemselves()
    {
        var info = new MessageInfo(false, Noon, [Got(1, "Ana Silva", Noon + 1000)]);

        var lines = MessageInfoText.Sections(info, voice: true, Today, TimeZoneInfo.Utc, Text).Single().Lines;

        CollectionAssert.AreEqual(new[] { "EngineInfoPlayed", "EngineInfoRead", "EngineInfoDelivered" }, lines.Select(l => l.Name).ToArray());
        Assert.AreEqual("EngineInfoNotYet", lines[1].When);
        StringAssert.StartsWith(lines[2].When, "EngineMsgToday at ");
    }

    [TestMethod]
    public void Sections_MarkEachPartAsThePhoneDoes()
    {
        var group = new MessageInfo(true, Noon, [Got(1, "Ana Silva", Noon, Noon, Noon + 9000), Got(2, "Ben", Noon, Noon), Got(3, "Cy", Noon), Got(4, "Dee", null)]);
        var two = new MessageInfo(false, Noon, [Got(1, "Ana Silva", Noon)]);

        var marks = MessageInfoText.Sections(group, voice: true, Today, TimeZoneInfo.Utc, Text).Select(s => s.Mark).ToArray();
        var lines = MessageInfoText.Sections(two, voice: true, Today, TimeZoneInfo.Utc, Text).Single();

        CollectionAssert.AreEqual(new[] { InfoMark.Played, InfoMark.Read, InfoMark.Delivered }, marks, "a group: on the titles");
        Assert.AreEqual(InfoMark.None, lines.Mark);
        CollectionAssert.AreEqual(new[] { InfoMark.Played, InfoMark.Read, InfoMark.Delivered }, lines.Lines.Select(l => l.Mark).ToArray(), "a chat of two: on the lines");
    }

    [TestMethod]
    public void Sections_APhotoOrVideoIsSeen()
    {
        var group = new MessageInfo(true, Noon, [Got(1, "Ana Silva", Noon, Noon), Got(2, "Ben", null)]);
        var two = new MessageInfo(false, Noon, [Got(1, "Ana Silva", Noon, Noon)]);

        Assert.AreEqual("EngineInfoSeenBy: Ana Silva, 1 remaining | EngineInfoDeliveredTo: 1 remaining",
            Shape(MessageInfoText.Sections(group, voice: false, Today, TimeZoneInfo.Utc, Text, seen: true)));
        Assert.AreEqual("EngineInfoSeen", MessageInfoText.Sections(two, voice: false, Today, TimeZoneInfo.Utc, Text, seen: true).Single().Lines[0].Name);
        Assert.IsTrue(MessageInfoText.IsSeen(MessageKind.Video));
        Assert.IsFalse(MessageInfoText.IsSeen(MessageKind.Text));
    }

    [TestMethod]
    public void FileFacts_TellOnlyWhatTheMessageCarries()
    {
        var photo = FakeEngine.Msg(1, Noon, sender: 0, kind: MessageKind.Image) with
        {
            Media = new MediaRow(MediaState.Here, true, "image/jpeg", null, 2_400_000, 1600, 1200, null, null, "made-up.jpg"),
        };
        var document = FakeEngine.Msg(2, Noon, sender: 0, kind: MessageKind.Document) with
        {
            Media = new MediaRow(MediaState.Remote, false, "application/pdf", "made-up.pdf", 138_000, null, null, null, null, null),
        };
        string Shape(MessageRow row) => string.Join(" | ", MessageInfoText.FileFacts(row, Text, System.Globalization.CultureInfo.InvariantCulture).Select(f => $"{f.Label}={f.Value}"));

        Assert.AreEqual("EngineInfoFileType=JPEG | EngineInfoFileSize=2.4 MB | EngineInfoFileSides=EngineInfoFileSidesValue | EngineInfoFileQuality=EngineInfoFileHd | EngineInfoFileHere=EngineInfoYes", Shape(photo));
        Assert.AreEqual("EngineInfoFileName=made-up.pdf | EngineInfoFileType=PDF | EngineInfoFileSize=138 kB | EngineInfoFileHere=EngineInfoNo", Shape(document));
        Assert.AreEqual(string.Empty, Shape(FakeEngine.Msg(3, Noon, sender: 0, text: "hello")), "no file, no facts");
    }

    [TestMethod]
    public void FileFacts_SentWithItsHdCopy_TellTheHdCopys()
    {
        var photo = FakeEngine.Msg(1, Noon, sender: 0, kind: MessageKind.Image) with
        {
            Media = new MediaRow(MediaState.Here, false, "image/jpeg", null, 300_000, 1600, 1200, null, null, "made-up.jpg"),
        };
        var facts = MessageInfoText.FileFacts(photo, key => key == MessageInfoText.FileSidesValue ? "{0} × {1}" : key,
            System.Globalization.CultureInfo.InvariantCulture, new HdCopyInfo(4000, 3000, 2_400_000));

        Assert.AreEqual("2.4 MB", facts.Single(f => f.Label == MessageInfoText.FileSize).Value, "the HD copy's size (d9 retest)");
        Assert.AreEqual("4000 × 3000", facts.Single(f => f.Label == MessageInfoText.FileSides).Value);
        Assert.IsTrue(facts.Any(f => f.Label == MessageInfoText.FileQuality));
    }

    [TestMethod]
    public void Moment_SaysTheDayAndTheTime()
    {
        var yesterday = Noon - 24 * 3600 * 1000;

        StringAssert.StartsWith(MessageInfoText.Moment(yesterday, Today, TimeZoneInfo.Utc, Text), "EngineYesterday at ");
    }
}
