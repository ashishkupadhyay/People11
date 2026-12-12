using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using People.Core.Models;

namespace People.Controls;

public sealed partial class MediaTransferControl : UserControl
{
    public static readonly DependencyProperty MediaContentProperty =
        DependencyProperty.Register(
            nameof(MediaContent),
            typeof(MessageContent),
            typeof(MediaTransferControl),
            new PropertyMetadata(null, OnMediaContentChanged));

    /// <summary>True when the user's message failed to send: Retry takes the ring's place (UX-CHAT-29).</summary>
    public static readonly DependencyProperty ShowRetryProperty =
        DependencyProperty.Register(
            nameof(ShowRetry),
            typeof(bool),
            typeof(MediaTransferControl),
            new PropertyMetadata(false, OnShowRetryChanged));

    public event RoutedEventHandler? DownloadRequested;
    public event RoutedEventHandler? CancelRequested;
    public event RoutedEventHandler? CancelUploadRequested;
    public event RoutedEventHandler? RetryRequested;
    public event RoutedEventHandler? PlayPauseRequested;
    /// <summary>The warning glyph of a file that is gone was selected: the page shows why (UX-CHAT-34).</summary>
    public event RoutedEventHandler? UnavailableRequested;

    public MessageContent? MediaContent
    {
        get => (MessageContent?)GetValue(MediaContentProperty);
        set => SetValue(MediaContentProperty, value);
    }

    public bool ShowRetry
    {
        get => (bool)GetValue(ShowRetryProperty);
        set => SetValue(ShowRetryProperty, value);
    }

    public bool UseDarkBackdrop { get; set; } = true;
    public bool AllowDirectDownloadClick { get; set; } = true;
    public bool IsAudioMode { get; set; }
    /// <summary>A video bubble: shows the play glyph once the file is on this PC.</summary>
    public bool IsVideoMode { get; set; }
    public string DownloadToolTip { get; set; } = "Download";
    public string ReadyGlyph { get; set; } = string.Empty;

    private double ContainerSize => UseDarkBackdrop ? 44 : 36;
    private CornerRadius ContainerCornerRadius => new(ContainerSize * 0.5);
    private double RingSize => UseDarkBackdrop ? 40 : 34;
    private double CancelButtonSize => UseDarkBackdrop ? 28 : 24;
    private CornerRadius CancelCornerRadius => new(CancelButtonSize * 0.5);
    private double CancelIconSize => UseDarkBackdrop ? 11 : 10;
    private double ActionIconSize => 18;

    // The dark disc over a photo or video, behind white glyphs. It sits on the image, not on a
    // theme surface, so it is the same in Light and Dark; documents and audio use none.
    private Brush DownloadBackdropBrush => UseDarkBackdrop
        ? new SolidColorBrush(ColorHelper.FromArgb(0x99, 0x00, 0x00, 0x00))
        : new SolidColorBrush(Colors.Transparent);

    private Visibility DarkBackdropVisibility => UseDarkBackdrop ? Visibility.Visible : Visibility.Collapsed;
    private Visibility LightSurfaceVisibility => UseDarkBackdrop ? Visibility.Collapsed : Visibility.Visible;

    private static readonly Lazy<Microsoft.Windows.ApplicationModel.Resources.ResourceLoader> s_strings =
        new(() => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader());

    // The content whose upload this control announces to Narrator, and its last state.
    private MessageContent? _observed;
    private MediaUploadState _lastUploadState;
    private bool _sawUpload;
    // The user pressed Cancel on this upload: Narrator hears "Upload canceled", not a failure.
    private bool _userCancelled;
    // Cancel had focus when pressed: focus waits on the message's row and moves to Retry when it
    // takes Cancel's place, instead of jumping to the composer (UX-KBD-01, retest 2026-12-12).
    private FocusState _focusRetryWhenShown = FocusState.Unfocused;

    // Uploads whose start Narrator has heard. A bubble often appears after its upload began (the
    // file picker closing, a recycled container), so the start is announced when the bubble first
    // sees it, once per upload, and scrolling back to it doesn't repeat it.
    private static readonly ConditionalWeakTable<MessageContent, object> s_announcedStarts = new();
    private static readonly object s_announced = new();

    public MediaTransferControl()
    {
        InitializeComponent();
        Loaded += (_, _) => Observe(MediaContent);
        Unloaded += (_, _) => Observe(null);
        RetrySendButton.RegisterPropertyChangedCallback(VisibilityProperty, OnRetryVisibilityChanged);
    }

