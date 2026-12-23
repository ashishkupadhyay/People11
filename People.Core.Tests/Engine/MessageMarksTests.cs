using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>WhatsApp's formatting marks off the chat list's preview (C3c retest), with made-up text.</summary>
[TestClass]
public sealed class MessageMarksTests
{
    [TestMethod]
    [DataRow("*New:* stay up to date", "New: stay up to date")]
    [DataRow("*New: stay up to date with us*", "New: stay up to date with us")]
    [DataRow("_soon_ and ~never~", "soon and never")]
    [DataRow("*_both_*", "both")]
    [DataRow("run `make` now", "run make now")]
    [DataRow("```a block```", "a block")]
    [DataRow("Hello (*there*)!", "Hello (there)!")]
    public void Strip_TakesTheMarksOff(string text, string expected)
    {
        Assert.AreEqual(expected, MessageMarks.Strip(text));
    }

    [TestMethod]
    [DataRow("2*3*4 = 24")]
    [DataRow("file_name_here")]
    [DataRow("* a lone star")]
    [DataRow("*no end")]
    [DataRow("* spaced *")]
    [DataRow("*one\nline*")]
    [DataRow("plain words")]
    public void Strip_LeavesWhatIsNoMark(string text)
    {
        Assert.AreEqual(text, MessageMarks.Strip(text));
    }

    [TestMethod]
    public void Strip_KeepsNothingAsNothing()
    {
        Assert.IsNull(MessageMarks.Strip(null));
        Assert.AreEqual(string.Empty, MessageMarks.Strip(string.Empty));
    }
}