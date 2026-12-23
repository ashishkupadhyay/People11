using System.Text.Json;
using System.Text.RegularExpressions;

namespace People.Core.Engine;

/// <summary>
/// A shared contact (vCard) message, as Android shows it (plan-09 C3c): the photo and "Message" need
/// the number WhatsApp put in the card. WhatsApp writes <c>waid=</c> in a number's TEL line when
/// that number is on WhatsApp; without it the card shows the name only. The card opens nothing on
/// its own (SEC-IPC-03).
/// </summary>
public static partial class ContactCards
{
    /// <summary>
    /// The WhatsApp number (digits only) of a message with exactly one contact, or null: several
    /// contacts, no card, or a number not on WhatsApp.
    /// </summary>
    public static string? OnlyNumber(JsonElement? details)
    {
        if (details is not { ValueKind: JsonValueKind.Array } cards || cards.GetArrayLength() != 1) return null;
        var card = cards[0];
        if (card.ValueKind != JsonValueKind.Object || !card.TryGetProperty("vcard", out var vcard) || vcard.ValueKind != JsonValueKind.String) return null;
        return Number(vcard.GetString());
    }

    /// <summary>How many contacts the message shares.</summary>
    public static int Count(JsonElement? details) => details is { ValueKind: JsonValueKind.Array } cards ? cards.GetArrayLength() : 0;

    /// <summary>The first WhatsApp number in <paramref name="vcard"/>, or null.</summary>
    public static string? Number(string? vcard)
    {
        if (string.IsNullOrEmpty(vcard) || vcard.Length > MaxCard) return null;
        try
        {
            var found = WaId().Match(vcard);
            return found.Success ? found.Groups[1].Value : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>The JID WhatsApp knows that number by.</summary>
    public static string Jid(string number) => number + "@s.whatsapp.net";

    /// <summary>A card with a photo of its own can be large; WhatsApp limits a message to well under this.</summary>
    private const int MaxCard = 256 * 1024;

    // E.164 allows at most 15 digits; WhatsApp's own numbers start at 6 or so.
    [GeneratedRegex(@"(?i)\bwaid=(\d{5,15})\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex WaId();
}