using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// People's photos in a bubble (plan-09 C3c), as on Android: the sender's round photo beside the
/// first bubble of their run in a group, their initials and colour until it comes; the same photo on
/// their voice notes; and a shared contact's photo with "Message" when the number is on WhatsApp and
/// the user already has a chat with them. Each photo is asked for once a run, as the bubble comes
/// into view (<see cref="EngineAvatars.PersonAsync"/>).
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>The JIDs whose photos this item asked for, so a new row of the same person asks nothing.</summary>
    private string? _senderPhotoOf;
    private string? _contactPhotoOf;
    /// <summary>The shared contact's JID, when it has one number on WhatsApp.</summary>
    private string? _contactJid;
    /// <summary>The contact whose membership of the open group was asked for (D6).</summary>
    private string? _memberOf;

    /// <summary>Someone else's bubble in a group: room on the left for the photo, on every bubble of a run.</summary>
    [ObservableProperty] public partial bool HasSenderColumn { get; private set; }

    /// <summary>The run's first bubble shows the sender's photo, or their initials.</summary>
    [ObservableProperty] public partial bool ShowSenderPhoto { get; private set; }

    [ObservableProperty] public partial string? SenderPicturePath { get; private set; }

    [ObservableProperty] public partial string SenderInitials { get; private set; } = string.Empty;

    /// <summary>In a group, the number at the right of the sender's "~name" line, and of a quote's (C3c retest).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSenderNumber))]
    public partial string? SenderNumber { get; private set; }

    public bool HasSenderNumber => SenderNumber is not null;

    /// <summary>A message with one shared contact: their photo or initials where the card's glyph is.</summary>
    [ObservableProperty] public partial bool IsSingleContact { get; private set; }

    [ObservableProperty] public partial string? ContactPicturePath { get; private set; }

    [ObservableProperty] public partial string ContactInitials { get; private set; } = string.Empty;

    [ObservableProperty] public partial string ContactSeed { get; private set; } = string.Empty;

    /// <summary>The user's chat with the shared contact; "Message" opens it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMessageContact), nameof(HasContactActions), nameof(HasBothContactActions), nameof(ContactMessageSpan), nameof(ContactAddColumn), nameof(ContactAddSpan))]
    public partial long? ContactChat { get; private set; }

    public bool CanMessageContact => ContactChat is not null;

    /// <summary>"Add to group" (D6): a group's admin, and a contact who isn't in it (<see cref="GroupAdding.Offered"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContactActions), nameof(HasBothContactActions), nameof(ContactMessageSpan), nameof(ContactAddColumn), nameof(ContactAddSpan))]
    public partial bool CanAddContact { get; private set; }

    /// <summary>The card's row of buttons, "Message" and "Add to group" side by side as on the phone, each across it alone.</summary>
    public bool HasContactActions => CanMessageContact || CanAddContact;

    public bool HasBothContactActions => CanMessageContact && CanAddContact;

    public int ContactMessageSpan => CanAddContact ? 1 : 2;

    public int ContactAddColumn => CanMessageContact ? 1 : 0;

    public int ContactAddSpan => CanMessageContact ? 1 : 2;

    /// <summary>The shared contact's JID, for "Add to group".</summary>
    public string? ContactJid => _contactJid;

    /// <summary>"Add Ana to the group", for Narrator.</summary>
    public string ContactAddName => string.Format(CultureInfo.CurrentCulture, Text("EngineContactAddName"), CardTitle);

    /// <summary>They are in the group now (or were already): the button goes.</summary>
    public void ContactAdded() => CanAddContact = false;

    /// <summary>"Message Ana", for Narrator.</summary>
    public string ContactMessageName => string.Format(CultureInfo.CurrentCulture, Text("EngineContactMessageName"), CardTitle);

    private void ShowSenderPerson(MessageRow row, bool startsRun, bool group)
    {
        HasSenderColumn = group && !row.IsMine;
        // A voice note shows its sender's photo in the bubble, so not beside it too (C3b retest, 2026-12-23).
        ShowSenderPhoto = HasSenderColumn && startsRun && row.Kind != MessageKind.Voice;
        SenderInitials = People.Core.Models.Chat.ExtractInitials(ChatRowText.PlainName(row.Sender) ?? SenderName);
        SenderNumber = group && !row.IsMine ? ChatRowText.SideNumber(row.Sender) : null;
        if (row.Sender.Jid != _senderPhotoOf)
        {
            _senderPhotoOf = null;
            SenderPicturePath = null;
        }
    }

    private void ShowContactPerson(MessageRow row)
    {
        var contacts = HasCard && row.Kind == MessageKind.Contacts;
        var number = contacts ? ContactCards.OnlyNumber(row.Details) : null;
        IsSingleContact = contacts && ContactCards.Count(row.Details) == 1;
        ContactInitials = People.Core.Models.Chat.ExtractInitials(CardTitle);
        ContactSeed = number ?? CardTitle;
        OnPropertyChanged(nameof(ContactMessageName));
        OnPropertyChanged(nameof(ContactAddName));
        _contactJid = number is null ? null : ContactCards.Jid(number);
        if (_contactJid != _contactPhotoOf)
        {
            _contactPhotoOf = null;
            ContactPicturePath = null;
            ContactChat = null;
        }
        if (_contactJid != _memberOf)
        {
            _memberOf = null;
            CanAddContact = false;
        }
        // A row that changed while in view: a run's new first bubble, a new sender.
        if (_inView) ShowPeople();
    }

    /// <summary>In view: the photos this bubble shows are asked for (C3c).</summary>
    private void ShowPeople()
    {
        if (Row is not { } row) return;
        var senderShown = ShowSenderPhoto || (IsVoice && HasSenderColumn);
        if (senderShown && row.Sender.Jid is { Length: > 0 } sender && sender != _senderPhotoOf)
        {
            _senderPhotoOf = sender;
            ShowSenderPhotoAsync(sender);
        }
        if (IsSingleContact && _contactJid is { } contact && contact != _contactPhotoOf)
        {
            _contactPhotoOf = contact;
            ShowContactPhotoAsync(contact);
        }
        if (IsSingleContact && _contactJid is { } person && person != _memberOf && _host.CanAddToGroup)
        {
            _memberOf = person;
            ShowAddAsync(person);
        }
    }

    /// <summary>"Add to group" shows once the store says they aren't in the group (D6).</summary>
    private async void ShowAddAsync(string jid)
    {
        var member = await _host.IsMemberAsync(jid);
        if (jid != _memberOf) return;
        CanAddContact = GroupAdding.Offered(_host.CanAddToGroup, inGroup: true, jid, member);
        if (member is null) _memberOf = null; // Asked again when the bubble next comes into view.
    }

    private async void ShowSenderPhotoAsync(string jid)
    {
        var photo = await _host.PersonPhotoAsync(jid);
        if (jid != _senderPhotoOf) return;
        if (photo is null)
        {
            _senderPhotoOf = null; // Asked again when the bubble next comes into view.
            return;
        }
        SenderPicturePath = photo.Path;
        if (IsVoice && HasSenderColumn) VoicePicturePath = photo.Path;
    }

    private async void ShowContactPhotoAsync(string jid)
    {
        var photo = await _host.PersonPhotoAsync(jid);
        if (jid != _contactPhotoOf) return;
        if (photo is null)
        {
            _contactPhotoOf = null;
            return;
        }
        ContactPicturePath = photo.Path;
        ContactChat = photo.Chat;
    }

    /// <summary>The contact card's "Message": their chat opens (C3c). Nothing without one.</summary>
    public void MessageContact()
    {
        if (ContactChat is { } chat) _host.OpenChat(chat);
    }
}