    private Visibility ShowInteractiveDownloadButton(bool showDownloadIcon) =>
        (AllowDirectDownloadClick && showDownloadIcon) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowPassiveDownloadIcon(bool showDownloadIcon) =>
        (!AllowDirectDownloadClick && showDownloadIcon) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowReadyGlyph(bool isDownloaded, bool isUploading, bool showRetry) =>
        (isDownloaded && !isUploading && !showRetry && !IsAudioMode && !IsVideoMode && !string.IsNullOrEmpty(ReadyGlyph))
            ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowAudioPlayButton(bool isDownloaded, bool isUploading, bool showRetry) =>
        (isDownloaded && !isUploading && !showRetry && IsAudioMode) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowVideoPlayGlyph(bool isDownloaded, bool isUploading, bool showRetry) =>
        (isDownloaded && !isUploading && !showRetry && IsVideoMode) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowRetryButton(bool showRetry, bool isUploading) =>
        (showRetry && !isUploading) ? Visibility.Visible : Visibility.Collapsed;

    // UX-CHAT-34: download, retry (Refresh) after a failure worth retrying, warning when the file is gone.
    private string DownloadGlyph(MediaDownloadFailure failure) => failure switch
    {
        MediaDownloadFailure.TryAgain => "",
        MediaDownloadFailure.Unavailable => "",
        _ => "",
    };

    private string DownloadButtonName(MediaDownloadFailure failure) => failure switch
    {
        MediaDownloadFailure.TryAgain => s_strings.Value.GetString("MediaDownloadRetryName"),
        MediaDownloadFailure.Unavailable => s_strings.Value.GetString("MediaDownloadUnavailableName"),
        _ => DownloadToolTip,
    };

    /// <summary>The ring's accessible name, "Uploading video, 42 percent" (UX-CHAT-32).</summary>
    private string UploadRingName(double percent, bool indeterminate)
    {
        var kind = MediaKind(MediaContent);
        return indeterminate
            ? string.Format(s_strings.Value.GetString("MediaUploadingNoPercent"), kind)
            : string.Format(s_strings.Value.GetString("MediaUploadingPercent"), kind, (int)Math.Floor(percent));
    }

    private static string MediaKind(MessageContent? content) => s_strings.Value.GetString(content?.Type switch
    {
        MessageContentType.Image => "MediaKindPhoto",
        MessageContentType.Video => "MediaKindVideo",
        MessageContentType.Audio => "MediaKindAudio",
        _ => "MediaKindFile",
    });

