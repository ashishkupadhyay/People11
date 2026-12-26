using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace People.Core.Engine;

/// <summary>A page's title, description and picture, as its Open Graph tags or its head give them (D2).</summary>
public sealed record LinkPageWords(string? Title, string? Description, Uri? Picture);

/// <summary>
/// Finds the link a text's preview is for, and reads a page's words (plan-09 D2, SEC-FILE-12). Pure
/// text work with bounded regexes: nothing here goes on the network.
/// </summary>
public static partial class LinkPage
{
    private const int MaxTitle = 200;
    private const int MaxDescription = 300;
    private const int MaxLink = 2048;

    /// <summary>
    /// The first https link in <paramref name="text"/>, as it is written there, without the full stop or
    /// bracket after it; null when there is none. Plain http and links without a scheme get no preview:
    /// the fetch goes over https only (SEC-FILE-12).
    /// </summary>
    public static string? FirstLink(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("https://", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (Match match in LinkPattern().Matches(text))
        {
            var link = Trim(match.Value);
            if (link.Length <= MaxLink && Fetchable(link) is not null) return link;
        }
        return null;
    }

    /// <summary>The link as an address the fetch may ask: https, a name, no user name or password, port 443.</summary>
    public static Uri? Fetchable(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && Fetchable(uri) ? uri : null;

    public static bool Fetchable(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IdnHost.Length > 0
        && uri.UserInfo.Length == 0
        && uri.Port == 443
        && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;

    /// <summary>Drops what ends a sentence after a link, and a closing bracket the link didn't open.</summary>
    private static string Trim(string link)
    {
        while (link.Length > 0)
        {
            var last = link[^1];
            if (".,;:!?'\"".Contains(last)) link = link[..^1];
            else if (last == ')' && link.Count(c => c == '(') < link.Count(c => c == ')')) link = link[..^1];
            else if (last is ']' or '}' or '>') link = link[..^1];
            else break;
        }
        return link;
    }

    /// <summary>
    /// The words of the page in <paramref name="body"/>, read at <paramref name="at"/> (after its
    /// redirects): Open Graph first, then Twitter's tags, then the title and description of the head.
    /// </summary>
    public static LinkPageWords Read(byte[] body, string? charset, Uri at)
    {
        var html = Decode(body, charset);
        var end = html.IndexOf("</head", StringComparison.OrdinalIgnoreCase);
        if (end > 0) html = html[..end];

        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match meta in MetaPattern().Matches(html))
        {
            string? key = null, content = null;
            foreach (Match attribute in AttributePattern().Matches(meta.Value))
            {
                var name = attribute.Groups["name"].Value;
                var value = attribute.Groups["v1"].Success ? attribute.Groups["v1"].Value
                    : attribute.Groups["v2"].Success ? attribute.Groups["v2"].Value : attribute.Groups["v3"].Value;
                if (name.Equals("property", StringComparison.OrdinalIgnoreCase) || name.Equals("name", StringComparison.OrdinalIgnoreCase)) key ??= value;
                else if (name.Equals("content", StringComparison.OrdinalIgnoreCase)) content = value;
            }
            if (key is not null && content is not null) tags.TryAdd(key.Trim(), content);
        }

        var title = Words(tags.GetValueOrDefault("og:title") ?? tags.GetValueOrDefault("twitter:title")
            ?? (TitlePattern().Match(html) is { Success: true } found ? found.Groups["title"].Value : null), MaxTitle);
        var description = Words(tags.GetValueOrDefault("og:description") ?? tags.GetValueOrDefault("twitter:description")
            ?? tags.GetValueOrDefault("description"), MaxDescription);
        var picture = (tags.GetValueOrDefault("og:image:secure_url") ?? tags.GetValueOrDefault("og:image") ?? tags.GetValueOrDefault("twitter:image")) is { } image
            && Uri.TryCreate(at, WebUtility.HtmlDecode(image.Trim()), out var pictureUri) && Fetchable(pictureUri)
                ? pictureUri
                : null;
        return new LinkPageWords(title, description, picture);
    }

    /// <summary>One line of plain words, clipped: entities decoded, tags and runs of spaces gone.</summary>
    private static string? Words(string? text, int most)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = WebUtility.HtmlDecode(TagPattern().Replace(text, " "));
        var words = string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(c => !char.IsControl(c));
        var line = new string([.. words]);
        if (line.Length == 0) return null;
        return line.Length <= most ? line : string.Concat(line.AsSpan(0, most - 1).TrimEnd(), "…");
    }

    private static string Decode(byte[] body, string? charset)
    {
        var name = charset;
        if (name is null && CharsetPattern().Match(Encoding.ASCII.GetString(body, 0, Math.Min(body.Length, 2048))) is { Success: true } meta)
        {
            name = meta.Groups["charset"].Value;
        }
        Encoding encoding;
        try
        {
            encoding = string.IsNullOrWhiteSpace(name) ? Encoding.UTF8 : Encoding.GetEncoding(name.Trim().Trim('"', '\''));
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }
        return encoding.GetString(body);
    }

    // Every pattern has a time limit: a page is someone else's text (SEC-FILE-12).
    [GeneratedRegex(@"https://[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"<meta\b[^>]{0,2000}>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex MetaPattern();

    [GeneratedRegex(@"(?<name>[a-zA-Z][\w:-]{0,40})\s*=\s*(?:""(?<v1>[^""]*)""|'(?<v2>[^']*)'|(?<v3>[^\s""'>]+))", RegexOptions.CultureInvariant, 100)]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"<title\b[^>]{0,200}>(?<title>[^<]{0,1000})</title", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex TitlePattern();

    [GeneratedRegex(@"<[^>]{0,500}>", RegexOptions.CultureInvariant, 100)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"<meta[^>]{0,200}charset\s*=\s*[""']?(?<charset>[\w-]{1,40})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex CharsetPattern();
}
