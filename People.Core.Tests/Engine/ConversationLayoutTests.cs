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

    private static MessageRow Photo(long id, long tsMs, string? album, long sender = 7, MessageKind kind = MessageKind.Image) =>
        Msg(id, tsMs, sender, text: null, kind: kind) with
        {
            Text = null,
            Details = album is null ? null : System.Text.Json.JsonDocument.Parse($$"""{"album":"{{album}}"}""").RootElement.Clone(),
        };

    private static string Albums(IReadOnlyList<ConversationEntry> entries) => string.Join(" ", entries.Where(e => e.Kind == EntryKind.Message)
        .Select(e => e.Album is { } album ? $"[{string.Join(",", album.Select(r => r.Id))}]" : e.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>D4a: two or more of one album, one after the other, are one entry; the newest's time shows.</summary>
    [TestMethod]
    public void Build_AlbumOfTwoOrMoreIsOneEntry()
    {
        var rows = new[]
        {
            Photo(1, Day + Minute, "A"), Photo(2, Day + Minute + 1, "A"), Photo(3, Day + Minute + 2, "A", kind: MessageKind.Video),
            Msg(4, Day + 2 * Minute), Photo(5, Day + 3 * Minute, "B"), Photo(6, Day + 3 * Minute + 1, "B"), Photo(7, Day + 3 * Minute + 2, "C"),
        };

        var entries = ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone);

        Assert.AreEqual("[1,2,3] 4 [5,6] 7", Albums(entries));
        var album = entries.First(e => e.Album is not null);
        Assert.AreEqual(1L, album.Key, "the first item's ID, which stays as more come");
        Assert.AreEqual(3L, album.Row!.Id, "the newest, whose time shows");
        Assert.IsTrue(album.StartsRun);
        Assert.IsFalse(album.EndsRun, "the text of the same sender after it joins the run");
    }

    /// <summary>D4a: another sender, a day line, a deleted item or the unread line ends an album.</summary>
    [TestMethod]
    public void Build_AlbumBreaksWhereItShould()
    {
        var rows = new[]
        {
            Photo(1, Day + Minute, "A"), Photo(2, Day + Minute + 1, "A", sender: 8), Photo(3, Day + Minute + 2, "A"),
            Photo(4, 2 * Day - 1, "C"), Photo(5, 2 * Day + 1, "C"),
            Photo(6, 3 * Day, "D"), Photo(7, 3 * Day + 1, "D") with { Revoked = true }, Photo(8, 3 * Day + 2, "D"),
        };

        Assert.AreEqual("1 2 3 4 5 6 7 8", Albums(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone)));

        var many = new[] { Photo(1, Day, "A"), Photo(2, Day + 1, "A"), Photo(3, Day + 2, "A"), Photo(4, Day + 3, "A") };
        var read = many[1].Place;
        Assert.AreEqual("[1,2] [3,4]", Albums(ConversationLayout.Build(many, read, 2, true, Zone)), "the unread line splits it");
    }

    /// <summary>
    /// The phone's caption rule (Ashish's tests, 27 Dec): no caption or one caption, wherever it is, keeps
    /// one grid; captions on two or more items leave every item alone, also those without one, and an
    /// edit that takes one away makes the grid again.
    /// </summary>
    [TestMethod]
    public void Build_AlbumIsOneGridWithAtMostOneCaption()
    {
        static MessageRow[] Three(params string?[] captions) =>
            captions.Select((caption, at) => Photo(at + 1, Day + at, "A") with { Caption = caption }).ToArray();

        Assert.AreEqual("[1,2,3]", Albums(ConversationLayout.Build(Three(null, null, null), MessagePlace.Start, 0, true, Zone)));
        Assert.AreEqual("[1,2,3]", Albums(ConversationLayout.Build(Three("made-up words", null, null), MessagePlace.Start, 0, true, Zone)), "first captioned");
        Assert.AreEqual("[1,2,3]", Albums(ConversationLayout.Build(Three(null, null, "made-up words"), MessagePlace.Start, 0, true, Zone)), "last captioned");
        Assert.AreEqual("1 2 3", Albums(ConversationLayout.Build(Three("made up", null, "more words"), MessagePlace.Start, 0, true, Zone)),
            "two captions: all three alone, the middle one too");
        Assert.AreEqual("1 2 3", Albums(ConversationLayout.Build(Three(null, "made up", "more words"), MessagePlace.Start, 0, true, Zone)),
            "and not the first alone with the other two a grid");
        Assert.AreEqual("[1,2,3]", Albums(ConversationLayout.Build(Three(null, "made up", "  "), MessagePlace.Start, 0, true, Zone)),
            "a caption edited away: one grid again");

        var captioned = ConversationAlbums.CaptionOf(Three(null, "made up", null));
        Assert.AreEqual(2L, captioned?.Id, "the grid's caption is its one captioned item's");
    }

    /// <summary>
    /// The grid's layout from the first item's stored sides (Ashish's phone, 27 Dec): two tall side by
    /// side, two wide one above the other, three by the first one's shape, four or more two by two. No
    /// sides stored: the old look. A square counts as tall.
    /// </summary>
    [TestMethod]
    public void LayoutOf_TheFirstItemsStoredShapeChooses()
    {
        static MessageRow Sized(long id, long? width, long? height) => Photo(id, Day + id, "A") with
        {
            Media = new MediaRow(MediaState.Remote, false, "image/jpeg", null, null, width, height, null, null, null),
        };
        MessageRow[] Of(params (long? W, long? H)[] sides) => sides.Select((side, at) => Sized(at + 1, side.W, side.H)).ToArray();

        Assert.AreEqual(AlbumLayout.TwoTall, ConversationAlbums.LayoutOf(Of((720, 1280), (720, 1280))));
        Assert.AreEqual(AlbumLayout.TwoWide, ConversationAlbums.LayoutOf(Of((1280, 720), (1280, 720))));
        // Mixed pairs (Ashish's phone, 27 Dec 11:13): a tall first one gives side by side, a wide first one stacked.
        Assert.AreEqual(AlbumLayout.TwoWide, ConversationAlbums.LayoutOf(Of((1280, 720), (720, 1280))), "a mixed pair, wide first: stacked");
        Assert.AreEqual(AlbumLayout.TwoTall, ConversationAlbums.LayoutOf(Of((720, 1280), (1280, 720))), "a mixed pair, tall first: side by side");
        Assert.AreEqual(AlbumLayout.ThreeWideFirst, ConversationAlbums.LayoutOf(Of((1280, 720), (720, 1280), (720, 1280))));
        Assert.AreEqual(AlbumLayout.ThreeTallFirst, ConversationAlbums.LayoutOf(Of((720, 1280), (1280, 720), (1280, 720))));
        Assert.AreEqual(AlbumLayout.ThreeTallFirst, ConversationAlbums.LayoutOf(Of((800, 800), (1280, 720), (1280, 720))), "a square counts as tall");
        Assert.AreEqual(AlbumLayout.Four, ConversationAlbums.LayoutOf(Of((1280, 720), (1280, 720), (1280, 720), (1280, 720), (1, 1), (1, 1))));
        Assert.AreEqual(AlbumLayout.TwoTall, ConversationAlbums.LayoutOf(Of((null, null), (1280, 720))), "no sides: side by side, as before");
        Assert.AreEqual(AlbumLayout.ThreeWideFirst, ConversationAlbums.LayoutOf(Of((0, 0), (1, 2), (1, 2))), "no sides: a wide top, as before");
    }

    /// <summary>
    /// D4a: photos sent one after the other without an album link stay apart, however close: in the
    /// recordings 212 such runs had neither link nor album header, so they weren't sent as one.
    /// </summary>
    [TestMethod]
    public void Build_UnlinkedItemsStayApart()
    {
        var rows = new[]
        {
            Photo(1, Day, null), Photo(2, Day, null), Photo(3, Day + 1, null), Photo(4, Day + 2, "A"), Photo(5, Day + 3, "A"),
        };

        Assert.AreEqual("1 2 3 [4,5]", Albums(ConversationLayout.Build(rows, MessagePlace.Start, 0, true, Zone)),
            "no link, no album; and a linked item doesn't join unlinked ones");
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

    [TestMethod]
    public void GridReactions_AreTheAlbumsOnceAndTheUsersOwnIsFound()
    {
        PersonRow me = new(0, null, null, true);
        PersonRow ben = new(7, null, "Ben", true);
        ReactionRow[] grid = [new("x", 5, ben), new("y", 6, me)];
        var album = new[] { Photo(1, Day, "A") with { AlbumReactions = grid }, Photo(2, Day + 1, "A") with { AlbumReactions = grid }, Photo(3, Day + 2, "A") };

        Assert.HasCount(2, ConversationAlbums.GridReactions(album), "every item carries them; taken once (d9 retest)");
        Assert.AreEqual("y", ConversationAlbums.OwnGridReaction(album));
        Assert.IsEmpty(ConversationAlbums.GridReactions([Photo(4, Day, "B")]));
    }

    [TestMethod]
    public void SeenTiles_TheFirstFourShowTheRestAreBehindPlusN()
    {
        var (shown, behind) = ConversationAlbums.SeenTiles(new[] { 1, 2, 3, 4, 5, 6 });

        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, shown.ToArray());
        CollectionAssert.AreEqual(new[] { 5, 6 }, behind.ToArray(), "they download too when the grid is seen (G)");
        Assert.IsEmpty(ConversationAlbums.SeenTiles(new[] { 1, 2 }).Behind);
    }
}