using System;
using People.Core.Helpers;
using People.Core.Models;

namespace People.Helpers;

/// <summary>
/// Text for a received file that WhatsApp and the sender's phone no longer have, for the page's
/// flyout (UX-CHAT-34). The choice of string is in <see cref="MediaDownloadStrings"/>.
/// </summary>
public static class MediaDownloadText
{
    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    public static string UnavailableTitle => s_strings.Value.GetString("MediaDownloadUnavailableTitle");

    /// <summary>"This photo is no longer available. Ask Sam to send it again." and its variants.</summary>
    public static string UnavailableText(Message message)
    {
        var strings = s_strings.Value;
        var kind = strings.GetString(MediaDownloadStrings.KindKey(message.Content?.Type ?? MessageContentType.Document));
        var name = message.SenderName?.Trim();
        var key = MediaDownloadStrings.UnavailableTextKey(message.IsOutgoing, message.IsGroupChat, !string.IsNullOrEmpty(name));
        return string.Format(strings.GetString(key), kind, name);
    }
}
