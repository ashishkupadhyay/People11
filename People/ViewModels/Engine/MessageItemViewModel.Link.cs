using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>A link's card in a bubble (UX-CHAT-31, UX-CHAT-99): its words, its site and where its picture goes.</summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>A link's preview, as the sender attached it (UX-CHAT-31).</summary>
    [ObservableProperty] public partial bool HasLink { get; private set; }

    [ObservableProperty] public partial string LinkTitle { get; private set; } = string.Empty;

    [ObservableProperty] public partial string LinkDescription { get; private set; } = string.Empty;

    /// <summary>The real host, shown in the preview and its tooltip (SEC-FILE-05).</summary>
    [ObservableProperty] public partial string LinkHost { get; private set; } = string.Empty;

    /// <summary>The site on the card, without "www." (D2 test); the tooltip and the name keep <see cref="LinkHost"/>.</summary>
    [ObservableProperty] public partial string LinkSite { get; private set; } = string.Empty;

    /// <summary>A video's page: a play mark on the card's picture across the top (D2 test).</summary>
    [ObservableProperty] public partial bool LinkPlays { get; private set; }

    [ObservableProperty] public partial string LinkName { get; private set; } = string.Empty;

    public Uri? LinkUri { get; private set; }

    [ObservableProperty] public partial bool HasLinkPicture { get; private set; }

    /// <summary>A large enough link picture goes across the top, as the phone has it (C3a test).</summary>
    [ObservableProperty] public partial bool LinkPictureOnTop { get; private set; }

    /// <summary>A small one goes beside the words.</summary>
    [ObservableProperty] public partial bool LinkPictureAside { get; private set; }

    [ObservableProperty] public partial double LinkPictureHeight { get; private set; } = LinkPictureHeightDefault;

    /// <summary>
    /// A link's picture across the top when it fills the card, as on Android: a larger preview, or a
    /// small picture wide enough; else the small picture beside the words (UX-CHAT-31). The larger
    /// preview's sides come with the message; the small one's are read from its JPEG header.
    /// </summary>
    private void PlaceLinkPicture()
    {
        var preview = Row is { } row && HasUsablePreview(row) ? row.Preview : null;
        var small = JpegSize.Read(Picture);
        var wide = HasLinkPicture && EngineMedia.IsWideCard(preview, small?.Width ?? 0, small?.Height ?? 0);
        LinkPictureOnTop = wide;
        LinkPictureAside = HasLinkPicture && Picture is not null && !wide;
        LinkPlays = wide && Row is { } shown && MessageText.Link(shown) is { Video: true };
        (double w, double h) = preview is { Width: > 0, Height: > 0 } ? (preview.Width.Value, preview.Height.Value)
            : small is { Width: > 0, Height: > 0 } s ? (s.Width, s.Height) : (0, 0);
        LinkPictureHeight = w > 0 ? Math.Round(PictureWidth * Math.Clamp(h / w, LinkWidestRatio, LinkTallestRatio)) : LinkPictureHeightDefault;
    }

    private void ShowLink(MessageRow row)
    {
        var link = MessageText.Link(row);
        HasLink = link is not null;
        LinkUri = link?.Link;
        HasLinkPicture = link is not null && (row.HasThumbnail || HasUsablePreview(row));
        LinkTitle = link?.Title ?? string.Empty;
        LinkDescription = link?.Description ?? string.Empty;
        LinkHost = link?.Host ?? string.Empty;
        LinkSite = EngineMedia.Site(LinkHost);
        LinkName = link is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, Text("EngineOpenLink"), LinkTitle.Length > 0 ? LinkTitle : LinkHost, LinkHost);
        PlaceLinkPicture();
        BubbleMaxWidth = IsVoice ? VoiceBubbleWidth : HasPicture || HasCard || HasLink ? CardBubbleWidth : BubbleWidth;
    }
}
