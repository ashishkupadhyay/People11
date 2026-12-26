namespace People.Core.Engine;

/// <summary>
/// The code points of the People Icons font (<c>Assets/Fonts/PeopleIcons.ttf</c>, resource
/// <c>PeopleIconsFontFamily</c>): Fluent UI System Icons (MIT, ThirdPartyNotices.txt) that Segoe Fluent
/// Icons has no glyph for (UX-ICON-05). The one list in code; <c>tools/icon-font/icons.txt</c> builds the
/// font from the same names, and <c>PeopleIconsTests</c> checks that the two and the font agree.
/// </summary>
public static class PeopleIcons
{
    // Filled, 20 px: the icons of the chat list's preview and reaction lines (C4 retest 2).
    public const string Photo = "\uE000";
    public const string Video = "\uE001";
    public const string Voice = "\uE002";
    public const string Audio = "\uE003";
    public const string Document = "\uE004";
    public const string Sticker = "\uE005";
    public const string Location = "\uE006";
    public const string Contact = "\uE007";
    public const string Poll = "\uE008";
    public const string Event = "\uE009";
    public const string Call = "\uE00A";
    public const string CallInbound = "\uE00B";
    public const string CallOutbound = "\uE00C";
    public const string CallDeclined = "\uE00D";
    public const string GroupCall = "\uE00E";
    public const string GroupVideoCall = "\uE00F";

    // Filled, 20 px: a voice note's play and pause, as on the phone (C4 retest 3).
    public const string VoicePlay = "\uE010";
    public const string VoicePause = "\uE011";

    // Filled: a missed call in the list, its own shape (C5 retest); a verified account's badge (UX-CHAT-61).
    public const string CallMissed = "\uE012";
    public const string VideoMissed = "\uE013";
    public const string VerifiedBadge = "\uE014";

    // Filled: a pinned chat's whole pin, and a GIF's list line (C5 retest 2).
    public const string PinnedChat = "\uE015";
    public const string Gif = "\uE016";

    // Filled: a kept message's mark, a filled bookmark as on Android (D2b test; UX-CHAT-101).
    public const string Kept = "\uE017";

    // Regular, 20 px: a call card's icon where Segoe Fluent Icons has none (UX-CHAT-70).
    public const string CardCallOutbound = "\uE100";
    public const string CardGroupCall = "\uE101";
    public const string CardCallMissed = "\uE102";
    public const string CardVideoMissed = "\uE103";

    // Regular, 16 px: the disappearing-messages timer on a chat's photo (UX-CHAT-84).
    public const string Timer = "\uE104";

    /// <summary>
    /// The filled icon before a list row's preview (UX-CHAT-62), or empty for text and kinds without one.
    /// A call takes the shape of its card's icon (<paramref name="call"/>, from <see cref="MessageText.CallCard"/>).
    /// </summary>
    public static string Preview(MessageKind kind, MessageCard? call = null) => kind switch
    {
        MessageKind.Image => Photo,
        MessageKind.Video or MessageKind.VideoNote => Video,
        MessageKind.Gif => Gif,
        MessageKind.Voice => Voice,
        MessageKind.Audio => Audio,
        MessageKind.Document => Document,
        MessageKind.Sticker => Sticker,
        MessageKind.Location or MessageKind.LiveLocation => Location,
        MessageKind.Contacts => Contact,
        MessageKind.Poll => Poll,
        MessageKind.Event => Event,
        // A call is the one notice a preview can be (UX-CHAT-70).
        MessageKind.System => call is null ? Call : FilledCall(call),
        _ => string.Empty,
    };

    /// <summary>The filled shape of a call card's icon: the same case, the same shape, in the list.</summary>
    private static string FilledCall(MessageCard card) => card.Icon switch
    {
        CardCallOutbound => CallOutbound,
        CardGroupCall => GroupCall,
        CardCallMissed => CallMissed,
        CardVideoMissed => VideoMissed,
        _ => card.Glyph switch
        {
            MessageText.IncomingCallGlyph => CallInbound,
            MessageText.DeclinedCallGlyph => CallDeclined,
            MessageText.VideoCallGlyph => Video,
            MessageText.GroupVideoCallGlyph => GroupVideoCall,
            _ => Call,
        },
    };
}
