using CommunityToolkit.Mvvm.ComponentModel;

namespace People.Core.Models;

public partial class Chat : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _platformId = string.Empty;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastMessagePreview))]
    [NotifyPropertyChangedFor(nameof(LastMessagePreviewPrefix))]
    [NotifyPropertyChangedFor(nameof(ShowGroupPlaceholder))]
    private bool _isGroup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGroupPlaceholder))]
    private string? _pictureUrl;

    [ObservableProperty]
    private int _unreadCount;

    [ObservableProperty]
    private DateTimeOffset _lastMessageTime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastMessagePreview))]
    private Message? _lastMessage;

    public bool ShowGroupPlaceholder => IsGroup && string.IsNullOrEmpty(PictureUrl);

    public void RefreshLastMessagePreview()
    {
        OnPropertyChanged(nameof(LastMessagePreview));
        OnPropertyChanged(nameof(LastMessagePreviewPrefix));
        OnPropertyChanged(nameof(LastMessagePreviewBody));
        OnPropertyChanged(nameof(LastMessagePreviewGlyph));
    }

    /// <summary>The whole preview as one string, "You: 🎥 Video" (also its accessible text).</summary>
    public string LastMessagePreview
    {
        get
        {
            var body = LastMessagePreviewBody;
            return string.IsNullOrEmpty(body) ? string.Empty : LastMessagePreviewPrefix + body;
        }
    }

    /// <summary>
    /// The deleted-message icon (Segoe Fluent Icons, the bubble's own) and a space, shown between
    /// the sender and "You deleted this message", as the official clients do (Ashish,
    /// 2026-12-12); empty for any other message.
    /// </summary>
    public string LastMessagePreviewGlyph =>
        LastMessage is { IsRevoked: true } && !string.IsNullOrEmpty(LastMessagePreviewBody) ? " " : string.Empty;

    /// <summary>"You: ", "Sam: " or "+15550100: " in a group, "You: " for your own message, or empty.</summary>
    public string LastMessagePreviewPrefix
    {
        get
        {
            var msg = LastMessage;
            if (msg == null || string.IsNullOrEmpty(LastMessagePreviewBody)) return string.Empty;
            if (msg.IsOutgoing) return "You: ";
            if (!IsGroup) return string.Empty;
            if (!string.IsNullOrWhiteSpace(msg.SenderName)) return $"{msg.SenderName.Trim()}: ";
            if (!string.IsNullOrWhiteSpace(msg.SenderId))
            {
                var user = msg.SenderId.Contains('@') ? msg.SenderId.Split('@')[0] : msg.SenderId;
                var phone = user.StartsWith('+') ? user : $"+{user}";
                return $"{phone}: ";
            }
            return string.Empty;
        }
    }

    /// <summary>The message part of the preview: its text, "📷 Photo", or "You deleted this message".</summary>
    public string LastMessagePreviewBody
    {
        get
        {
            var msg = LastMessage;
            if (msg == null)
            {
                return string.Empty;
            }

            string text;
            if (msg.IsRevoked)
            {
                // Whatever the message was, the preview says it was deleted (2026-12-12: a video
                // deleted for everyone still showed "You: 🎥 Video").
                text = msg.RevokedDisplayText;
            }
            else if (msg.Content == null)
            {
                text = string.Empty;
            }
            else
            {
                switch (msg.Content.Type)
                {
                    case MessageContentType.Image:
                        text = string.IsNullOrWhiteSpace(msg.Content.Caption)
                            ? "📷 Photo"
                            : $"📷 {msg.Content.Caption.Trim()}";
                        break;
                    case MessageContentType.Video:
                        text = string.IsNullOrWhiteSpace(msg.Content.Caption)
                            ? "🎥 Video"
                            : $"🎥 {msg.Content.Caption.Trim()}";
                        break;
                    case MessageContentType.Document:
                        text = string.IsNullOrWhiteSpace(msg.Content.FileName)
                            ? "📄 Document"
                            : $"📄 {msg.Content.FileName.Trim()}";
                        break;
                    case MessageContentType.Audio:
                        text = "🎵 Audio";
                        break;
                    default:
                        text = msg.Content.Text?.Trim() ?? string.Empty;
                        break;
                }
            }

            return string.IsNullOrWhiteSpace(text) ? string.Empty : text;
        }
    }

    partial void OnLastMessageChanged(Message? value)
    {
        RefreshLastMessagePreview();
    }

    public string Initials => IsGroup ? string.Empty : ExtractInitials(Title);

    public string ColorSeed => !string.IsNullOrWhiteSpace(Id) ? Id : Title;

    partial void OnIdChanged(string value)
    {
        OnPropertyChanged(nameof(ColorSeed));
    }

    partial void OnTitleChanged(string value)
    {
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(ColorSeed));
    }

    partial void OnIsGroupChanged(bool value)
    {
        OnPropertyChanged(nameof(Initials));
    }

    public static string ExtractInitials(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var trimmed = title.Trim();
        // If it's an unsaved number (starts with + or contains only digits/separators), return empty so person glyph displays
        if (People.Core.Helpers.PhoneNumberHelper.IsPhoneNumber(trimmed))
        {
            return string.Empty;
        }

        // Strip bracketed text like (CSIR-4PI (NIDSA)) or [Work] or {tag}
        var cleaned = System.Text.RegularExpressions.Regex.Replace(trimmed, @"\([^\)]*\)", " ");
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\[[^\]]*\]", " ");

        // Remove punctuation but keep letters and whitespace
        var words = cleaned.Split(new[] { ' ', '\t', ',', '.', '-', '_', '/', '\\', '\'', '"', ':', ';' }, StringSplitOptions.RemoveEmptyEntries)
                           .Where(w => w.Any(char.IsLetter))
                           .ToList();

        if (words.Count == 0)
            return string.Empty;

        if (words.Count == 1)
        {
            var firstLetter = words[0].First(char.IsLetter);
            return char.ToUpperInvariant(firstLetter).ToString();
        }

        // 2 or more words: take first letter of first word and first letter of second word
        var first = char.ToUpperInvariant(words[0].First(char.IsLetter));
        var second = char.ToUpperInvariant(words[1].First(char.IsLetter));
        return $"{first}{second}";
    }
    
    // For EF Core
    public ICollection<Contact> Participants { get; set; } = new List<Contact>();
    public ICollection<Message> Messages { get; set; } = new List<Message>();
}
