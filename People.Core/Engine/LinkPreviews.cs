using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using People.Core.Interfaces;

namespace People.Core.Engine;

/// <summary>A link's preview for the message box (D2): the page's words first, then a small JPEG (D2 test).</summary>
public interface ILinkPreviews
{
    /// <summary>The user's "Link previews" setting, on unless they turned it off.</summary>
    bool Enabled { get; }

    /// <summary>
    /// The page's words for <paramref name="link"/>, as <see cref="LinkPage.FirstLink"/> found it in the
    /// text: the bar shows them while the picture still comes. Null when the page can't be had within
    /// the limits or says nothing. Never throws.
    /// </summary>
    Task<LinkWords?> ReadAsync(string link, CancellationToken ct);

    /// <summary>The words with the page's picture; the words alone when it has none or it can't be had. Never throws.</summary>
    Task<SentLink> AddPictureAsync(LinkWords words, CancellationToken ct);
}

/// <summary>A page's words as the bar shows them first, and its picture's address, fetched next.</summary>
/// <param name="StartedMs">When the page was asked for (<see cref="Environment.TickCount64"/>): both steps share one time limit.</param>
public sealed record LinkWords(SentLink Shown, Uri? Picture, long StartedMs);

/// <summary>Makes the small JPEG of a link's picture (the app, with Windows' decoders).</summary>
public interface IThumbnailMaker
{
    /// <summary>A JPEG at most <paramref name="side"/> pixels on its longer side; null when it isn't a picture Windows reads.</summary>
    Task<byte[]?> MakeAsync(byte[] picture, int side, CancellationToken ct);
}

/// <summary>
/// Fetches a link's preview in People, as WhatsApp's own apps do on the sender's side (plan-09 D2,
/// SEC-FILE-12): only after the user typed or pasted the link, over https only, from public addresses
/// only (every address a name has is checked as the connection is made, so a name that points inside
/// the PC's network is refused), with no cookies, no proxy, no credentials, at most
/// <see cref="MaxRedirects"/> redirects, <see cref="MaxPage"/> of page and <see cref="MaxPicture"/> of
/// picture, all within <see cref="MaxTime"/>. Off the UI thread. Nothing of the link is logged.
/// </summary>
public sealed class LinkPreviews : ILinkPreviews, IDisposable
{
    public const string Setting = "LinkPreviews";
    internal const int MaxRedirects = 3;
    internal const int MaxPage = 512 * 1024;
    internal const int MaxPicture = 2 * 1024 * 1024;
    /// <summary>The core's limit for the small picture (<c>links.rs</c>).</summary>
    internal const int MaxThumbnail = 96 * 1024;
    internal const int ThumbnailSide = 300;
    /// <summary>The larger picture the phone shows across its card (D2 test), on its longer side, and its most bytes.</summary>
    internal const int PictureSide = 1024;
    internal const int MaxLargePicture = 512 * 1024;
    internal static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(8);

