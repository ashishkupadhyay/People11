using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using People.Core.Helpers;
using People.ViewModels.Engine;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;

namespace People.Views;

/// <summary>
/// The open chat's photos and videos (plan-09 C3a, UX-CHAT-26). View-only: it tells each item when it
/// is shown or next to the one shown, so only those three are decoded (PERF-IMG-01), plays the
/// video shown in one player, and saves a copy with Mark-of-the-Web (SEC-FILE-11).
/// </summary>
public sealed partial class EngineMediaViewer : UserControl
{
    /// <summary>The connected animation from the bubble (UX-CHAT-26), prepared by the chat.</summary>
    public const string OpenAnimation = "EngineViewerOpen";

    private IReadOnlyList<MessageItemViewModel> _items = [];
    private HashSet<MessageItemViewModel> _near = [];
    private Control? _returnFocus;
    private bool _opening;
    /// <summary>The video shown's player, made for it and closed with it: none lives on after.</summary>
    private MediaPlayer? _player;
    private People.Core.Diagnostics.PerfProbe.Playback? _playback;

    public EngineMediaViewer()
    {
        InitializeComponent();
    }

    /// <summary>Shows <paramref name="start"/> among <paramref name="items"/>; focus goes back to <paramref name="returnFocus"/> on closing.</summary>
    /// <remarks>
    /// C3a test: "sometimes clicking on one image opens the previous image". The selection was set while
    /// the viewer was collapsed, before the FlipView had a size; its first layout then put its scroll
    /// offset, and with it the selection, on another item. So the viewer shows first, the FlipView is
    /// laid out, and the picture asked for is selected then, and again once the layout has settled.
    /// </remarks>
    public void Open(IReadOnlyList<MessageItemViewModel> items, MessageItemViewModel start, Control? returnFocus)
    {
        var index = IndexOf(items, start);
        if (index < 0) return;
        _items = items;
        _returnFocus = returnFocus;
        _opening = true;
        Visibility = Visibility.Visible;
        Pictures.ItemsSource = items;
        Pictures.UpdateLayout();
        Pictures.SelectedIndex = index;
        Pictures.UpdateLayout();
        if (Pictures.SelectedIndex != index) Pictures.SelectedIndex = index;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(_items, items) || !_opening) return;
            var moved = Pictures.SelectedIndex != index;
            if (moved) Pictures.SelectedIndex = index;
            _opening = false;
            if (!moved) return;
            Show(start);
            if (start.IsVideo) Play(start);
        });
        var shown = start;
        if (ConnectedAnimationService.GetForCurrentView().GetAnimation(OpenAnimation) is { } animation)
        {
            // Forward: the default gravity configuration, as Microsoft Learn recommends.
            // After the viewer's first layout; an animation not started soon ends by itself.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => animation.TryStart(Pictures));
        }
        Show(shown);
        if (shown.IsVideo) Play(shown);
        Pictures.Focus(FocusState.Programmatic);
    }

    private static int IndexOf(IReadOnlyList<MessageItemViewModel> items, MessageItemViewModel item)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], item)) return i;
        }
        return -1;
    }

    /// <summary>
    /// The chat's list changed: photos and videos no longer in <paramref name="listed"/> (they disappeared,
    /// or were deleted) leave the viewer, and it closes when the one shown went (UX-CHAT-101).
    /// </summary>
    public void KeepOnly(IEnumerable<MessageItemViewModel> listed)
    {
        if (!IsOpen) return;
        var still = new HashSet<MessageItemViewModel>(listed, ReferenceEqualityComparer.Instance);
        if (_items.All(still.Contains)) return;
        if (Pictures.SelectedItem is not MessageItemViewModel shown || !still.Contains(shown))
        {
            Dismiss();
            return;
        }
        var items = _items.Where(still.Contains).ToList();
        _opening = true;
        foreach (var item in _near) item.SetNear(false);
        _near = [];
        _items = items;
        Pictures.ItemsSource = items;
        Pictures.SelectedIndex = IndexOf(items, shown);
        _opening = false;
        Show(shown);
    }

    /// <summary>The shown item's place in its album, from 1, when it is in one; the view sets it.</summary>
    public Func<MessageItemViewModel, (int At, int Of)?>? AlbumPlace { get; set; }

    /// <summary>Whether the shown item can be pinned or unpinned here; the view sets it. Null: no Pin button.</summary>
    public Func<MessageItemViewModel, bool>? CanPin { get; set; }

    /// <summary>Pin or Unpin, by the item's <see cref="MessageItemViewModel.IsPinned"/>: the view asks the length and pins.</summary>
    public event EventHandler<MessageItemViewModel>? PinClicked;

    /// <summary>Whether a photo or video is shown.</summary>
    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>
    /// Closes and stops the video, on any way out of the chat: another chat, the archive, another
    /// page, the tray, or the chat closing (C3b retest: the video kept playing over the next chat).
    /// Focus goes nowhere then, since the bubble it came from is no longer on screen.
    /// </summary>
    public void Dismiss()
    {
        if (!IsOpen) return;
        _returnFocus = null;
        Close();
    }

    public void Close()
    {
        _opening = false;
        StopVideo();
        foreach (var item in _near) item.SetNear(false);
        _near = [];
        if (_pinWatched is not null) _pinWatched.PropertyChanged -= Shown_PropertyChanged;
        _pinWatched = null;
        Pictures.ItemsSource = null;
        _items = [];
        SavedBar.IsOpen = false;
        _savedFile = null;
        Visibility = Visibility.Collapsed;
        _returnFocus?.Focus(FocusState.Programmatic);
        _returnFocus = null;
    }

    private void Pictures_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_opening && Visibility == Visibility.Visible) Show(Pictures.SelectedItem as MessageItemViewModel);
    }

    private void Show(MessageItemViewModel? item)
    {
        StopVideo();
        var index = Pictures.SelectedIndex;
        var near = new HashSet<MessageItemViewModel>();
        if (index >= 0)
        {
            for (var i = Math.Max(0, index - 1); i <= Math.Min(_items.Count - 1, index + 1); i++) near.Add(_items[i]);
        }
        foreach (var old in _near)
        {
            if (!near.Contains(old)) old.SetNear(false);
        }
        // The box the picture fills, in physical pixels: it is decoded at that size (d17 test).
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var (width, height) = (Pictures.ActualWidth * scale, Pictures.ActualHeight * scale);
        foreach (var now in near)
        {
            if (width > 0 && height > 0) now.SetNear(true, width, height);
            else now.SetNear(true);
            // Its small picture, read once: an album's fifth and later never showed in the chat (UX-CHAT-44).
            now.ShowPicture();
        }
        _near = near;
        // The one shown counts as seen; an album's items came with its grid in the chat.
        item?.CameIntoView();
        SenderText.Text = item?.SenderName ?? string.Empty;
        // In an album, its place too ("2 of 3"), and the item's own caption under the picture: only the
        // item that has one shows it, as on the phone (UX-CHAT-44).
        var place = item is null ? null : AlbumPlace?.Invoke(item);
        TimeText.Text = place is var (at, of)
            ? Helpers.AppStrings.Format("EngineViewerAlbumPlace", item?.Time ?? string.Empty, at, of)
            : item?.Time ?? string.Empty;
        CaptionText.Text = item?.Body ?? string.Empty;
        CaptionBar.Visibility = CaptionText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = item?.FilePath is not null;
        if (_pinWatched is not null) _pinWatched.PropertyChanged -= Shown_PropertyChanged;
        _pinWatched = item;
        if (item is not null) item.PropertyChanged += Shown_PropertyChanged;
        ShowPin();
    }

    private MessageItemViewModel? _pinWatched;

    private void Shown_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _pinWatched)) return;
        if (e.PropertyName == nameof(MessageItemViewModel.IsPinned)) ShowPin();
        // Downloaded while shown: it can be saved now.
        else if (e.PropertyName == nameof(MessageItemViewModel.FilePath)) SaveButton.IsEnabled = _pinWatched?.FilePath is not null;
    }

    /// <summary>A photo or video not here yet: the download, as its pill in the chat (UX-CHAT-40).</summary>
    private void Download_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MessageItemViewModel item) item.Download();
    }

    /// <summary>The ring's cross: the download stops (UX-CHAT-34).</summary>
    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MessageItemViewModel item) item.CancelDownload();
    }

    private void ShowPin()
    {
        var item = _pinWatched;
        PinButton.Visibility = item is not null && CanPin?.Invoke(item) == true ? Visibility.Visible : Visibility.Collapsed;
        var pinned = item?.IsPinned == true;
        PinGlyph.Glyph = pinned ? "\uE77A" : "\uE718";
        var words = Helpers.AppStrings.Get(pinned ? "EngineViewerUnpin" : "EngineViewerPin");
        ToolTipService.SetToolTip(PinButton, words);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PinButton, words);
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_pinWatched is { } item) PinClicked?.Invoke(this, item);
    }

    /// <summary>
    /// At zoom 1 the picture is as large as fits, keeping its shape; zooming enlarges it. Setting the
    /// content's Width and Height instead drew the picture at that box's top left (C3a test).
    /// </summary>
    /// <summary>Zoomed in: the picture is decoded as large as it now shows (d17 test), once the zoom settles.</summary>
    private void Zoom_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!e.IsIntermediate && sender is ScrollViewer { ZoomFactor: > 1.01f, DataContext: MessageItemViewModel item } zoom) item.ZoomViewer(zoom.ZoomFactor);
    }

    private void Zoom_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is ScrollViewer { Content: FrameworkElement content })
        {
            content.MaxWidth = e.NewSize.Width;
            content.MaxHeight = e.NewSize.Height;
        }
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MessageItemViewModel item) Play(item);
    }

    private void Play(MessageItemViewModel item)
    {
        if (item.FilePath is not { } path || !File.Exists(path)) return;
        if (Player is null) FindName(nameof(Player));
        if (Player is null) return;
        StopVideo();
        // Microsoft Learn ("Play audio and video with MediaPlayer"): a player set with SetMediaPlayer is
        // the app's to close. Made here and closed in StopVideo, so its decoder and buffers go with it.
        _player = new MediaPlayer { AutoPlay = true, Source = MediaSource.CreateFromUri(new Uri(path)) };
        Player.SetMediaPlayer(_player);
        Player.Visibility = Visibility.Visible;
        _playback = People.Core.Diagnostics.PerfProbe.PlaybackStarted();
    }

    /// <summary>Learn's order: pause, drop the source, detach the player, then close both.</summary>
    private void StopVideo()
    {
        if (_player is { } player)
        {
            _player = null;
            if (player.PlaybackSession.CanPause) player.Pause();
            var source = player.Source as MediaSource;
            player.Source = null;
            Player?.SetMediaPlayer(null);
            source?.Dispose();
            player.Dispose();
            _playback?.Ended();
            _playback = null;
        }
        if (Player is not null) Player.Visibility = Visibility.Collapsed;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Visibility != Visibility.Visible) return;
        args.Handled = true;
        Close();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveCopy();

    private void Save_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Visibility != Visibility.Visible) return;
        args.Handled = true;
        SaveCopy();
    }

    private string? _savedFile;

    /// <summary>The saved bar's "Open folder": File Explorer on the copy's folder, the copy selected.</summary>
    private async void SavedOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_savedFile is { } file) await Helpers.ReceivedFileLauncher.ShowInFolderAsync(file, null);
    }

    /// <summary>
    /// "Save as": a copy where the user picks, marked as from the internet (SEC-FILE-11). It suggests the
    /// name Save all gives (<see cref="People.Core.Engine.SavedFiles.NameOf"/>): the sent name, else
    /// "Photo" or "Video" and the time, never the media folder's own name (an HD copy's ends in ".hd").
    /// </summary>
    private async void SaveCopy()
    {
        if (Pictures.SelectedItem is not MessageItemViewModel { FilePath: { } path } item || !File.Exists(path)
            || XamlRoot?.ContentIslandEnvironment is not { } environment)
        {
            return;
        }
        var extension = Path.GetExtension(path) is { Length: > 1 } found ? found : ".bin";
        var name = item.Row is { } row ? People.Core.Engine.SavedFiles.NameOf(row, path, Helpers.AppStrings.Get) : path;
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            SuggestedFileName = Path.GetFileNameWithoutExtension(name),
        };
        picker.FileTypeChoices.Add(extension.TrimStart('.').ToUpperInvariant(), [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId));
        var target = await picker.PickSaveFileAsync();
        if (target is null) return;
        try
        {
            using (var input = File.OpenRead(path))
            using (var output = await target.OpenStreamForWriteAsync())
            {
                output.SetLength(0);
                await input.CopyToAsync(output);
            }
            MarkOfTheWeb.Apply(target.Path);
            _savedFile = target.Path;
            SavedBar.Message = Helpers.AppStrings.Get("EngineViewerSaved");
            SavedOpenFolder.Content = Helpers.AppStrings.Get("EngineOpenFolder");
            // Closed and opened again, so Narrator reads it each time.
            SavedBar.IsOpen = false;
            SavedBar.IsOpen = true;
        }
        catch (IOException)
        {
            // The picked place couldn't be written; nothing was saved.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
