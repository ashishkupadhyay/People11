using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using People.Core.Engine;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;
using Windows.UI.Core;

namespace People.Views;

/// <summary>
/// The files about to be sent (plan-09 D4b): the view of <see cref="Composer.Attached"/>, made the first
/// time files are attached. What it shows and sends is the composer's; this class only handles keys,
/// focus and its buttons. Add asks the chat for its picker, which owns the window's handle.
/// </summary>
public sealed partial class EngineSendPanel : UserControl
{
    private Composer? _composer;
    private bool _composing;

    /// <summary>The picked video's player, made on Play and closed with it: none lives on after.</summary>
    private MediaPlayer? _player;

    public EngineSendPanel() => InitializeComponent();

    /// <summary>Add: the chat opens the picker for photos and videos.</summary>
    public event EventHandler? AddRequested;

    /// <summary>The panel closed, sent or not: the chat puts the focus back in its box.</summary>
    public event EventHandler? Closed;

    /// <summary>Whether Enter sends, as the message box's setting says (UX-CHAT-20).</summary>
    public bool EnterSends { get; set; } = true;

    public Attachments Attached => _composer?.Attached ?? Empty;

    private static readonly Attachments Empty = new();

    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings = new(() => new());

    /// <summary>Why HD can't be chosen, in the panel's words (<see cref="Attachments.NoHdKey"/>); none while it can.</summary>
    public string? NoHdText(string? key) => key is null ? null : s_strings.Value.GetString(key);

    private static string Words(string key) => s_strings.Value.GetString(key);

    /// <summary>The quality menu's button: its choice (UX-CHAT-131).</summary>
    public string QualityText(SendQuality quality) => Words(quality switch
    {
        SendQuality.Hd => "EngineSendQualityHd/Text",
        SendQuality.Original => "EngineSendQualityOriginal/Text",
        _ => "EngineSendQualityStandard/Text",
    });

