using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>Date separators, the unread line and runs of an open chat, with made-up messages.</summary>
[TestClass]
public sealed class ConversationLayoutTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    private const long Day = 86_400_000;
    private const long Minute = 60_000;

    private static string Shape(IReadOnlyList<ConversationEntry> entries) => string.Join(" ", entries.Select(e => e.Kind switch
    {
        EntryKind.Date => "|",
        EntryKind.Unread => "U",
        _ => $"{e.Key}{(e.StartsRun ? "<" : "")}{(e.EndsRun ? ">" : "")}",
    }));

    /// <summary>C4 item 2: a history notice People has no words for leaves no gap and no entry.</summary>
    [TestMethod]
    public void Build_LeavesOutHiddenNotices()
    {
        var hidden = Msg(2, Day + 2 * Minute, kind: MessageKind.System) with { Details = System.Text.Json.JsonDocument.Parse("""{"type":"E2E_IDENTITY_CHANGED","values":[]}""").RootElement.Clone() };
        var rows = new[] { Msg(1, Day + Minute), hidden, Msg(3, Day + 3 * Minute) };

        Assert.AreEqual("| 1< 3>", Shape(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone)));
    }

    [TestMethod]
    public void Build_DaysAndRuns()
    {
        var rows = new[]
        {
            Msg(1, Day + Minute), Msg(2, Day + 2 * Minute), Msg(3, Day + 20 * Minute),
            Msg(4, Day + 21 * Minute, sender: 0), Msg(5, 2 * Day + Minute, sender: 0),
        };

        var entries = ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone);

        Assert.AreEqual("| 1< 2> 3<> 4<> | 5<>", Shape(entries));
        Assert.AreEqual(DateOnly.FromDateTime(DateTime.UnixEpoch.AddDays(1)), entries[0].Day);
    }

    [TestMethod]
    public void Build_UnreadLine_AboveTheFirstUnreadOfOthers_AndBreaksTheRun()
    {
        var rows = new[] { Msg(1, Day + 1000), Msg(2, Day + 2000), Msg(3, Day + 3000, sender: 0), Msg(4, Day + 4000) };

        var entries = ConversationLayout.Build(rows, new MessagePlace(Day + 1000, 1), 1, true, Zone);

        Assert.AreEqual("| 1<> U 2<> 3<> 4<>", Shape(entries));
        Assert.AreEqual(1, entries.Single(e => e.Kind == EntryKind.Unread).Unread);
    }

    [TestMethod]
    public void Build_ReadPlaceAboveTheRows_NoLineUntilTheyCome()
    {
        var rows = new[] { Msg(5, Day + 5000), Msg(6, Day + 6000) };

        Assert.AreEqual("| 5< 6>", Shape(ConversationLayout.Build(rows, new MessagePlace(Day + 1000, 1), 3, complete: false, Zone)));
        Assert.AreEqual("| U 5< 6>", Shape(ConversationLayout.Build(rows, new MessagePlace(Day + 1000, 1), 3, complete: true, Zone)));
    }

    [TestMethod]
    public void Build_NothingUnread_NoLine()
    {
        var rows = new[] { Msg(1, Day + 1000), Msg(2, Day + 2000) };

        Assert.AreEqual("| 1< 2>", Shape(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone)));
    }

    [TestMethod]
    public void Build_NoticeBelongsToNoRun()
    {
        var rows = new[] { Msg(1, Day + 1000), Msg(2, Day + 2000, kind: MessageKind.System), Msg(3, Day + 3000) };

        Assert.AreEqual("| 1<> 2<> 3<>", Shape(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone)));
    }

    [TestMethod]
    public void Build_KeysAreUnique()
    {
        var rows = Enumerable.Range(1, 50).Select(i => Msg(i, i * Day / 3)).ToArray();

        var entries = ConversationLayout.Build(rows, new MessagePlace(5 * Day / 3, 5), 10, true, Zone);

        Assert.AreEqual(entries.Count, entries.Select(e => e.Key).Distinct().Count());
    }

    [TestMethod]
    public void Build_DaysFollowTheTimeZone()
    {
        var india = TimeZoneInfo.CreateCustomTimeZone("made-up +5:30", TimeSpan.FromMinutes(330), "+5:30", "+5:30");
        // 18:00 and 19:00 UTC on one day are 23:30 that day and 00:30 the next in India.
        var rows = new[] { Msg(1, Day - 6 * 60 * Minute), Msg(2, Day - 5 * 60 * Minute) };

        Assert.AreEqual("| 1<> | 2<>", Shape(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, india)));
        Assert.AreEqual("| 1<> 2<>", Shape(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone)));
    }
}
