using System;
using System.ComponentModel;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using People.Core.Engine;
using People.Helpers;
using Windows.Storage.Streams;

namespace People.Views;

/// <summary>
/// The link bar's view-only part (plan-09 D2, UX-CHAT-97): its small picture, made from the preview's
/// JPEG at the size it shows, and its close button, after which the focus stays in the box. While the
/// page is read the bar shows a placeholder (UX-CHAT-103); a page without a picture keeps its link icon.
/// </summary>
public sealed partial class EngineConversationView
{
    private SentLink? _linkShown;

    private void WatchLink(bool on)
    {
        if (on) ViewModel.Composer.PropertyChanged += OnComposerLinkChanged;
        else ViewModel.Composer.PropertyChanged -= OnComposerLinkChanged;
        if (!on) ShowLinkPicture(null);
    }

    // x:Bind calls it on the view.
    public string LinkBarName(SentLink? link) =>
        link is null ? AppStrings.Get("EngineLinkBarLoading") : AppStrings.Format("EngineLinkBarName", link.Title ?? link.Description ?? ViewModel.Composer.LinkHost);

    private void OnComposerLinkChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Composer.Link)) ShowLinkPicture(ViewModel.Composer.Link);
    }

    private void ShowLinkPicture(SentLink? link)
    {
        _linkShown = link;
        LinkPicture.Source = null;
        LinkPictureFrame.Visibility = Visibility.Collapsed;
        if (link?.Thumbnail is { Length: > 0 } jpeg) _ = SetLinkPictureAsync(link, jpeg);
    }

    private async Task SetLinkPictureAsync(SentLink link, byte[] jpeg)
    {
        var picture = new BitmapImage { DecodePixelWidth = 128, DecodePixelType = DecodePixelType.Logical };
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(jpeg.AsBuffer());
            stream.Seek(0);
            await picture.SetSourceAsync(stream);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return;
        }
        // Another link, or none, meanwhile.
        if (!ReferenceEquals(_linkShown, link)) return;
        LinkPicture.Source = picture;
        LinkPictureFrame.Visibility = Visibility.Visible;
    }

    private void OnLinkCloseClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Composer.CloseLink();
        // The button goes with the bar: the focus stays in the box, to write on.
        MessageBox.Focus(FocusState.Programmatic);
    }
}