    /// <summary>"Photo and video quality: HD", for Narrator.</summary>
    public string QualityName(SendQuality quality) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Words("EngineSendQualityName"), QualityText(quality));

    /// <summary>"HD", or "HD (no difference)" greyed out (a disabled item shows no tooltip; UX-CHAT-131).</summary>
    public string HdText(bool can) => Words(can ? "EngineSendQualityHd/Text" : "EngineSendQualityHdNoDifference");

    /// <summary>"Original (53 MB)": what the photos and videos weigh as they are; "Original (no difference)" greyed out.</summary>
    public string OriginalText(long bytes, bool can) =>
        !can ? Words("EngineSendQualityOriginalNoDifference")
        : bytes > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Words("EngineSendQualityOriginalSize"), MessageText.Size(bytes))
        : QualityText(SendQuality.Original);

    /// <summary>Why Original can't be chosen, for Narrator; none while it can.</summary>
    public string? NoOriginalText(bool can) => can ? null : Words("EngineSendOriginalNoDifference");

    /// <summary>
    /// The line under the file's name (UX-CHAT-131): its size, then what the user should know before Send,
    /// "53 MB · Goes as a document", "53 MB · Includes location", "3 files include location", "Location
    /// removed" (<see cref="Attachments.LocationKey"/>). The other arguments are there so x:Bind runs it
    /// again when they change.
    /// </summary>
    public string Line(AttachedFile? file, string? size, bool goesAsDocument, int located, bool removed)
    {
        if (file is null) return string.Empty;
        var parts = new List<string>(3);
        if (!string.IsNullOrEmpty(size)) parts.Add(size);
        if (goesAsDocument) parts.Add(Words("EngineSendGoesAsDocument"));
        if (Attached.LocationKey(file) is { } key) parts.Add(string.Format(System.Globalization.CultureInfo.CurrentCulture, Words(key), located));
        return string.Join(" \u00B7 ", parts);
    }

    /// <summary>The menu shows the choice as it is now: it changes when a file removed makes it meaningless.</summary>
    private void QualityMenu_Opening(object? sender, object e)
    {
        StandardItem.IsChecked = Attached.Quality == SendQuality.Standard;
        HdItem.IsChecked = Attached.Quality == SendQuality.Hd;
        OriginalItem.IsChecked = Attached.Quality == SendQuality.Original;
    }

    private void Quality_Click(object sender, RoutedEventArgs e) =>
        Attached.Quality = ReferenceEquals(sender, HdItem) ? SendQuality.Hd
            : ReferenceEquals(sender, OriginalItem) ? SendQuality.Original
            : SendQuality.Standard;

    /// <summary>
    /// The InfoBar above the caption (d17 test: the line's "Goes as a document" was missed): what goes as a
    /// document, "This photo will be sent as a document" or "2 of 5 files will be sent as documents".
    /// </summary>
    public bool HasDocuments(int count) => count > 0;

    public string DocumentsTitle(int count)
    {
        var visual = Attached.Files.Count(file => file.IsVisual);
        if (count == 0) return string.Empty;
        if (visual == 1) return Words(FirstDocument()?.IsVideo == true ? "EngineSendAsDocumentVideo" : "EngineSendAsDocumentPhoto");
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, Words(count == 1 ? "EngineSendAsDocumentOne" : "EngineSendAsDocuments"), count, visual);
    }

    /// <summary>Why: "HEIC photos can't be sent as Original pictures.", "It's over WhatsApp's 100 MB limit for videos."; for several, both reasons at once.</summary>
    public string DocumentsWhy(int count)
    {
        if (count != 1 || FirstDocument() is not { } file) return count == 0 ? string.Empty : Words("EngineSendAsDocumentsWhy");
        var format = file.Quality == SendQuality.Original && file.AsItIs == false;
        if (format && file.IsVideo) return Words("EngineSendAsDocumentFormatVideo");
        if (format)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Words("EngineSendAsDocumentFormatPhoto"),
                System.IO.Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant());
        return string.Format(System.Globalization.CultureInfo.CurrentCulture,
            Words(file.IsVideo ? "EngineSendAsDocumentLimitVideo" : "EngineSendAsDocumentLimitPhoto"), MessageText.Size(file.Limit));
    }

    /// <summary>"Use HD instead", or "Use Standard instead" when HD makes no difference; only Original has a choice that helps.</summary>
    public Visibility DocumentsAction(SendQuality quality) => quality == SendQuality.Original ? Visibility.Visible : Visibility.Collapsed;

    public string DocumentsActionText(bool canHd) => Words(canHd ? "EngineSendUseHd" : "EngineSendUseStandard");

    private AttachedFile? FirstDocument() => Attached.Files.FirstOrDefault(file => file.IsVisual && file.GoesAsDocument);

    private void UseInstead_Click(object sender, RoutedEventArgs e) => Attached.Quality = Attached.CanHd ? SendQuality.Hd : SendQuality.Standard;

    /// <summary>Remove: the documents' places come out as they go; the line says "Location removed".</summary>
    private void RemoveLocation_Click(object sender, RoutedEventArgs e) => Attached.RemoveLocation();

    /// <summary>The chat's composer: set once, as the panel is made.</summary>
    public Composer? Composer
    {
        get => _composer;
        set
        {
            if (_composer is not null) _composer.Attached.PropertyChanged -= OnAttachedChanged;
            _composer = value;
            if (_composer is not null) _composer.Attached.PropertyChanged += OnAttachedChanged;
            Bindings.Update();
        }
    }

    /// <summary>Shown: the caption box takes the focus, to type at once.</summary>
    public void Show()
    {
        Visibility = Visibility.Visible;
        CaptionBox.Focus(FocusState.Programmatic);
    }

    public void Hide()
    {
        StopVideo();
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Sent, closed, or the chat changed (the composer closes it then): the panel goes. Another file picked: the video stops.</summary>
    private void OnAttachedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Attachments.IsOpen) && !Attached.IsOpen) Hide();
        else if (e.PropertyName == nameof(Attachments.Selected)) StopVideo();
    }

    /// <summary>Play: the picked video plays in the panel, in place of its frame, until another file is picked or the panel goes.</summary>
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Attached.Selected is not { IsVideo: true } file || !System.IO.File.Exists(file.Path)) return;
        if (Player is null) FindName(nameof(Player));
        if (Player is null) return;
        StopVideo();
        // Microsoft Learn ("Play audio and video with MediaPlayer"): a player set with SetMediaPlayer is the
        // app's to close; StopVideo closes it, so its decoder and buffers go with it.
        _player = new MediaPlayer { AutoPlay = true, Source = MediaSource.CreateFromUri(new Uri(file.Path)) };
        Player.SetMediaPlayer(_player);
        Player.Visibility = Visibility.Visible;
        Still.Visibility = Visibility.Collapsed;
    }

    /// <summary>Learn's order: pause, drop the source, detach the player, then close both; the frame shows again.</summary>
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
        }
        if (Player is not null) Player.Visibility = Visibility.Collapsed;
        Still.Visibility = Visibility.Visible;
    }


    // x:Bind calls these on the panel.
    public string Title(AttachedFile? file) => file?.Name ?? string.Empty;

    /// <summary>The play button over a video's frame. <paramref name="picture"/> is there so x:Bind runs it again when the frame comes.</summary>
    public Visibility IsVideo(AttachedFile? file, string? picture) => file is { IsVideo: true } && picture is not null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The card (glyph, name, "No preview available") while the file has no picture.</summary>
    public Visibility ShowsCard(AttachedFile? file, string? picture) => file is not null && picture is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"PDF · 2.4 MB": a file's type from its name, and its size; a video's says nothing here.</summary>
    public string TypeAndSize(AttachedFile? file)
    {
        if (file is null || file.IsVideo) return string.Empty;
        var extension = System.IO.Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant();
        if (file.SizeText.Length == 0) return extension.Length is > 0 and <= 6 ? extension : string.Empty;
        return extension.Length is > 0 and <= 6 ? $"{extension} · {file.SizeText}" : file.SizeText;
    }

    public Visibility VideoWithoutFrame(AttachedFile? file) => file is { IsVideo: true } ? Visibility.Visible : Visibility.Collapsed;

    public string Glyph(AttachedFile? file) => FileGlyph(file?.Kind ?? OutgoingKind.Document);

    /// <summary>A file's glyph: a document, a sound, a video before its frame is made.</summary>
    public static string FileGlyph(OutgoingKind kind) => kind switch
    {
        OutgoingKind.Audio or OutgoingKind.Voice => "\uE8D6",
        OutgoingKind.Video => "\uE714",
        OutgoingKind.Image => "\uE91B",
        _ => "\uE8A5",
    };

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Esc ends an IME's composition first.
        if (_composing) return;
        args.Handled = true;
        Close();
    }

    /// <summary>Esc or Close: the files go and the first caption is back in the message box.</summary>
    private void Close()
    {
        _composer?.CloseAttachments();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Send_Click(object sender, RoutedEventArgs e) => Send();

    private void Send()
    {
        if (_composer is not { } composer) return;
        _ = composer.SendFilesAsync();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke(this, EventArgs.Empty);

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AttachedFile file) Remove(file);
    }

    private void Strip_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Delete || Attached.Selected is not { } file) return;
        e.Handled = true;
        Remove(file);
    }

    private void Remove(AttachedFile file)
    {
        // The last one closes the panel as Esc does: the first caption is back in the message box.
        if (Attached.Files.Count == 1) Close();
        else Attached.Remove(file);
    }

    private void CaptionBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || _composing || !EnterSends) return;
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
        if ((shift & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down) return;
        e.Handled = true;
        Send();
    }

    private void CaptionBox_CompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _composing = true;

    private void CaptionBox_CompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _composing = false;
}
