using People.Core.Engine;

namespace People.Helpers;

/// <summary>
/// The icon before a chat row's preview, as the phone shows one before "Photo", "Video" or a voice
/// note's length (UX-CHAT-62). A <c>FontIcon</c> loaded only for such a preview, so a text preview
/// costs nothing more, and placed by eye on the text's line (C3c retest: as a run of the symbol font
/// it sat too high). Narrator reads the row's own name (UX-A11Y-04).
/// </summary>
public static class EnginePreviewGlyph
{
    /// <summary>The glyph, or empty for text and kinds without an icon.</summary>
    public static string Of(MessageKind kind) => kind switch
    {
        MessageKind.Image => "\uE722",          // Camera
        MessageKind.Video or MessageKind.VideoNote or MessageKind.Gif => "\uE714", // Video
        MessageKind.Voice => "\uE720",          // Microphone
        MessageKind.Audio => "\uE8D6",          // Audio
        MessageKind.Document => "\uE8A5",       // Document
        MessageKind.Sticker => "\uE76E",        // Emoji2
        MessageKind.Location or MessageKind.LiveLocation => "\uE707", // MapPin
        MessageKind.Contacts => "\uE77B",       // Contact
        MessageKind.Poll => "\uE9D5",           // CheckList
        MessageKind.Event => "\uE787",          // Calendar
        MessageKind.System => "\uE717",         // Phone: a call is the one notice a preview can be (UX-CHAT-70)
        _ => string.Empty,
    };

    public static bool Has(MessageKind kind) => Of(kind).Length > 0;

    /// <summary>"You:" without the space the format ends with: the icon or the words keep their own gap.</summary>
    public static string Sender(string sender) => sender.TrimEnd();
}