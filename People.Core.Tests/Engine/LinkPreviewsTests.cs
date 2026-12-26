using System.Net;
using System.Text;
using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>Link previews' fetch and page reading (plan-09 D2, SEC-FILE-12), with made-up pages and no network.</summary>
[TestClass]
public sealed class LinkPreviewsTests
{
    private const string Page = """
        <html><head><meta charset="utf-8"><title>Plain title</title>
        <meta property="og:title" content="Made up &amp; title">
        <meta content='Made up words' property='og:description'>
        <meta property="og:image" content="/picture.jpg">
        </head><body><meta property="og:title" content="not this"></body></html>
        """;

    /// <summary>Answers by address, as a made-up web; counts what was asked.</summary>
    private sealed class Web : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Pages { get; } = [];
        public List<string> Asked { get; } = [];
        public bool SawCookie { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.ToString());
            SawCookie |= request.Headers.Contains("Cookie");
            return Task.FromResult(Pages.TryGetValue(request.RequestUri.ToString(), out var page) ? page() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class Pictures : IThumbnailMaker
    {
        public Task<byte[]?> MakeAsync(byte[] picture, int side, CancellationToken ct) => Task.FromResult<byte[]?>([0xFF, 0xD8, 0xFF, (byte)picture.Length]);
    }

    private static HttpResponseMessage Html(string html, string type = "text/html") =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(html)) { Headers = { { "Content-Type", type } } } };

    /// <summary>Both steps, as the message box takes them: the words, then the picture.</summary>
    private static async Task<SentLink?> FetchAsync(LinkPreviews previews, string link) =>
        await previews.ReadAsync(link, CancellationToken.None) is { } words ? await previews.AddPictureAsync(words, CancellationToken.None) : null;

    private static HttpResponseMessage Moved(string to) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };

    private static HttpResponseMessage Picture(int bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[bytes]) { Headers = { { "Content-Type", "image/jpeg" } } } };

    [TestMethod]
    public void FirstLink_FindsAnHttpsLinkAsWritten()
    {
        Assert.AreEqual("https://example.com/a_(b)", LinkPage.FirstLink("see https://example.com/a_(b)."));
        Assert.AreEqual("https://example.com/x", LinkPage.FirstLink("(https://example.com/x), then"));
        Assert.IsNull(LinkPage.FirstLink("http://example.com and www.example.com"), "https only");
        Assert.IsNull(LinkPage.FirstLink("https://user:secret@example.com/"), "no user names");
        Assert.IsNull(LinkPage.FirstLink("https://example.com:8443/"), "port 443 only");
    }

    [TestMethod]
    public void Read_TakesOpenGraphFromTheHead()
    {
        var words = LinkPage.Read(Encoding.UTF8.GetBytes(Page), null, new Uri("https://example.com/a"));
        Assert.AreEqual("Made up & title", words.Title);
        Assert.AreEqual("Made up words", words.Description);
        Assert.AreEqual(new Uri("https://example.com/picture.jpg"), words.Picture);
        var plain = LinkPage.Read(Encoding.UTF8.GetBytes("<title>  Only\n a   title </title>"), null, new Uri("https://example.com/"));
        Assert.AreEqual("Only a title", plain.Title);
        Assert.IsNull(plain.Picture);
    }

    [TestMethod]
    [DataRow("127.0.0.1")]
    [DataRow("10.1.2.3")]
    [DataRow("172.20.0.1")]
    [DataRow("192.168.1.1")]
    [DataRow("169.254.169.254")]
    [DataRow("100.64.0.1")]
    [DataRow("0.0.0.0")]
    [DataRow("224.0.0.1")]
    [DataRow("::1")]
    [DataRow("::")]
    [DataRow("fe80::1")]
    [DataRow("fd00::1")]
    [DataRow("::ffff:192.168.1.1")]
    [DataRow("64:ff9b::a00:1")]
    [DataRow("2002:c0a8:101::1")]
    [DataRow("2001:db8::1")]
    public void IsPublic_RefusesThePcAndItsNetwork(string address) =>
        Assert.IsFalse(LinkPreviews.IsPublic(IPAddress.Parse(address)), address);

    [TestMethod]
    [DataRow("93.184.215.14")]
    [DataRow("8.8.8.8")]
    [DataRow("2606:4700::1111")]
    [DataRow("::ffff:8.8.8.8")]
    public void IsPublic_TakesInternetAddresses(string address) =>
        Assert.IsTrue(LinkPreviews.IsPublic(IPAddress.Parse(address)), address);

    [TestMethod]
    public async Task FetchAsync_FollowsHttpsRedirectsAndMakesThePicture()
    {
        var web = new Web();
        web.Pages["https://example.com/a"] = () => Moved("/b");
        web.Pages["https://example.com/b"] = () => Html(Page, "text/html; charset=utf-8");
        web.Pages["https://example.com/picture.jpg"] = () => Picture(42);
        using var previews = new LinkPreviews(web, null, new Pictures(), null);

        var link = await FetchAsync(previews, "https://example.com/a");

        Assert.IsNotNull(link);
        Assert.AreEqual("https://example.com/a", link.Link, "the link as written, not where it went");
        Assert.AreEqual("Made up & title", link.Title);
        CollectionAssert.AreEqual(new byte[] { 0xFF, 0xD8, 0xFF, 42 }, link.Thumbnail);
        Assert.IsFalse(web.SawCookie);
    }

    [TestMethod]
    public async Task FetchAsync_RefusesPlainHttpTooManyRedirectsAndOtherTypes()
    {
        var web = new Web();
        web.Pages["https://example.com/down"] = () => Moved("http://example.com/");
        for (var i = 0; i < 6; i++)
        {
            var next = i + 1;
            web.Pages[$"https://example.com/r{i}"] = () => Moved($"https://example.com/r{next}");
        }
        web.Pages["https://example.com/r6"] = () => Html(Page);
        web.Pages["https://example.com/file"] = () => Html(Page, "application/octet-stream");
        using var previews = new LinkPreviews(web, null, null, null);

        Assert.IsNull(await FetchAsync(previews, "https://example.com/down"), "to plain http");
        Assert.IsNull(await FetchAsync(previews, "https://example.com/r0"), "more than three redirects");
        Assert.DoesNotContain("https://example.com/r5", web.Asked, "it stopped after three");
        Assert.IsNull(await FetchAsync(previews, "https://example.com/file"), "not a page");
        Assert.DoesNotContain("http://example.com/", web.Asked);
    }

    [TestMethod]
    public async Task FetchAsync_ALargePictureGoesWithoutItAndTheSettingStopsIt()
    {
        var web = new Web();
        web.Pages["https://example.com/a"] = () => Html(Page);
        web.Pages["https://example.com/picture.jpg"] = () => Picture(LinkPreviews.MaxPicture + 1);
        using var previews = new LinkPreviews(web, null, new Pictures(), null);
        var link = await FetchAsync(previews, "https://example.com/a");
        Assert.IsNotNull(link);
        Assert.IsNull(link.Thumbnail, "over the limit: the words go alone");

        var settings = new FakeSettings();
        settings.SetValue(LinkPreviews.Setting, false);
        using var off = new LinkPreviews(web, settings, null, null);
        web.Asked.Clear();
        Assert.IsNull(await FetchAsync(off, "https://example.com/a"));
        Assert.IsEmpty(web.Asked, "nothing is fetched while it is off");
    }
}
