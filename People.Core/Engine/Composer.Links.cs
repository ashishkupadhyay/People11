using CommunityToolkit.Mvvm.ComponentModel;

namespace People.Core.Engine;

/// <summary>
/// A link's preview above the box (plan-09 D2, UX-CHAT-97): once the user typed or pasted an https
/// link and paused for <see cref="LinkPause"/>, its page is fetched (<see cref="ILinkPreviews"/>,
/// SEC-FILE-12), and the bar shows it with a close button. It goes with the text; a send waits at most
/// <see cref="LinkWait"/> for a fetch still running, then goes without it. A link in a draft as the
/// chat opens is not fetched until the user changes the text. Off in Settings: nothing is fetched.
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
        var cancel = new CancellationTokenSource();
        _linkCancel = cancel;
        _linkFetch = FetchLaterAsync(found, Chat, cancel.Token);
    }

    private async Task<SentLink?> FetchLaterAsync(string link, long chat, CancellationToken ct)
    {
        try
        {
            await Task.Delay(LinkPause, ct);
            // The fetch runs on the thread pool; the answer comes back here, to the UI thread.
            var preview = await Task.Run(() => Links!.FetchAsync(link, ct), ct);
            if (!ct.IsCancellationRequested && _linkAsked == link && Chat == chat) Link = preview;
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
    }

    /// <summary>
    /// The preview for <paramref name="text"/> as it is sent, and the bar goes. A fetch still running
    /// is left to finish for <see cref="LinkSentAsync"/>, which waits for it a moment.
    /// </summary>
    private Task<SentLink?>? TakeLink(string text)
    {
        Task<SentLink?>? taken = null;
        if (Link is { } shown && text.Contains(shown.Link, StringComparison.Ordinal)) taken = Task.FromResult<SentLink?>(shown);
        else if (_linkFetch is { } fetching && _linkAsked is { } asked && text.Contains(asked, StringComparison.Ordinal)) taken = fetching;
        // Taken: not stopped, only forgotten here.
        _linkCancel = null;
        _linkFetch = null;
        _linkAsked = null;
        _linkClosed = null;
        Link = null;
        return taken;
    }

    /// <summary>The taken preview, waiting at most <see cref="LinkWait"/>: sending never waits longer for it.</summary>
    private static async Task<SentLink?> LinkSentAsync(Task<SentLink?>? taken)
    {
        if (taken is null) return null;
        if (!taken.IsCompleted) await Task.WhenAny(taken, Task.Delay(LinkWait));
        return taken.IsCompletedSuccessfully ? taken.Result : null;
    }
}