    /// <summary>A browser's, without anything of the user or the app: some sites give no tags to unknown clients.</summary>
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko)";

    private readonly HttpMessageInvoker _http;
    private readonly ISettingsService? _settings;
    private readonly IThumbnailMaker? _thumbnails;
    private readonly ILogger? _logger;

    public LinkPreviews(ISettingsService? settings = null, IThumbnailMaker? thumbnails = null, ILogger<LinkPreviews>? logger = null)
        : this(NewHandler(), settings, thumbnails, logger)
    {
    }

    /// <summary>For the tests: another handler, without the address check of the connection.</summary>
    internal LinkPreviews(HttpMessageHandler handler, ISettingsService? settings, IThumbnailMaker? thumbnails, ILogger? logger)
    {
        _http = new HttpMessageInvoker(handler, disposeHandler: true);
        _settings = settings;
        _thumbnails = thumbnails;
        _logger = logger;
    }

    public bool Enabled => _settings?.GetValue(Setting, true) ?? true;

    public async Task<LinkWords?> ReadAsync(string link, CancellationToken ct)
    {
        if (!Enabled || LinkPage.Fetchable(link) is not { } uri) return null;
        var started = Environment.TickCount64;
        using var limit = Limit(started, ct);
        try
        {
            if (await GetAsync(uri, page: true, limit.Token).ConfigureAwait(false) is not { } page) return null;
            var words = LinkPage.Read(page.Body, page.Charset, page.At);
            if (words.Title is null && words.Description is null) return null;
            return new LinkWords(new SentLink(link, words.Title, words.Description, null), _thumbnails is null ? null : words.Picture, started);
        }
        catch (Exception ex) when (Expected(ex))
        {
            _logger?.LogInformation("A link's preview couldn't be had: {Kind}", ex.GetType().Name);
            return null;
        }
    }

    public async Task<SentLink> AddPictureAsync(LinkWords words, CancellationToken ct)
    {
        if (words.Picture is not { } picture || _thumbnails is not { } maker) return words.Shown;
        using var limit = Limit(words.StartedMs, ct);
        try
        {
            if (await GetAsync(picture, page: false, limit.Token).ConfigureAwait(false) is not { } image)
            {
                _logger?.LogInformation("A link's picture wasn't had: refused or too large");
                return words.Shown;
            }
            var thumbnail = await maker.MakeAsync(image.Body, ThumbnailSide, limit.Token).ConfigureAwait(false);
            if (thumbnail is not { Length: > 0 and <= MaxThumbnail })
            {
                _logger?.LogInformation("A link's picture wasn't had: {Bytes} bytes Windows didn't make small", image.Body.Length);
                return words.Shown;
            }
            byte[]? large = null;
            (int Width, int Height)? sides = null;
            // Only a picture larger than the small one gives a larger one: one rule for every site.
            if (JpegSize.Read(thumbnail) is { } small && Math.Max(small.Width, small.Height) >= ThumbnailSide)
            {
                large = await maker.MakeAsync(image.Body, PictureSide, limit.Token).ConfigureAwait(false);
                sides = JpegSize.Read(large);
                if (large is not { Length: <= MaxLargePicture } || sides is null) (large, sides) = (null, null);
            }
            return words.Shown with { Thumbnail = thumbnail, Picture = large, PictureWidth = sides?.Width ?? 0, PictureHeight = sides?.Height ?? 0 };
        }
        catch (Exception ex) when (Expected(ex))
        {
            _logger?.LogInformation("A link's picture wasn't had: {Kind}", ex.GetType().Name);
            return words.Shown;
        }
    }

    /// <summary>The rest of <see cref="MaxTime"/> since <paramref name="startedMs"/>: the page and its picture share it.</summary>
    private static CancellationTokenSource Limit(long startedMs, CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(0, MaxTime.TotalMilliseconds - (Environment.TickCount64 - startedMs))));
        return limit;
    }

    private static bool Expected(Exception ex) => ex is HttpRequestException or OperationCanceledException or IOException or SocketException
        or InvalidOperationException or System.Text.RegularExpressions.RegexMatchTimeoutException or UriFormatException;

    private sealed record Got(byte[] Body, string? Charset, Uri At);

    /// <summary>A page or a picture, following at most <see cref="MaxRedirects"/> redirects, each to https.</summary>
    private async Task<Got?> GetAsync(Uri uri, bool page, CancellationToken ct)
    {
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!LinkPage.Fetchable(uri)) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri)
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd(page ? "text/html,application/xhtml+xml" : "image/jpeg,image/png,image/webp,image/gif");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (response.Headers.Location is not { } location) return null;
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                continue;
            }
            if (!response.IsSuccessStatusCode) return null;
            var type = response.Content.Headers.ContentType;
            if (!Wanted(type, page)) return null;
            if (!page && response.Content.Headers.ContentLength > MaxPicture) return null;
            var body = await ReadAsync(response.Content, page ? MaxPage : MaxPicture, cutOff: page, ct).ConfigureAwait(false);
            return body is null ? null : new Got(body, type?.CharSet, uri);
        }
        return null;
    }

    private static bool Wanted(MediaTypeHeaderValue? type, bool page) => type?.MediaType?.ToLowerInvariant() switch
    {
        "text/html" or "application/xhtml+xml" => page,
        "image/jpeg" or "image/png" or "image/webp" or "image/gif" => !page,
        _ => false,
    };

    /// <summary>
    /// At most <paramref name="most"/> bytes. A page longer than that is cut off there (the tags are in
    /// its head); a picture longer than that is refused.
    /// </summary>
    private static async Task<byte[]?> ReadAsync(HttpContent content, int most, bool cutOff, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[Math.Min(most + 1, 64 * 1024)];
        using var kept = new MemoryStream();
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;
            var room = most - (int)kept.Length;
            if (read > room)
            {
                if (!cutOff) return null;
                kept.Write(buffer, 0, room);
                break;
            }
            kept.Write(buffer, 0, read);
        }
        return kept.ToArray();
    }

    private static SocketsHttpHandler NewHandler() => new()
    {
        UseCookies = false,
        UseProxy = false,
        AllowAutoRedirect = false,
        Credentials = null,
        PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(4),
        ResponseDrainTimeout = TimeSpan.FromSeconds(1),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        MaxConnectionsPerServer = 2,
        MaxResponseHeadersLength = 64,
        ConnectCallback = ConnectAsync,
    };

    /// <summary>
    /// Connects only to a public address: every address of the name has to be one, so that a name
    /// pointing into the PC's network, or to the PC itself, is refused before anything is sent.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses.Length == 0 || !addresses.All(IsPublic)) throw new HttpRequestException("The link's address isn't public.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// An address on the internet: not this PC, its network, a carrier's shared range, a link-local,
    /// documentation, multicast or reserved one, in IPv4 or IPv6, also inside an IPv6 that carries an IPv4.
    /// </summary>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224
                || (b[0] == 100 && (b[1] & 0xC0) == 64)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                || (b[0] == 198 && (b[1] & 0xFE) == 18)
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                || (b[0] == 203 && b[1] == 0 && b[2] == 113));
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return false;
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6UniqueLocal || address.IsIPv6Teredo) return false;
        // NAT64 (64:ff9b::/96) and 6to4 (2002::/16) carry an IPv4: it decides.
        if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0) return IsPublic(new IPAddress(b.AsSpan(12, 4)));
        if (b[0] == 0x20 && b[1] == 0x02) return IsPublic(new IPAddress(b.AsSpan(2, 4)));
        // Documentation (2001:db8::/32).
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false;
        // Only global unicast, 2000::/3: not ::1, ::, nor the old IPv4-compatible ones.
        return (b[0] & 0xE0) == 0x20;
    }

    public void Dispose() => _http.Dispose();
}
