using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// A quote as it shows, in a bubble and in the reply bar alike (plan-09 D2 test, UX-CHAT-98): the
/// words of <see cref="QuoteShown"/>, and the small picture the store already holds, read once when the
/// quote first shows. Nothing is downloaded for a quote.
/// </summary>
public sealed partial class QuoteViewModel : ObservableObject
{
    private readonly Func<long, Task<byte[]?>> _read;
    private long _pictureOf;

    public QuoteViewModel(Func<long, Task<byte[]?>> read) => _read = read;

    [ObservableProperty]
    public partial QuoteShown Shown { get; private set; } = new(string.Empty, string.Empty, string.Empty, string.Empty, 0, null);

    /// <summary>The small picture at the right, as a JPEG.</summary>
    [ObservableProperty]
    public partial byte[]? Picture { get; private set; }

    public void Show(QuoteShown shown)
    {
        Shown = shown;
        if (shown.PictureOf == _pictureOf) return;
        _pictureOf = shown.PictureOf;
        Picture = null;
        if (shown.HasPicture) ReadPicture(shown.PictureOf);
    }

    private async void ReadPicture(long message)
    {
        try
        {
            var picture = await _read(message);
            if (message == _pictureOf) Picture = picture;
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            // Silent: the quote keeps its words and icon.
        }
    }
}
