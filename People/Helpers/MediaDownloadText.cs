using System;
using People.Core.Helpers;
using People.Core.Models;

namespace People.Helpers;

/// <summary>
/// Text for the page's error bar after a download that needs telling (UX-CHAT-34): a file
/// WhatsApp and the phone no longer have, a phone that didn't answer, or a copy from the phone
/// that can't be opened. The choice of string is in <see cref="MediaDownloadStrings"/>.
/// </summary>
public static class MediaDownloadText
{
    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    public static string UnavailableTitle => s_strings.Value.GetString("MediaDownloadUnavailableTitle");

    /// <summary>"Your phone didn't respond. Make sure it's on and connected to the internet, then try again."</summary>
    public static string PhoneDidNotAnswerText => s_strings.Value.GetString("MediaDownloadPhoneDidNotAnswer");

    /// <summary>The error bar's text for a failure that gets one; null when the button coming back says enough.</summary>
    public static string? TextFor(Message message, MediaDownloadFailure failure) => failure switch
    {
        MediaDownloadFailure.Unavailable => UnavailableText(message),
        MediaDownloadFailure.PhoneDidNotAnswer => PhoneDidNotAnswerText,
        MediaDownloadFailure.CopyCantBeOpened => CopyCantBeOpenedText(message),
        _ => null,
    };

    /// <summary>"This photo can't be downloaded on this PC. You can still open it on your phone."</summary>
    public static string CopyCantBeOpenedText(Message message)
    {
        var strings = s_strings.Value;
        var kind = strings.GetString(MediaDownloadStrings.KindKey(message.Content?.Type ?? MessageContentType.Document));
        return string.Format(strings.GetString("MediaDownloadCopyCantBeOpened"), kind);
    }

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
