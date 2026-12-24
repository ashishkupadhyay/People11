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
}
