using System;
using Microsoft.UI.Xaml;
using People.Core.Models;

namespace People.Helpers;

/// <summary>
/// Text for a media message's upload, for x:Bind in the chat's message template (UX-CHAT-32).
/// </summary>
public static class MediaUploadText
{
    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    /// <summary>"12.4 MB of 300 MB", or empty before the first byte count.</summary>
    public static string Size(long sentBytes, long totalBytes) =>
        totalBytes > 0
            ? string.Format(s_strings.Value.GetString("MediaUploadSize"),
                MessageContent.FormatSize(Math.Min(sentBytes, totalBytes)),
                MessageContent.FormatSize(totalBytes))
            : string.Empty;

    public static Visibility SizeVisibility(long totalBytes) =>
        totalBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
}
