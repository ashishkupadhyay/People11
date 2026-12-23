namespace People.Core.Engine;

/// <summary>
/// WhatsApp's own accounts that come without a name (C3c retest, 2026-12-23: the phone calls them
/// "WhatsApp" and "Meta AI"; People showed "+0" and their number). One table, matched by the exact
/// address and never by a name, so nobody can pass as them by choosing one. The addresses are the
/// library's: <c>is_psa</c> (user 0 on the phone-number server) for WhatsApp's announcements, and
/// Meta AI's number among those <c>is_bot</c> counts as bots. Any other address keeps its number.
/// If WhatsApp moves one, its chat shows the number again, as before.
/// </summary>
public static class KnownAccounts
{
    public const string WhatsApp = "EngineAccountWhatsApp";
    public const string MetaAi = "EngineAccountMetaAi";

    /// <summary>The string key of the account's name, or <see langword="null"/> for anyone else.</summary>
    public static string? NameKey(string? jid) => jid switch
    {
        "0@s.whatsapp.net" => WhatsApp,
        "13135550002@s.whatsapp.net" => MetaAi,
        _ => null,
    };
}