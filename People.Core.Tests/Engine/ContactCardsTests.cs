using System.Text.Json;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>A shared contact's WhatsApp number (plan-09 C3c), with made-up cards (SEC-REL-03).</summary>
[TestClass]
public sealed class ContactCardsTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [TestMethod]
    public void OnlyNumber_TakesWhatsAppsNumberFromTheOneCard()
    {
        const string Card = "BEGIN:VCARD\nVERSION:3.0\nFN:Ana\nTEL;type=CELL;type=VOICE;waid=491111:+49 1111\nEND:VCARD";
        var one = Json($$"""[{"name":"Ana","vcard":{{JsonSerializer.Serialize(Card)}}}]""");

        Assert.AreEqual("491111", ContactCards.OnlyNumber(one));
        Assert.AreEqual("491111@s.whatsapp.net", ContactCards.Jid("491111"));
        Assert.AreEqual(1, ContactCards.Count(one));
    }

    [TestMethod]
    public void OnlyNumber_NoneWithoutWhatsApp_SeveralCardsOrNoCard()
    {
        var notOnWhatsApp = Json("""[{"name":"Ana","vcard":"BEGIN:VCARD\nTEL;type=CELL:+49 1111\nEND:VCARD"}]""");
        var two = Json("""[{"name":"Ana","vcard":"TEL;waid=491111:+49 1111"},{"name":"Ben","vcard":"TEL;waid=492222:+49 2222"}]""");

        Assert.IsNull(ContactCards.OnlyNumber(notOnWhatsApp), "no waid: the name only");
        Assert.IsNull(ContactCards.OnlyNumber(two), "several: no single photo or Message");
        Assert.AreEqual(2, ContactCards.Count(two));
        Assert.IsNull(ContactCards.OnlyNumber(null));
        Assert.AreEqual(0, ContactCards.Count(null));
        Assert.IsNull(ContactCards.OnlyNumber(Json("""[{"name":"Ana"}]""")));
        Assert.IsNull(ContactCards.Number("TEL;waid=12:+12"), "too short for a number");
        Assert.IsNull(ContactCards.Number("TEL;waid=1234567890123456:+1"), "longer than E.164 allows");
    }
}