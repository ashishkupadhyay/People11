using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>
/// What a notification's picture shows for a chat without a profile picture, matching the chat
/// list's PersonPicture: the people icon for a group, initials for a person, and the person icon
/// when there are no initials, such as for an unsaved number (UX-NOTIF-18).
/// </summary>
public static class AvatarPlaceholder
{
    /// <summary>Segoe Fluent Icons, the glyphs PersonPicture uses itself.</summary>
    public const string GroupGlyph = "\uE716";
    public const string PersonGlyph = "\uE77B";

    public static (string Text, bool IsGlyph) For(string? title, bool isGroup)
    {
        if (isGroup) return (GroupGlyph, true);
        var initials = Chat.ExtractInitials(title);
        return string.IsNullOrEmpty(initials) ? (PersonGlyph, true) : (initials, false);
    }
}
