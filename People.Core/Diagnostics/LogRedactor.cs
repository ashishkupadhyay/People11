using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace People.Core.Diagnostics;

/// <summary>
/// Removes personal data from log lines before they reach disk (plan-01 §4; SEC-LOG-01,
/// SEC-LOG-03, SEC-LOG-06).
/// </summary>
/// <remarks>
/// <para>Identifiers (JIDs, chat IDs, phone numbers) become a keyed hash, so lines about the same
/// chat can still be correlated without showing who it is. The key is random per install and
/// stored by the app (SEC-LOG-04); a plain hash of a phone number could be reversed by trying
/// every number.</para>
/// <para>Content (message text, captions, file names, paths) is erased.</para>
/// <para>Message-template parameters are classified by name (<c>{ChatId}</c> is hashed,
/// <c>{FileName}</c> is erased). Everything else, including exception messages, goes through a
/// pattern scrubber as a backstop. The long-term target is source-generated
/// <c>[LoggerMessage]</c> methods with data classification attributes (plan-08).</para>
/// </remarks>
public sealed partial class LogRedactor
{
    public const string ErasedValue = "[redacted]";
    public const string ErasedPath = "[path]";

    private readonly byte[] _key;

    public LogRedactor(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < 16) throw new ArgumentException("The HMAC key must be at least 16 bytes.", nameof(key));
        _key = (byte[])key.Clone();
    }

    /// <summary>Creates a redactor with a fresh random key (for tests or when no stored key is available).</summary>
    public static LogRedactor CreateEphemeral() => new(RandomNumberGenerator.GetBytes(32));

    /// <summary>Returns a short keyed hash such as <c>id:3f9a0c1b2d4e</c>. Equal identifiers give equal hashes.</summary>
    public string HashIdentifier(string value)
    {
        var normalized = value.Trim();
        if (normalized.StartsWith("wa_", StringComparison.OrdinalIgnoreCase)) normalized = normalized[3..];
        normalized = normalized.ToLowerInvariant();

        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(normalized), mac);
        return "id:" + Convert.ToHexStringLower(mac[..6]);
    }

    /// <summary>Redacts one message-template parameter based on its name.</summary>
    public string RedactParameter(string name, object? value)
    {
        if (value is null) return "(null)";

        switch (Classify(name))
        {
            case ParameterKind.Identifier:
                var id = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                return id.Length == 0 ? string.Empty : HashIdentifier(id);
            case ParameterKind.Content:
                return ErasedValue;
            default:
                if (value is Exception ex) return FormatException(ex);
                var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                return ScrubText(text);
        }
    }

    /// <summary>
    /// Backstop for free text: hashes JIDs and long digit runs (phone numbers), and erases
    /// Windows paths, which can hold the user name and received file names.
    /// </summary>
    public string ScrubText(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        text = JidPattern().Replace(text, m => HashIdentifier(m.Value));
        text = QuotedPathPattern().Replace(text, m => m.Value[0] + ErasedPath + m.Value[^1]);
        text = PathPattern().Replace(text, ErasedPath);
        text = PhonePattern().Replace(text, m => HashIdentifier(m.Value.TrimStart('+')));
        return text;
    }

    /// <summary>
    /// Formats an exception for a log or crash file (SEC-LOG-06): type, HResult, scrubbed message
    /// and the stack trace, for the whole inner-exception chain. Never uses <c>ex.ToString()</c>,
    /// whose message parts can carry chat IDs, file names or message fragments.
    /// </summary>
    public string FormatException(Exception exception)
    {
        var sb = new StringBuilder();
        var depth = 0;
        for (var ex = exception; ex is not null && depth < 8; ex = ex.InnerException, depth++)
        {
            if (depth > 0) sb.AppendLine().Append(" ---> ");
            sb.Append(ex.GetType().FullName)
              .Append(" (HResult 0x").Append(ex.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)).Append("): ")
              .Append(ScrubText(ex.Message));
            if (ex is AggregateException agg && agg.InnerExceptions.Count > 1)
            {
                sb.Append(" [").Append(agg.InnerExceptions.Count).Append(" inner exceptions; first shown]");
            }
            if (!string.IsNullOrEmpty(ex.StackTrace))
            {
                // Stack frames hold only code locations (method names, source files of the build),
                // never runtime data, so they are kept as they are.
                sb.AppendLine().Append(ex.StackTrace);
            }
        }
        return sb.ToString();
    }

    private enum ParameterKind { Other, Identifier, Content }

    private static ParameterKind Classify(string name)
    {
        var n = name.TrimStart('@').ToLowerInvariant();
        if (n is "id" or "jid" or "chatid" or "chat" or "senderid" or "sender" or "participant"
            or "participantid" or "userid" or "user" or "contactid" or "phone" or "phonenumber"
            or "number" or "recipient" or "recipientid" or "groupid" or "lid" or "pn"
            || n.EndsWith("jid", StringComparison.Ordinal)
            || n.EndsWith("chatid", StringComparison.Ordinal)
            || n.EndsWith("phone", StringComparison.Ordinal))
        {
            return ParameterKind.Identifier;
        }

        if (n is "text" or "body" or "caption" or "content" or "preview" or "quote" or "quotedtext"
            or "filename" or "file" or "name" or "displayname" or "pushname" or "title" or "subject"
            or "path" or "dbpath" or "filepath" or "localpath" or "url" or "uri" or "query"
            or "emoji" or "reaction" or "description" or "qr" or "qrcode"
            || n.EndsWith("path", StringComparison.Ordinal)
            || n.EndsWith("name", StringComparison.Ordinal)
            || n.EndsWith("text", StringComparison.Ordinal))
        {
            return ParameterKind.Content;
        }

        return ParameterKind.Other;
    }

    // user@server JIDs, with an optional wa_ prefix and :device suffix.
    [GeneratedRegex(@"(?:wa_)?[\w.+\-]+(?::\d+)?@(?:s\.whatsapp\.net|g\.us|lid|c\.us|broadcast|newsletter|call|bot)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JidPattern();

    // 'C:\...' or "C:\..." or '\\server\share\...' (quoted, may contain spaces).
    [GeneratedRegex(@"(['""])(?:[A-Za-z]:\\|\\\\)[^'""\r\n]*\1", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedPathPattern();

    // Unquoted drive or UNC paths up to the next whitespace or quote.
    [GeneratedRegex(@"(?:\b[A-Za-z]:\\|\\\\[\w.$-]+\\)[^\s'""<>|]*", RegexOptions.CultureInvariant)]
    private static partial Regex PathPattern();

    // 8 to 15 digits standing alone (phone numbers in E.164 or national form).
    [GeneratedRegex(@"(?<![\w.:])\+?\d{8,15}(?![\w.])", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}
