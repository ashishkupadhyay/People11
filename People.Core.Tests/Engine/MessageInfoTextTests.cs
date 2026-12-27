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

        Assert.AreEqual("EngineInfoReadBy: Dee, Ana Silva | EngineInfoDeliveredTo: Ben | EngineInfoWaiting: Cy", Shape(sections), "earliest first");
        Assert.AreEqual(string.Empty, sections[2].Lines[0].When, "no time for who hasn't got it");
        StringAssert.StartsWith(sections[0].Lines[0].When, "EngineMsgToday at ");
    }

    [TestMethod]
    public void Sections_AVoiceNoteHasWhoPlayedIt()
    {
        var info = new MessageInfo(true, Noon, [Got(1, "Ana Silva", Noon, Noon, Noon + 9000), Got(2, "Ben", Noon, Noon)]);

        Assert.AreEqual("EngineInfoPlayedBy: Ana Silva | EngineInfoReadBy: Ben", Shape(MessageInfoText.Sections(info, voice: true, Today, TimeZoneInfo.Utc, Text)));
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
    public void Moment_SaysTheDayAndTheTime()
    {
        var yesterday = Noon - 24 * 3600 * 1000;

        StringAssert.StartsWith(MessageInfoText.Moment(yesterday, Today, TimeZoneInfo.Utc, Text), "EngineYesterday at ");
    }
}
