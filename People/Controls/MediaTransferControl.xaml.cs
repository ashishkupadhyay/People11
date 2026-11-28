using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
            new PropertyMetadata(null));

    public event RoutedEventHandler? DownloadRequested;
    public event RoutedEventHandler? CancelRequested;
    public event RoutedEventHandler? PlayPauseRequested;

    public MessageContent? MediaContent
    {
        get => (MessageContent?)GetValue(MediaContentProperty);
        set => SetValue(MediaContentProperty, value);
    }

    public bool UseDarkBackdrop { get; set; } = true;
    public bool AllowDirectDownloadClick { get; set; } = true;
    public bool IsAudioMode { get; set; }
    public string DownloadToolTip { get; set; } = "Download";
    public string ReadyGlyph { get; set; } = string.Empty;

    private double ContainerSize => UseDarkBackdrop ? 44 : 36;
    private CornerRadius ContainerCornerRadius => new(ContainerSize * 0.5);
    private double RingSize => UseDarkBackdrop ? 40 : 34;
    private double CancelButtonSize => UseDarkBackdrop ? 28 : 24;
    private CornerRadius CancelCornerRadius => new(CancelButtonSize * 0.5);
    private double CancelIconSize => UseDarkBackdrop ? 11 : 10;
    private double ActionIconSize => 18;

    private Brush DownloadBackdropBrush => UseDarkBackdrop
        ? new SolidColorBrush(ColorHelper.FromArgb(0x99, 0x00, 0x00, 0x00))
        : new SolidColorBrush(Colors.Transparent);

    private Visibility DarkBackdropVisibility => UseDarkBackdrop ? Visibility.Visible : Visibility.Collapsed;
    private Visibility LightSurfaceVisibility => UseDarkBackdrop ? Visibility.Collapsed : Visibility.Visible;

    public MediaTransferControl()
    {
        InitializeComponent();
    }

    private Visibility ShowInteractiveDownloadButton(bool showDownloadIcon) =>
        (AllowDirectDownloadClick && showDownloadIcon) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowPassiveDownloadIcon(bool showDownloadIcon) =>
        (!AllowDirectDownloadClick && showDownloadIcon) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowReadyGlyph(bool isDownloaded) =>
        (isDownloaded && !IsAudioMode && !string.IsNullOrEmpty(ReadyGlyph)) ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowAudioPlayButton(bool isDownloaded) =>
        (isDownloaded && IsAudioMode) ? Visibility.Visible : Visibility.Collapsed;

    private void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (AllowDirectDownloadClick)
        {
            DownloadRequested?.Invoke(this, e);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelRequested?.Invoke(this, e);
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        PlayPauseRequested?.Invoke(this, e);
    }
}
