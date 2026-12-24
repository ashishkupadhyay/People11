using System.Text.Json;
using People.Core.Engine;
using static People.Core.Tests.Engine.FakeEngine;

namespace People.Core.Tests.Engine;

/// <summary>A business message's title, footer and buttons, with made-up words and addresses (UX-CHAT-65).</summary>
[TestClass]
public sealed class BusinessTemplateTests
{
    private static MessageRow Business(string template) =>
        Msg(1, 1000, text: "Your order is on its way") with { Details = JsonDocument.Parse($$"""{"template":{{template}}}""").RootElement.Clone() };

    [TestMethod]
    public void Of_ReadsTitleFooterAndButtons()
    {
        var row = Business("""
            {"title":" Order update ","footer":"Reply STOP to opt out","buttons":[
              {"kind":"url","text":"Check Now","url":"https://example.com/o/1"},
              {"kind":"call","text":"Call us","phone":"+100"},
              {"kind":"copy","text":"Copy code","code":"SAVE10"},
              {"kind":"reply","text":"Yes"}]}
            """);

        var template = BusinessTemplate.Of(row);

        Assert.IsNotNull(template);
        Assert.AreEqual("Order update", template.Title);
        Assert.AreEqual("Reply STOP to opt out", template.Footer);
        CollectionAssert.AreEqual(
            new[]
            {
                new TemplateButton(TemplateAction.Link, "Check Now", "https://example.com/o/1", "example.com"),
                new TemplateButton(TemplateAction.Call, "Call us", "+100", null),
                new TemplateButton(TemplateAction.Copy, "Copy code", "SAVE10", null),
                new TemplateButton(TemplateAction.Reply, "Yes", null, null),
            },
            template.Buttons.ToArray());
        CollectionAssert.AreEqual(new[] { true, true, true, false }, template.Buttons.Select(b => b.Works).ToArray());
    }

    [TestMethod]
    public void Of_ShowsALinkThatIsNotAWebPageButNeverOpensIt()
    {
        var template = BusinessTemplate.Of(Business("""{"buttons":[{"kind":"url","text":"Open","url":"file:///C:/x.exe"}]}"""));

        Assert.IsNotNull(template);
        Assert.AreEqual(new TemplateButton(TemplateAction.Link, "Open", null, null), template.Buttons[0]);
        Assert.IsFalse(template.Buttons[0].Works);
    }

    [TestMethod]
    public void Of_ShowsALookAlikeHostInItsAsciiForm()
    {
        // Cyrillic "а" in place of the Latin one: the tooltip shows the punycode, so it can't pass for the real host.
        var template = BusinessTemplate.Of(Business("""{"buttons":[{"kind":"url","text":"Pay","url":"https://ex\u0430mple.com/pay"}]}"""));

        Assert.IsNotNull(template);
        Assert.StartsWith("xn--", template.Buttons[0].Host!);
    }

    [TestMethod]
    public void Of_HasNoTemplateWithoutOne()
    {
        Assert.IsNull(BusinessTemplate.Of(Msg(1, 1000)));
        Assert.IsNull(BusinessTemplate.Of(Business("""{"title":" ","buttons":[{"kind":"reply","text":""}]}""")), "nothing to show");
        Assert.IsNull(BusinessTemplate.Of(Business("""{"title":"Hi"}""") with { Revoked = true }), "a deleted message shows only that");
        Assert.IsNull(BusinessTemplate.Of(Business("""{"title":"Hi"}""") with { Kind = MessageKind.Image }), "only a text keeps one");
    }
}
