using CommunityToolkit.Mvvm.ComponentModel;

namespace People.Core.Engine;

/// <summary>
/// A link's preview above the box (plan-09 D2, UX-CHAT-97): once the user typed or pasted an https
/// link, the bar shows its placeholder (<see cref="LinkLoading"/>); after a pause of
/// <see cref="LinkPause"/> its page is fetched (<see cref="ILinkPreviews"/>, SEC-FILE-12). The bar then
/// shows the page's words while its picture still comes (<see cref="LinkPictureComing"/>), then the
/// picture; when no preview can be made, the bar goes. It goes with the text; a send waits at most
/// <see cref="LinkWait"/> for a fetch still running, then goes with what is there. A link in a draft as
/// the chat opens is not fetched until the user changes the text. Off in Settings: nothing is fetched.
/// </summary>
public sealed partial class Composer
{
    internal static TimeSpan LinkPause { get; set; } = TimeSpan.FromMilliseconds(600);
    internal static TimeSpan LinkWait { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Fetches link previews; none: no previews.</summary>
    public ILinkPreviews? Links { get; init; }

    /// <summary>The link the bar is for, shown or being fetched; null with none. UI thread.</summary>
    private string? _linkAsked;
    private Task<SentLink?>? _linkFetch;
    private CancellationTokenSource? _linkCancel;
    /// <summary>The link whose preview the user closed: not fetched again while it stays in the text.</summary>
    private string? _linkClosed;

    /// <summary>The bar's preview: the page's title, words and picture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLink), nameof(LinkHost))]
    public partial SentLink? Link { get; private set; }

    public bool HasLink => Link is not null;

    /// <summary>A link was found and its page is being read: the bar shows its placeholder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLinkBar), nameof(LinkShimmers))]
    public partial bool LinkLoading { get; private set; }

    /// <summary>The bar shows the page's words; its picture is still being fetched.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinkShimmers))]
    public partial bool LinkPictureComing { get; private set; }

    public bool ShowsLinkBar => LinkLoading || Link is not null;

    /// <summary>Something in the bar is still coming: its placeholder shimmers.</summary>
    public bool LinkShimmers => LinkLoading || LinkPictureComing;

    partial void OnLinkChanged(SentLink? value) => OnPropertyChanged(nameof(ShowsLinkBar));

    /// <summary>The site, as the bar's last line has it.</summary>
    public string LinkHost => Link is { } link && Uri.TryCreate(link.Link, UriKind.Absolute, out var uri) ? uri.IdnHost : string.Empty;

    /// <summary>The bar's close button: this link's preview doesn't go, and isn't fetched again.</summary>
    public void CloseLink()
    {
        _linkClosed = _linkAsked;
        DropLink();
    }

    /// <summary>The user changed the text: a new link's preview is fetched after a pause.</summary>
    private void LinkEdited()
    {
        string? found;
        try
        {
            found = Links is { Enabled: true } && CanWrite ? LinkPage.FirstLink(Text) : null;
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            found = null;
        }
        if (found is null)
        {
            DropLink();
            _linkClosed = null;
            return;
        }
        if (found == _linkAsked || found == _linkClosed) return;
        DropLink();
        _linkAsked = found;
        LinkLoading = true;
        var cancel = new CancellationTokenSource();
        _linkCancel = cancel;
        _linkFetch = FetchLaterAsync(found, Chat, cancel.Token);
    }

    private async Task<SentLink?> FetchLaterAsync(string link, long chat, CancellationToken ct)
    {
        try
        {
            await Task.Delay(LinkPause, ct);
            // The fetch runs on the thread pool; each answer comes back here, to the UI thread.
            var words = await Task.Run(() => Links!.ReadAsync(link, ct), ct);
            var current = !ct.IsCancellationRequested && _linkAsked == link && Chat == chat;
            if (words is null)
            {
                if (current) LinkLoading = false;
                return null;
            }
            if (current)
            {
                Link = words.Shown;
                LinkPictureComing = words.Picture is not null;
                LinkLoading = false;
            }
            if (words.Picture is null) return words.Shown;
            var preview = await Task.Run(() => Links!.AddPictureAsync(words, ct), ct);
            if (!ct.IsCancellationRequested && _linkAsked == link && Chat == chat)
            {
                Link = preview;
                LinkPictureComing = false;
            }
            return preview;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>No bar; a fetch still running is stopped.</summary>
    private void DropLink()
    {
        _linkCancel?.Cancel();
        _linkCancel = null;
        _linkFetch = null;
        _linkAsked = null;
        Link = null;
        LinkLoading = false;
        LinkPictureComing = false;
    }

    /// <summary>
    /// The preview for <paramref name="text"/> as it is sent, and the bar goes: what the bar shows, and
    /// a fetch still running, which is left to finish for <see cref="LinkSentAsync"/>.
    /// </summary>
    private (Task<SentLink?>? Fetching, SentLink? Shown) TakeLink(string text)
    {
        var shown = Link is { } link && text.Contains(link.Link, StringComparison.Ordinal) ? link : null;
        var fetching = _linkFetch is { IsCompleted: false } running && _linkAsked is { } asked && text.Contains(asked, StringComparison.Ordinal) ? running : null;
        // Taken: not stopped, only forgotten here.
        _linkCancel = null;
        _linkFetch = null;
        _linkAsked = null;
        _linkClosed = null;
        Link = null;
        LinkLoading = false;
        LinkPictureComing = false;
        return (fetching, shown);
    }

    /// <summary>
    /// The preview that goes: the fetch's, waiting at most <see cref="LinkWait"/> for it, else the words
    /// the bar showed. Sending never waits longer.
    /// </summary>
    private static async Task<SentLink?> LinkSentAsync((Task<SentLink?>? Fetching, SentLink? Shown) taken)
    {
        if (taken.Fetching is not { } fetching) return taken.Shown;
        if (!fetching.IsCompleted) await Task.WhenAny(fetching, Task.Delay(LinkWait));
        return fetching.IsCompletedSuccessfully && fetching.Result is { } done ? done : taken.Shown;
    }
}
