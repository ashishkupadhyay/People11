using People.Core.Engine;
using People.Core.Tests.Engine;
using People.ViewModels.Engine;

namespace People.AppTests;

/// <summary>An open chat with nothing in it but its files folder: what a message item asks of it, answered with nothing.</summary>
internal sealed class FakeMessageItemHost(string folder) : IMessageItemHost
{
    public EngineMedia Media { get; } = new(new FakeEngine(), folder);

    public EngineVideoFrames? Frames => null;

    public bool CanAddToGroup => false;

    public IVoicePlayer? Voice => null;

    public Task<byte[]?> ReadPictureAsync(long message) => Task.FromResult<byte[]?>(null);

    public void DownloadStarted(MessageItemViewModel item, bool asked) { }

    public void CancelUpload(MessageItemViewModel item) { }

    public void DownloadFailed(MessageItemViewModel item, EngineError error, bool asked) { }

    public string? VoicePicture(bool mine) => null;

    public Task<PersonPhoto?> PersonPhotoAsync(string jid) => Task.FromResult<PersonPhoto?>(null);

    public void OpenChat(long chat) { }

    public Task<bool?> IsMemberAsync(string jid) => Task.FromResult<bool?>(false);

    public void PlayVoice(MessageItemViewModel item, TimeSpan from) { }

    public void SeekVoice(MessageItemViewModel item, TimeSpan to) { }

    public void NextVoiceSpeed() { }
}