    private static void OnMediaContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (MediaTransferControl)d;
        if (control.IsLoaded) control.Observe(e.NewValue as MessageContent);
    }

    private static void OnShowRetryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Narrator hears how an upload it heard in this bubble ended, not about a failed message
        // that scrolls into view.
        var control = (MediaTransferControl)d;
        if (e.NewValue is not true || control._observed == null) return;
        if (control._userCancelled)
        {
            control._userCancelled = false;
            control._sawUpload = false;
            control.Announce("MediaUploadCancelled", AutomationNotificationKind.ActionCompleted);
        }
        else if (control._sawUpload)
        {
            control._sawUpload = false;
            control.Announce("MediaUploadFailed", AutomationNotificationKind.ActionAborted);
        }
    }

    /// <summary>
    /// Follows one content's upload so Narrator hears its start, its end and a failure, not every
    /// percent (UX-CHAT-32, UX-A11Y-05). A recycled container moves to its new content here.
    /// </summary>
    private void Observe(MessageContent? content)
    {
        if (ReferenceEquals(_observed, content)) return;
        if (_observed != null) _observed.PropertyChanged -= OnContentPropertyChanged;
        _observed = content;
        _lastUploadState = content?.UploadState ?? MediaUploadState.None;
        _sawUpload = MediaUploadProgress.IsActiveState(_lastUploadState);
        _userCancelled = false;
        _focusRetryWhenShown = FocusState.Unfocused;
        if (content == null) return;
        content.PropertyChanged += OnContentPropertyChanged;
        if (_sawUpload) AnnounceStart(content);
    }

    private void OnContentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MessageContent.UploadState) || sender is not MessageContent content) return;
        var previous = _lastUploadState;
        var current = content.UploadState;
        _lastUploadState = current;

        bool wasActive = MediaUploadProgress.IsActiveState(previous);
        bool isActive = MediaUploadProgress.IsActiveState(current);
        if (isActive && !wasActive)
        {
            _sawUpload = true;
            AnnounceStart(content);
        }
        else if (!isActive && wasActive)
        {
            // Ended: a Retry is a new upload with its own start.
            s_announcedStarts.Remove(content);
            if (current == MediaUploadState.Uploaded)
            {
                // Sent, or Cancel came too late.
                _sawUpload = false;
                _userCancelled = false;
                _focusRetryWhenShown = FocusState.Unfocused;
                Announce("MediaUploadFinished", AutomationNotificationKind.ActionCompleted);
            }
        }
    }

    private void AnnounceStart(MessageContent content)
    {
        if (!IsShownInRow() || s_announcedStarts.TryGetValue(content, out _)) return;
        s_announcedStarts.AddOrUpdate(content, s_announced);
        Announce("MediaUploadStarted", AutomationNotificationKind.Other);
    }

    private void Announce(string formatKey, AutomationNotificationKind kind)
    {
        if (!IsShownInRow()) return;
        try
        {
            FindAnnouncer()?.RaiseNotificationEvent(
                kind,
                AutomationNotificationProcessing.ImportantMostRecent,
                string.Format(s_strings.Value.GetString(formatKey), MediaKind(_observed)),
                "PeopleMediaUpload");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Upload announcement failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The peer that raises this bubble's notifications. A UserControl has no automation peer
    /// (CreatePeerForElement returns null for it), so before 2026-12-12 Narrator heard nothing:
    /// the message's row speaks instead, or the nearest ancestor that has a peer.
    /// </summary>
    private AutomationPeer? FindAnnouncer()
    {
        if (FindAncestor<SelectorItem>() is { } row && FrameworkElementAutomationPeer.FromElement(row) is { } rowPeer)
        {
            return rowPeer;
        }
        for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement element && FrameworkElementAutomationPeer.FromElement(element) is { } peer) return peer;
        }
        return null;
    }

    /// <summary>
    /// Whether this control is the one the bubble shows. Every message row holds the photo, video,
    /// file and audio sections, each with its own control on the same content, and only the one
    /// for the message's type is visible. Before, the hidden ones spoke too: the photo section,
    /// which never saw the Cancel, said "Couldn't send video" right after "Upload canceled"
    /// (2b retest 4, 2026-12-12).
    /// </summary>
    private bool IsShownInRow()
    {
        for (DependencyObject? node = this; node != null && node is not SelectorItem; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        }
        return true;
    }

    private T? FindAncestor<T>() where T : DependencyObject
    {
        for (var node = VisualTreeHelper.GetParent(this); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T match) return match;
        }
        return null;
    }

    /// <summary>
    /// Cancel and Retry disappear when pressed. Their focus moves to the message's row first, so
    /// it doesn't jump to the composer; after a Cancel it moves on to Retry when Retry appears.
    /// </summary>
    private void HoldFocusInRow(Control button, bool thenRetry)
    {
        var state = button.FocusState;
        if (state == FocusState.Unfocused) return;
        if (FindAncestor<SelectorItem>() is { } row && row.Focus(state))
        {
            _focusRetryWhenShown = thenRetry ? state : FocusState.Unfocused;
        }
    }

    private void OnRetryVisibilityChanged(DependencyObject sender, DependencyProperty dp)
    {
        var state = _focusRetryWhenShown;
        if (state == FocusState.Unfocused || RetrySendButton.Visibility != Visibility.Visible) return;
        _focusRetryWhenShown = FocusState.Unfocused;
        // Only while focus is still where Cancel left it.
        if (XamlRoot != null
            && FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused
            && ReferenceEquals(focused, FindAncestor<SelectorItem>()))
        {
            RetrySendButton.Focus(state);
        }
    }

    private void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AllowDirectDownloadClick) return;
        if (MediaContent?.DownloadFailure == MediaDownloadFailure.Unavailable)
        {
            // Retrying can't work; say why instead (UX-CHAT-34).
            UnavailableRequested?.Invoke(this, e);
        }
        else
        {
            DownloadRequested?.Invoke(this, e);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelRequested?.Invoke(this, e);
    }

    private void CancelUploadButton_Click(object sender, RoutedEventArgs e)
    {
        _userCancelled = true;
        HoldFocusInRow(CancelUploadButton, thenRetry: true);
        CancelUploadRequested?.Invoke(this, e);
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        HoldFocusInRow(RetrySendButton, thenRetry: false);
        RetryRequested?.Invoke(this, e);
    }

    // Cancel and Retry act on the send; the tap must not also open the photo, video or file.
    private void ActionButton_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        PlayPauseRequested?.Invoke(this, e);
    }
}
