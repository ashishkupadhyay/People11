using People.Core.Engine;

namespace People.Helpers;

/// <summary>
/// The icon before a chat row's preview, as the phone shows one before "Photo", "Video" or a voice
/// note's length (UX-CHAT-62), for <c>x:Bind</c> in a <c>Run</c> with the symbol font. Text, not an
/// element, so a row costs nothing more; Narrator reads the row's own name (UX-A11Y-04).
/// </summary>
public static class EnginePreviewGlyph
{
    /// <summary>The glyph and a space, or empty for text and kinds without an icon.</summary>
    public static string Of(MessageKind kind) => kind switch
    {
        MessageKind.Image => "\uE722 ",          // Camera
        MessageKind.Video or MessageKind.VideoNote or MessageKind.Gif => "\uE714 ", // Video
        MessageKind.Voice => "\uE720 ",          // Microphone
        MessageKind.Audio => "\uE8D6 ",          // Audio
        MessageKind.Document => "\uE8A5 ",       // Document
        MessageKind.Sticker => "\uE76E ",        // Emoji2
        MessageKind.Location or MessageKind.LiveLocation => "\uE707 ", // MapPin
        MessageKind.Contacts => "\uE77B ",       // Contact
        MessageKind.Poll => "\uE9D5 ",           // CheckList
        MessageKind.Event => "\uE787 ",          // Calendar
        _ => string.Empty,
    };
}