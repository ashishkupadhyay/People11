using People.Core.Helpers;
using People.Core.Models;

namespace People.Core.Tests;

/// <summary>The picture of a notification for a chat without a profile picture (UX-NOTIF-18).</summary>
[TestClass]
public class AvatarPlaceholderTests
{
    [TestMethod]
    [DataRow("Book Club 27", true, AvatarPlaceholder.GroupGlyph, true, DisplayName = "A group shows the people icon, not initials")]
    [DataRow("+1 555 0100", true, AvatarPlaceholder.GroupGlyph, true, DisplayName = "A group named like a number too")]
    [DataRow("Ana Silva", false, "AS", false, DisplayName = "A person shows initials")]
    [DataRow("+1 555 0100", false, AvatarPlaceholder.PersonGlyph, true, DisplayName = "An unsaved number shows the person icon")]
    public void ShowsWhatTheChatListShows(string title, bool isGroup, string text, bool isGlyph)
    {
        Assert.AreEqual((text, isGlyph), AvatarPlaceholder.For(title, isGroup));

        // The chat list leaves the initials empty for a group and lets PersonPicture draw its icon.
        var chat = new Chat { Title = title, IsGroup = isGroup };
        Assert.AreEqual(isGlyph ? string.Empty : text, chat.Initials);
        Assert.AreEqual(isGroup, chat.ShowGroupPlaceholder);
    }
}
