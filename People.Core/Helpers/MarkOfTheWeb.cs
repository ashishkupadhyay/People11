namespace People.Core.Helpers;

/// <summary>
/// Writes Mark-of-the-Web (the <c>Zone.Identifier</c> stream with ZoneId=3, "Internet") on
/// files that came from the network, so Windows SmartScreen, Office Protected View and other
/// apps treat them as untrusted (SEC-FILE-01).
/// </summary>
/// <remarks>
/// Stopgap from plan-01 §1. The target is <c>IAttachmentExecute</c>, which also runs
/// attachment policy and the antivirus scan. On volumes without alternate data streams
/// (FAT32, exFAT, some network shares) the mark can't be stored and <see cref="Apply"/>
/// returns false.
/// </remarks>
public static class MarkOfTheWeb
{
    private const string StreamSuffix = ":Zone.Identifier";
    private const string InternetZone = "[ZoneTransfer]\r\nZoneId=3\r\n";

    /// <summary>Marks <paramref name="path"/> as downloaded from the Internet zone.</summary>
    public static bool Apply(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            File.WriteAllText(path + StreamSuffix, InternetZone);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>True when the file carries a Zone.Identifier stream with ZoneId 3 or 4.</summary>
    public static bool IsMarked(string path)
    {
        try
        {
            var text = File.ReadAllText(path + StreamSuffix);
            return text.Contains("ZoneId=3", StringComparison.Ordinal)
                || text.Contains("ZoneId=4", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
