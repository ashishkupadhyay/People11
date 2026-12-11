using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.CompilerServices;

namespace People.Core.Models;

public enum MessageStatus
{
    Sending,
    Sent,
    Delivered,
    Read,
    Failed
}

public class Message : INotifyPropertyChanged
{
    public static double SharedMaxBubbleWidth { get; set; } = 480;

    public static double SharedMaxMediaWidth { get; set; } = 320;

    public void NotifyBubbleLayoutChanged()
    {
        OnPropertyChanged(nameof(MaxBubbleWidth));
        OnPropertyChanged(nameof(ContentMaxWidth));
        OnPropertyChanged(nameof(MaxMediaWidth));
        OnPropertyChanged(nameof(CaptionMaxWidth));
    }

    public double MaxBubbleWidth => SharedMaxBubbleWidth;
    public double ContentMaxWidth => IsIncomingGroupMessage
        ? Math.Max(160, SharedMaxBubbleWidth - 38)
        : SharedMaxBubbleWidth;
    public double MaxMediaWidth => Math.Min(SharedMaxMediaWidth, SharedMaxBubbleWidth);

    private double _renderedMediaWidth;
    [System.Text.Json.Serialization.JsonIgnore]
    [NotMapped]
    public double RenderedMediaWidth
    {
        get => _renderedMediaWidth;
        set
        {
            if (Math.Abs(_renderedMediaWidth - value) > 1.0)
            {
                _renderedMediaWidth = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CaptionMaxWidth));
            }
        }
    }

    public double CaptionMaxWidth
    {
        get
        {
            if (Content?.IsMedia == true)
            {
                double ceiling = Math.Max(120, MaxMediaWidth - 16);
                if (_renderedMediaWidth > 140)
                {
                    return Math.Clamp(_renderedMediaWidth - 16, 120, ceiling);
                }
                return ceiling;
            }
            return ContentMaxWidth;
        }
    }
    public string Id { get; set; } = string.Empty;
    private string _chatId = string.Empty;
    public string ChatId
    {
        get => _chatId;
        set
        {
            if (_chatId != value)
            {
                _chatId = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsGroupChat));
                OnPropertyChanged(nameof(IsIncomingGroupMessage));
                OnPropertyChanged(nameof(ShowGroupSenderHeader));
                OnPropertyChanged(nameof(ContentMaxWidth));
                OnPropertyChanged(nameof(MaxMediaWidth));
                OnPropertyChanged(nameof(CaptionMaxWidth));
                OnPropertyChanged(nameof(QuotedGroupColorSeed));
                OnPropertyChanged(nameof(QuoteColorSeed));
            }
        }
    }
    public string PlatformId { get; set; } = string.Empty;
    private string _senderId = string.Empty;
    public string SenderId
    {
        get => _senderId;
        set
        {
            if (_senderId != value)
            {
                _senderId = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SenderColorSeed));
            }
        }
    }
    private string? _senderName;
    public string? SenderName
    {
        get => _senderName;
        set
        {
            if (_senderName != value)
            {
                _senderName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowGroupSenderHeader));
                OnPropertyChanged(nameof(SenderInitials));
                OnPropertyChanged(nameof(SenderAvatarDisplayName));
                OnPropertyChanged(nameof(SenderColorSeed));
            }
        }
    }

    private string? _senderPhoneNumber;
    [System.Text.Json.Serialization.JsonIgnore]
    [NotMapped]
    public string? SenderPhoneNumber
    {
        get => _senderPhoneNumber;
        set
        {
            if (_senderPhoneNumber != value)
            {
                _senderPhoneNumber = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSenderPhoneNumber));
                OnPropertyChanged(nameof(ShowGroupSenderHeader));
            }
        }
    }

    private string? _senderPictureUrl;
    [System.Text.Json.Serialization.JsonIgnore]
    [NotMapped]
    public string? SenderPictureUrl
    {
        get => _senderPictureUrl;
        set
        {
            if (_senderPictureUrl != value)
            {
                _senderPictureUrl = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _isOutgoing;
    public bool IsOutgoing
    {
        get => _isOutgoing;
        set
        {
            if (_isOutgoing != value)
            {
                _isOutgoing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsIncomingGroupMessage));
                OnPropertyChanged(nameof(ShowGroupSenderHeader));
                OnPropertyChanged(nameof(ContentMaxWidth));
                OnPropertyChanged(nameof(MaxMediaWidth));
                OnPropertyChanged(nameof(CaptionMaxWidth));
                OnPropertyChanged(nameof(ShowStatusIcon));
                OnPropertyChanged(nameof(IsNotSent));
                OnPropertyChanged(nameof(ShowNotSentBadge));
                OnPropertyChanged(nameof(RevokedDisplayText));
                OnPropertyChanged(nameof(QuoteColorSeed));
            }
        }
    }

    private bool? _isGroupChatOverride;

    [NotMapped]
    public bool IsGroupChat
    {
        get => _isGroupChatOverride ?? (!string.IsNullOrEmpty(ChatId) &&
            (ChatId.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase) || ChatId.Contains("group", StringComparison.OrdinalIgnoreCase)));
        set
        {
            if (_isGroupChatOverride != value)
            {
                _isGroupChatOverride = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsIncomingGroupMessage));
                OnPropertyChanged(nameof(ShowGroupSenderHeader));
                OnPropertyChanged(nameof(ContentMaxWidth));
                OnPropertyChanged(nameof(MaxMediaWidth));
                OnPropertyChanged(nameof(CaptionMaxWidth));
                OnPropertyChanged(nameof(QuotedGroupColorSeed));
                OnPropertyChanged(nameof(QuoteColorSeed));
            }
        }
    }

    [NotMapped]
    public bool IsIncomingGroupMessage => !IsOutgoing && !IsSystemNotice && IsGroupChat;

    [NotMapped]
    public bool ShowGroupSenderHeader => IsIncomingGroupMessage && (!string.IsNullOrWhiteSpace(_senderName) || HasSenderPhoneNumber);

    [NotMapped]
    public bool HasSenderPhoneNumber => !string.IsNullOrWhiteSpace(_senderPhoneNumber);

    [NotMapped]
    public string SenderColorSeed => !string.IsNullOrWhiteSpace(_senderId) ? _senderId : (_senderName ?? string.Empty);

    [NotMapped]
    public string SenderInitials
    {
        get
        {
            var cleaned = People.Core.Helpers.ContactNameHelper.GetAvatarDisplayName(_senderName);
            return string.IsNullOrEmpty(cleaned) ? string.Empty : Chat.ExtractInitials(cleaned);
        }
    }

    [NotMapped]
    public string SenderAvatarDisplayName => People.Core.Helpers.ContactNameHelper.GetAvatarDisplayName(_senderName);

    private DateTimeOffset _timestamp;

    /// <summary>
    /// WhatsApp's time for the message. A message the user sent shows the PC's time until the
    /// server's ack replaces it (REL-TIME-01), so the bubble's time can change once.
    /// </summary>
    public DateTimeOffset Timestamp
    {
        get => _timestamp;
        set
        {
            if (_timestamp != value)
            {
                _timestamp = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedTime));
            }
        }
    }
    private bool _isEdited;
    public bool IsEdited
    {
        get => _isEdited;
        set
        {
            if (_isEdited != value)
            {
                _isEdited = value;
                OnPropertyChanged();
            }
        }
    }
    private MessageStatus _status;
    public MessageStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsNotSent));
                OnPropertyChanged(nameof(ShowNotSentBadge));
            }
        }
    }

    /// <summary>
    /// An outgoing message that failed to send: the bubble shows a critical badge and "Not sent"
    /// (UX-CHAT-29) instead of a delivery tick.
    /// </summary>
    [NotMapped]
    public bool IsNotSent => IsOutgoing && !IsRevoked && Status == MessageStatus.Failed;

    /// <summary>
    /// The critical badge beside "Not sent". A photo, video, audio or file bubble shows Retry in
    /// its ring's place instead, so it doesn't carry two error marks (UX-CHAT-29).
    /// </summary>
    [NotMapped]
    public bool ShowNotSentBadge => IsNotSent && !(IsImageContent || IsVideoContent || IsDocumentContent || IsAudioContent);

    private MessageContent _content = new();
    public MessageContent Content
    {
        get => _content;
        set
        {
            if (_content != value)
            {
                _content = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSystemNotice));
                OnPropertyChanged(nameof(IsNotSystemNotice));
                OnPropertyChanged(nameof(IsIncomingGroupMessage));
                OnPropertyChanged(nameof(ShowGroupSenderHeader));
                OnPropertyChanged(nameof(IsImageContent));
                OnPropertyChanged(nameof(IsVideoContent));
                OnPropertyChanged(nameof(IsDocumentContent));
                OnPropertyChanged(nameof(IsAudioContent));
                OnPropertyChanged(nameof(IsRevoked));
                OnPropertyChanged(nameof(RevokedDisplayText));
                OnPropertyChanged(nameof(ShowStatusIcon));
                OnPropertyChanged(nameof(IsNotSent));
                OnPropertyChanged(nameof(ShowNotSentBadge));
                OnPropertyChanged(nameof(CanReact));
                OnPropertyChanged(nameof(CaptionMaxWidth));
            }
        }
    }

    [NotMapped]
    public bool IsNotSystemNotice => !IsSystemNotice;

    [NotMapped]
    public bool IsImageContent => _content?.Type == MessageContentType.Image;

    [NotMapped]
    public bool IsVideoContent => _content?.Type == MessageContentType.Video;

    [NotMapped]
    public bool IsDocumentContent => _content?.Type == MessageContentType.Document;

    [NotMapped]
    public bool IsAudioContent => _content?.Type == MessageContentType.Audio;

    [NotMapped]
    public bool IsRevoked
    {
        get => Content?.IsRevoked ?? false;
        set
        {
            if (Content != null && Content.IsRevoked != value)
            {
                Content.IsRevoked = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RevokedDisplayText));
                OnPropertyChanged(nameof(ShowStatusIcon));
                OnPropertyChanged(nameof(IsNotSent));
                OnPropertyChanged(nameof(ShowNotSentBadge));
                OnPropertyChanged(nameof(CanReact));
                OnPropertyChanged(nameof(CaptionMaxWidth));
            }
        }
    }

    [NotMapped]
    public string RevokedDisplayText => IsOutgoing ? "You deleted this message" : "This message was deleted";

    [NotMapped]
    public bool ShowStatusIcon => IsOutgoing && !IsRevoked;

    [NotMapped]
    public bool CanReact => !IsRevoked;

    private string? _quotedText;
    public string? QuotedText
    {
        get => _quotedText;
        set
        {
            if (_quotedText != value)
            {
                _quotedText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasQuotedText));
            }
        }
    }

    [NotMapped]
    public bool HasQuotedText => !string.IsNullOrWhiteSpace(_quotedText);

    private string? _quotedSender;
    public string? QuotedSender
    {
        get => _quotedSender;
        set
        {
            if (_quotedSender != value)
            {
                _quotedSender = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(QuotedGroupColorSeed));
                OnPropertyChanged(nameof(QuoteColorSeed));
            }
        }
    }

    public string? QuotedMessageId { get; set; }

    private string? _quotedParticipant;
    public string? QuotedParticipant
    {
        get => _quotedParticipant;
        set
        {
            if (_quotedParticipant != value)
            {
                _quotedParticipant = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(QuotedGroupColorSeed));
                OnPropertyChanged(nameof(QuoteColorSeed));
            }
        }
    }

    private string? _quotedSenderPhoneNumber;
    [System.Text.Json.Serialization.JsonIgnore]
    [NotMapped]
    public string? QuotedSenderPhoneNumber
    {
        get => _quotedSenderPhoneNumber;
        set
        {
            if (_quotedSenderPhoneNumber != value)
            {
                _quotedSenderPhoneNumber = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasQuotedSenderPhoneNumber));
            }
        }
    }

    [NotMapped]
    public bool HasQuotedSenderPhoneNumber => !string.IsNullOrWhiteSpace(_quotedSenderPhoneNumber);

    [NotMapped]
    public string? QuotedGroupColorSeed => IsGroupChat
        ? (!string.IsNullOrWhiteSpace(_quotedParticipant)
            ? _quotedParticipant
            : (!string.IsNullOrWhiteSpace(_quotedSender) ? _quotedSender : null))
        : null;

    [NotMapped]
    public string QuoteColorSeed => $"{(IsOutgoing ? 'O' : 'I')}:{(IsGroupChat ? 'G' : 'D')}:{QuotedGroupColorSeed}";

    // Reactions
    private List<MessageReaction> _reactions = new();
    public List<MessageReaction> Reactions
    {
        get => _reactions;
        set
        {
            if (_reactions != value)
            {
                _reactions = value ?? new List<MessageReaction>();
                OnPropertyChanged();
                NotifyReactionPropertiesChanged();
            }
        }
    }

    [NotMapped]
    public IReadOnlyList<string> DistinctReactionEmojis =>
        _reactions.Select(r => r.Emoji).Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList();

    [NotMapped]
    public int TotalReactionCount => _reactions.Count;

    [NotMapped]
    public bool HasReactions => _reactions.Count > 0;

    [NotMapped]
    public bool HasMultipleReactions => _reactions.Count > 1;

    [NotMapped]
    public bool HasUserReacted => _reactions.Any(r => r.IsFromMe);

    [NotMapped]
    public MessageReaction? UserReaction => _reactions.FirstOrDefault(r => r.IsFromMe);

    public void NotifyReactionPropertiesChanged()
    {
        OnPropertyChanged(nameof(DistinctReactionEmojis));
        OnPropertyChanged(nameof(TotalReactionCount));
        OnPropertyChanged(nameof(HasReactions));
        OnPropertyChanged(nameof(HasMultipleReactions));
        OnPropertyChanged(nameof(HasUserReacted));
        OnPropertyChanged(nameof(UserReaction));
    }

    public void SetUserReaction(string senderId, string? senderName, bool isFromMe, string emoji)
    {
        var updated = new List<MessageReaction>(_reactions);
        updated.RemoveAll(r => (isFromMe && r.IsFromMe) || (!string.IsNullOrEmpty(senderId) && r.SenderId == senderId));
        if (!string.IsNullOrWhiteSpace(emoji))
        {
            updated.Add(new MessageReaction
            {
                Emoji = emoji,
                SenderId = senderId,
                SenderName = senderName,
                IsFromMe = isFromMe,
                Timestamp = DateTimeOffset.UtcNow
            });
        }
        Reactions = updated;
    }

    public string FormattedTime => Timestamp != default ? Timestamp.ToLocalTime().ToString("t") : string.Empty;
    
    // For EF Core
    public Chat? Chat { get; set; }

    [NotMapped]
    public bool IsSystemNotice => Content?.Type == MessageContentType.SystemNotice;

    private bool _showDateSeparator;
    [NotMapped]
    public bool ShowDateSeparator
    {
        get => _showDateSeparator;
        set
        {
            if (_showDateSeparator != value)
            {
                _showDateSeparator = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasAnySeparator));
            }
        }
    }

    private string? _dateSeparatorText;
    [NotMapped]
    public string? DateSeparatorText
    {
        get => _dateSeparatorText;
        set
        {
            if (_dateSeparatorText != value)
            {
                _dateSeparatorText = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _showUnreadSeparator;
    [NotMapped]
    public bool ShowUnreadSeparator
    {
        get => _showUnreadSeparator;
        set
        {
            if (_showUnreadSeparator != value)
            {
                _showUnreadSeparator = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasAnySeparator));
            }
        }
    }

    private string? _unreadSeparatorText;
    [NotMapped]
    public string? UnreadSeparatorText
    {
        get => _unreadSeparatorText;
        set
        {
            if (_unreadSeparatorText != value)
            {
                _unreadSeparatorText = value;
                OnPropertyChanged();
            }
        }
    }

    [NotMapped]
    public bool HasAnySeparator => _showDateSeparator || _showUnreadSeparator;

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
