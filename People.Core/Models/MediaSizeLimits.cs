using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace People.Core.Models;

/// <summary>
/// A network's size limits for attachments, in bytes (UX-CHAT-33). A photo, video or voice note
/// over its limit can still go as a document, up to <see cref="DocumentBytes"/>.
/// </summary>
public sealed record MediaSizeLimits(long ImageBytes, long VideoBytes, long AudioBytes, long DocumentBytes)
{
    /// <summary>The limit for content of <paramref name="type"/>; anything that isn't a photo, video or audio counts as a document.</summary>
    public long ForType(MessageContentType type) => type switch
    {
        MessageContentType.Image => ImageBytes,
        MessageContentType.Video => VideoBytes,
        MessageContentType.Audio => AudioBytes,
        _ => DocumentBytes,
    };

    /// <summary>Whether a file of <paramref name="sizeBytes"/> sent as <paramref name="type"/> fits.</summary>
    public AttachmentSizeCheck Check(MessageContentType type, long sizeBytes)
    {
        if (sizeBytes > DocumentBytes) return AttachmentSizeCheck.TooLarge;
        if (sizeBytes > ForType(type)) return AttachmentSizeCheck.SendAsDocument;
        return AttachmentSizeCheck.Fits;
    }

    /// <summary>
    /// Parses limits sent by a bridge as JSON <c>{ "image", "video", "audio", "document" }</c> in
    /// bytes. Every value must be a positive whole number, the document limit no larger than
    /// <paramref name="maxDocumentBytes"/> and no media limit above the document limit (SEC-FFI-02);
    /// anything else is rejected.
    /// </summary>
    public static bool TryParse(string? json, long maxDocumentBytes, [NotNullWhen(true)] out MediaSizeLimits? limits)
    {
        limits = null;
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (!ReadPositive(root, "image", out var image) || !ReadPositive(root, "video", out var video)
                || !ReadPositive(root, "audio", out var audio) || !ReadPositive(root, "document", out var document))
            {
                return false;
            }
            if (document > maxDocumentBytes || image > document || video > document || audio > document)
            {
                return false;
            }
            limits = new MediaSizeLimits(image, video, audio, document);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }

        static bool ReadPositive(JsonElement root, string name, out long value)
        {
            value = 0;
            return root.TryGetProperty(name, out var e)
                && e.ValueKind == JsonValueKind.Number
                && e.TryGetInt64(out value)
                && value > 0;
        }
    }

    /// <summary>A size for people to read, such as "64 MB" or "2.4 GB" (binary units, as WhatsApp counts them).</summary>
    public static string FormatSize(long bytes, IFormatProvider? culture = null)
    {
        const double Kib = 1024, Mib = Kib * 1024, Gib = Mib * 1024;
        culture ??= System.Globalization.CultureInfo.CurrentCulture;
        return bytes switch
        {
            >= (long)Gib => string.Format(culture, "{0:0.#} GB", bytes / Gib),
            >= (long)Mib => string.Format(culture, "{0:0.#} MB", bytes / Mib),
            >= (long)Kib => string.Format(culture, "{0:0} KB", bytes / Kib),
            _ => string.Format(culture, "{0} bytes", bytes),
        };
    }
}

/// <summary>The outcome of checking an attachment against <see cref="MediaSizeLimits"/>.</summary>
public enum AttachmentSizeCheck
{
    /// <summary>The file can be sent as the type the user picked.</summary>
    Fits,
    /// <summary>Over the limit for its media type but within the document limit: ask to send it as a document.</summary>
    SendAsDocument,
    /// <summary>Over the document limit: it can't be sent at all.</summary>
    TooLarge,
}
