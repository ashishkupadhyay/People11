using System;
using People.Core.Models;

namespace People.Helpers;

/// <summary>
/// A message row's accessible name, "You: See you at 6, 10:42, read" (UX-A11Y-05), for x:Bind on
/// the root of the chat's message template. Without it a row's name comes from
/// <c>Message.ToString()</c> because the template holds several controls, and Narrator read
/// "People.Core.Models.Message" (2b retest 4, 2026-12-12).
/// </summary>
public static class MessageAccessibleName
{
    // UI Automation cuts a name at 2,048 characters; a long message is cut well before that.
    private const int MaxTextLength = 500;

    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    public static string For(
        bool isOutgoing, string? senderName, MessageContentType type, string? text, string? caption,
        string? fileName, bool isRevoked, string? time, MessageStatus status, MediaDownloadFailure downloadFailure)
    {
        var strings = s_strings.Value;
        var body = isRevoked
            ? strings.GetString(isOutgoing ? "MessageRowYouDeleted" : "MessageRowDeleted")
            : Body(type, text, caption, fileName);
        // The bubble's "Couldn't download" caption is part of its name (UX-CHAT-34, UX-A11Y-05).
        if (!isRevoked && People.Core.Helpers.MediaDownloadStrings.CaptionKey(downloadFailure) is { } failureKey)
        {
            body = string.Format(strings.GetString("MessageRowWithDownloadFailure"), body, strings.GetString(failureKey));
        }
        time ??= string.Empty;

        if (isOutgoing)
        {
            return string.Format(strings.GetString("MessageRowNameOutgoing"), body, time, StatusText(status));
        }
        return string.IsNullOrWhiteSpace(senderName)
            ? string.Format(strings.GetString("MessageRowNameIncoming"), body, time)
            : string.Format(strings.GetString("MessageRowNameIncomingNamed"), senderName.Trim(), body, time);
    }

    private static string Body(MessageContentType type, string? text, string? caption, string? fileName)
    {
        var strings = s_strings.Value;
        string? kind = type switch
        {
            MessageContentType.Image => strings.GetString("MessageRowPhoto"),
            MessageContentType.Video => strings.GetString("MessageRowVideo"),
            MessageContentType.Audio => strings.GetString("MessageRowAudio"),
            MessageContentType.Document => strings.GetString("MessageRowDocument"),
            MessageContentType.Location => strings.GetString("MessageRowLocation"),
            _ => null,
        };
        // A file is known by its name; a photo or video by its caption.
        var detail = type == MessageContentType.Document
            ? (string.IsNullOrWhiteSpace(caption) ? fileName : caption)
            : (kind == null ? text : (string.IsNullOrWhiteSpace(caption) ? text : caption));
        detail = Shorten(detail);

        if (kind == null) return detail;
        return string.IsNullOrEmpty(detail)
            ? kind
            : string.Format(strings.GetString("MessageRowMediaWithText"), kind, detail);
    }

    private static string StatusText(MessageStatus status) => s_strings.Value.GetString(status switch
    {
        MessageStatus.Sending => "MessageRowStatusSending",
        MessageStatus.Sent => "MessageRowStatusSent",
        MessageStatus.Delivered => "MessageRowStatusDelivered",
        MessageStatus.Read => "MessageRowStatusRead",
        _ => "MessageRowStatusNotSent",
    });

    private static string Shorten(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Length <= MaxTextLength ? trimmed : trimmed[..MaxTextLength] + "…";
    }
}
