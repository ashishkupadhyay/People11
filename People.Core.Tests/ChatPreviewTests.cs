using People.Core.Models;

namespace People.Core.Tests;

/// <summary>The chat list's last-message preview, split into sender, icon and text (2026-12-12).</summary>
[TestClass]
public sealed class ChatPreviewTests
{
    [TestMethod]
    public void OwnVideo_ShowsYouAndTheVideo()
    {
        var chat = new Chat { LastMessage = Video(outgoing: true) };

        Assert.AreEqual("You: ", chat.LastMessagePreviewPrefix);
        Assert.AreEqual(string.Empty, chat.LastMessagePreviewGlyph);
        Assert.AreEqual("🎥 Video", chat.LastMessagePreviewBody);
        Assert.AreEqual("You: 🎥 Video", chat.LastMessagePreview);
    }

    [TestMethod]
    public void OwnVideoDeletedForEveryone_ShowsTheDeletedIconAndText()
    {
        var msg = Video(outgoing: true);
        msg.Content = new MessageContent { Type = MessageContentType.Text, Text = "You deleted this message", IsRevoked = true };
        var chat = new Chat { LastMessage = msg };

        Assert.AreEqual("You: ", chat.LastMessagePreviewPrefix);
        Assert.AreEqual(" ", chat.LastMessagePreviewGlyph);
        Assert.AreEqual("You deleted this message", chat.LastMessagePreviewBody);
        Assert.AreEqual("You: You deleted this message", chat.LastMessagePreview);
    }

    [TestMethod]
    public void RevokedFlagAlone_StillShowsDeleted()
    {
        // A preview whose message is flagged deleted but still has its video content.
        var msg = Video(outgoing: false);
        msg.IsRevoked = true;
        var chat = new Chat { IsGroup = true, LastMessage = msg };

        Assert.AreEqual("Sam: ", chat.LastMessagePreviewPrefix);
        Assert.AreEqual("This message was deleted", chat.LastMessagePreviewBody);
        Assert.AreEqual(" ", chat.LastMessagePreviewGlyph);
    }

    [TestMethod]
    public void IncomingInADirectChat_HasNoPrefix()
    {
        var chat = new Chat { LastMessage = Video(outgoing: false) };

        Assert.AreEqual(string.Empty, chat.LastMessagePreviewPrefix);
        Assert.AreEqual("🎥 Video", chat.LastMessagePreview);
    }

    [TestMethod]
    public void NoMessage_IsEmpty()
    {
        var chat = new Chat();

        Assert.AreEqual(string.Empty, chat.LastMessagePreview);
        Assert.AreEqual(string.Empty, chat.LastMessagePreviewGlyph);
    }

    private static Message Video(bool outgoing) => new()
    {
        Id = "m",
        IsOutgoing = outgoing,
        SenderName = outgoing ? null : "Sam",
        Status = MessageStatus.Read,
        Content = new MessageContent { Type = MessageContentType.Video },
    };
}
