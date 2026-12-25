using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Plan-09 C4 item 5: WhatsApp's formatting in a bubble, and its web links (UX-CHAT-67).</summary>
[TestClass]
public sealed class MessageSpansTests
{
    [TestMethod]
    public void Of_PlainWords_AreOnePlainPiece()
    {
        var spans = MessageSpans.Of("see you at 5");
        Assert.AreEqual(new MessageSpan("see you at 5"), Assert.ContainsSingle(spans));
        Assert.IsTrue(MessageSpans.IsPlain(spans));
        Assert.IsEmpty(MessageSpans.Of(null));
    }

    [TestMethod]
    public void Of_Marks_ChangeTheLookAndGoAway()
    {
        CollectionAssert.AreEqual(
            new[]
            {
                new MessageSpan("Sale:", SpanStyle.Bold),
                new MessageSpan(" "),
                new MessageSpan("today", SpanStyle.Italic),
                new MessageSpan(" only, "),
                new MessageSpan("was 20", SpanStyle.Strike),
            },
            MessageSpans.Of("*Sale:* _today_ only, ~was 20~").ToArray());
        CollectionAssert.AreEqual(new[] { new MessageSpan("both", SpanStyle.Bold | SpanStyle.Italic) }, MessageSpans.Of("*_both_*").ToArray());
    }

    [TestMethod]
    public void Of_MarksInsideWords_StayAsTheyAre()
    {
        Assert.IsTrue(MessageSpans.IsPlain(MessageSpans.Of("2*3*4 and file_name_here")));
        Assert.IsTrue(MessageSpans.IsPlain(MessageSpans.Of("* not bold *")), "a space after the opening mark");
    }

    [TestMethod]
    public void Of_CodeAndMonospace_KeepTheirMarksInside()
    {
        CollectionAssert.AreEqual(
            new[] { new MessageSpan("Run "), new MessageSpan("a*b*c", SpanStyle.Mono), new MessageSpan(" then:\n"), new MessageSpan("x = _y_\nz", SpanStyle.Mono) },
            MessageSpans.Of("Run `a*b*c` then:\n```x = _y_\nz```").ToArray());
    }

    [TestMethod]
    public void Of_WebLinks_ArePiecesOfTheirOwn()
    {
        var spans = MessageSpans.Of("Look (https://example.com/a_b_c). *Now*");
        Assert.AreEqual(new MessageSpan("Look ("), spans[0]);
        Assert.AreEqual("https://example.com/a_b_c", spans[1].Text, "the brackets and full stop stay out, the underscores in");
        Assert.AreEqual(new Uri("https://example.com/a_b_c"), spans[1].Link);
        Assert.AreEqual(new MessageSpan("). "), spans[2]);
        Assert.AreEqual(new MessageSpan("Now", SpanStyle.Bold), spans[3]);
        Assert.IsFalse(MessageSpans.IsPlain(spans));
        Assert.IsTrue(MessageSpans.IsPlain(MessageSpans.Of("http:// nothing")), "not a link");
    }

    /// <summary>
    /// UX-CHAT-76: a mention the core knows shows the name and opens the chat; "@all" only when the
    /// message mentions everyone; an unknown mention stays as written. Made-up people (SEC-REL-03).
    /// </summary>
    [TestMethod]
    public void Of_Mentions_ShowNamesAndAll()
    {
        var words = MessageWords.Of(new Dictionary<string, MentionName> { ["491111"] = new("Ana", 12), ["71111"] = new("~Ben", null) }, true, null);
        var spans = MessageSpans.Of("@491111 and @71111, @all and @492222 *now*", words);
        CollectionAssert.AreEqual(new[]
        {
            new MessageSpan("@Ana", Target: new(SpanTargetKind.Mention, "491111", 12)),
            new MessageSpan(" and "),
            new MessageSpan("@~Ben", Target: new(SpanTargetKind.Mention, "71111", null)),
            new MessageSpan(", "),
            new MessageSpan("@all", Target: new(SpanTargetKind.Everyone, string.Empty, null)),
            new MessageSpan(" and @492222 "),
            new MessageSpan("now", SpanStyle.Bold),
        }, spans.ToArray());
        Assert.IsTrue(MessageSpans.IsPlain(MessageSpans.Of("mail me @all", MessageWords.None)), "nobody said everyone");
        Assert.IsTrue(MessageSpans.IsPlain(MessageSpans.Of("a@491111", words)), "inside a word");
    }

    /// <summary>UX-CHAT-76: numbers are found by the core's rules, with their chat when the core has one.</summary>
    [TestMethod]
    public void Of_Numbers_AreFoundAsTheCoreFindsThem()
    {
        var words = MessageWords.Of(null, false, new Dictionary<string, long> { ["49301234567"] = 7 });
        var spans = MessageSpans.Of("call +49 30 1234567 or 030-1234567.", words);
        CollectionAssert.AreEqual(new[]
        {
            new MessageSpan("call "),
            new MessageSpan("+49 30 1234567", Target: new(SpanTargetKind.Number, "49301234567", 7)),
            new MessageSpan(" or "),
            new MessageSpan("030-1234567", Target: new(SpanTargetKind.Number, "0301234567", null)),
            new MessageSpan("."),
        }, spans.ToArray());
        foreach (var none in new[] { "on 2026-12-25 at 10:30, 25-12-2026", "https://example.com/12345678 v1.2345678 x12345678 @12345678", "1234 56", "12345678901234567" })
        {
            Assert.IsTrue(MessageSpans.Of(none).All(span => span.Target is null), none);
        }
    }

    /// <summary>A row's words: mention names as a bubble names senders, "@all" from its details.</summary>
    [TestMethod]
    public void MessageWordsOf_Row_NamesAndEveryone()
    {
        var ana = new PersonRow(3, "491111@s.whatsapp.net", "Ana Silva", true, "Ana");
        var details = System.Text.Json.JsonDocument.Parse("""{"everyone":true}""").RootElement;
        var row = new MessageRow(1, "W1", 1, TimeSource.WhatsApp, MessageKind.Text, "@491111 @all", null, details, null, 0, MessageAck.Server, null, 0, 0, false, false, false,
            ana, null, null, null, [], new Dictionary<string, MentionRow> { ["491111"] = new(ana, 5) });
        var spans = MessageSpans.Of(row.Text, MessageWords.Of(row, key => key));
        Assert.AreEqual(new SpanTarget(SpanTargetKind.Mention, "491111", 5), spans[0].Target);
        Assert.AreEqual(SpanTargetKind.Everyone, spans[^1].Target?.Kind);
    }
}
