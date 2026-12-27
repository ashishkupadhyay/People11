using System.Threading.Tasks;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>What a message item asks of the open chat it is in (plan-09 C3a).</summary>
public interface IMessageItemHost
{
    /// <summary>The small picture a message carries.</summary>
    Task<byte[]?> ReadPictureAsync(long message);

    EngineMedia Media { get; }

    /// <summary>Videos' first frames, made once and kept (plan-09 performance); null where there are none, as in tests.</summary>
    EngineVideoFrames? Frames { get; }

    /// <summary>A download started; <paramref name="asked"/> when the user asked for it.</summary>
    void DownloadStarted(MessageItemViewModel item, bool asked);

    /// <summary>Cancel on the user's own file's upload (UX-CHAT-32, D4b).</summary>
    void CancelUpload(MessageItemViewModel item);

    /// <summary>A download failed: the chat tells the user why when they asked for it (UX-CHAT-34).</summary>
    void DownloadFailed(MessageItemViewModel item, EngineError error, bool asked);

    /// <summary>
    /// The photo beside a voice note (C3b retest, as on the phone): the user's own for theirs, the
    /// chat's in a chat of two; in a group, null here: the sender's comes from <see cref="PersonPhotoAsync"/> (C3c).
    /// </summary>
    string? VoicePicture(bool mine);

    /// <summary>
    /// The photo of the person known by <paramref name="jid"/> and their chat with the user (C3c): a
    /// group's sender or a shared contact. Asked for once a run; never throws, null when it couldn't be.
    /// </summary>
    Task<PersonPhoto?> PersonPhotoAsync(string jid);

    /// <summary>A contact card's "Message": chat <paramref name="chat"/> opens in this chat's place.</summary>
    void OpenChat(long chat);

    /// <summary>The app's one voice player (C3b); null where there is none, as in tests.</summary>
    IVoicePlayer? Voice { get; }

    /// <summary>Plays or pauses <paramref name="item"/>'s note, from <paramref name="from"/> when it starts.</summary>
    void PlayVoice(MessageItemViewModel item, System.TimeSpan from);

    void SeekVoice(MessageItemViewModel item, System.TimeSpan to);

    /// <summary>1×, 1.5×, 2× for every note.</summary>
    void NextVoiceSpeed();
}
