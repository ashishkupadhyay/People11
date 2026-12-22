using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using People.Core.Diagnostics;
using Windows.Media.Editing;
using Windows.Storage;

namespace People.Helpers;

/// <summary>
/// Shows a received file's picture in an <see cref="Image"/> from its path (plan-09 C3a), decoded by
/// Windows at the size it is shown (UX-CHAT-25, PERF-IMG-01, SEC-FILE-08): the <c>BitmapImage</c> is
/// in the tree before its source is set, and a file URI lets repeat views share one decode. An
/// animated sticker shows its first frame (plan C3 decision 3). It logs how long a picture took to
/// show after its path came (<c>media-shown</c>, budget 150 ms). View-only.
/// </summary>
internal static class EnginePicture
{
    /// <summary>The file's full path; null shows nothing, so the small picture under it shows.</summary>
    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(EnginePicture), new PropertyMetadata(null, OnPathChanged));

    /// <summary>
    /// The width to decode at: in effective pixels when positive, in physical pixels when negative
    /// (the viewer's cap), the file's own size when 0.
    /// </summary>
    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.RegisterAttached(
        "DecodeWidth", typeof(int), typeof(EnginePicture), new PropertyMetadata(0, OnDecodeWidthChanged));

    /// <summary>
    /// A video that is here: its first frame, decoded at the box's width (C3a test: the bubble kept the
    /// message's small picture after the download). Windows.Media.Editing decodes it in the app, so no
    /// copy of the frame goes to Explorer's thumbnail cache, as <c>StorageFile.GetThumbnailAsync</c>
    /// would leave outside the app's folder (SEC-DATA-08). Null shows nothing.
    /// </summary>
    public static readonly DependencyProperty VideoPathProperty = DependencyProperty.RegisterAttached(
        "VideoPath", typeof(string), typeof(EnginePicture), new PropertyMetadata(null, OnVideoPathChanged));

    public static string? GetVideoPath(DependencyObject element) => (string?)element.GetValue(VideoPathProperty);

    public static void SetVideoPath(DependencyObject element, string? value) => element.SetValue(VideoPathProperty, value);

    public static string? GetPath(DependencyObject element) => (string?)element.GetValue(PathProperty);

    public static void SetPath(DependencyObject element, string? value) => element.SetValue(PathProperty, value);

    public static int GetDecodeWidth(DependencyObject element) => (int)element.GetValue(DecodeWidthProperty);

    public static void SetDecodeWidth(DependencyObject element, int value) => element.SetValue(DecodeWidthProperty, value);

    /// <summary>A document's first page shows its top; a map its middle.</summary>
    public static VerticalAlignment Align(bool top) => top ? VerticalAlignment.Top : VerticalAlignment.Center;

    // x:Bind may set the width after the path, as a recycled bubble gets its new message.
    private static void OnDecodeWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Image image && GetPath(image) is { } path) Show(image, path);
    }

    private static void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Image image) Show(image, e.NewValue as string);
    }

    private static async void OnVideoPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image) return;
        image.Source = null;
        if (e.NewValue is not string path) return;
        var asked = Stopwatch.GetTimestamp();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var clip = await MediaClip.CreateFromFileAsync(file);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var scale = image.XamlRoot?.RasterizationScale ?? 1;
            // The box's width, which x:Bind may set after the path; the bubble's width until then.
            var box = GetDecodeWidth(image) is > 0 and var set ? set : 260;
            var width = (int)Math.Ceiling(box * scale);
            using var frame = await composition.GetThumbnailAsync(TimeSpan.Zero, width, 0, VideoFramePrecision.NearestKeyFrame);
            // A recycled bubble may show another message by now.
            if (!string.Equals(GetVideoPath(image), path, StringComparison.Ordinal)) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(frame);
            if (!string.Equals(GetVideoPath(image), path, StringComparison.Ordinal)) return;
            image.Source = bitmap;
            PerfLog.Stage("video-frame-shown", (long)Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException)
        {
            // A video Windows can't read keeps the small picture under it (SEC-FILE-08).
        }
    }

    private static void Show(Image image, string? path)
    {
        if (path is null || !Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            image.Source = null;
            return;
        }

        var width = GetDecodeWidth(image);
        var bitmap = new BitmapImage
        {
            AutoPlay = false,
            DecodePixelType = width >= 0 ? DecodePixelType.Logical : DecodePixelType.Physical,
            DecodePixelWidth = Math.Abs(width),
        };
        var asked = Stopwatch.GetTimestamp();
        bitmap.ImageOpened += Opened;
        bitmap.ImageFailed += Failed;
        image.Source = bitmap;
        bitmap.UriSource = uri;

        void Opened(object sender, RoutedEventArgs args)
        {
            Unhook();
            PerfLog.Stage("media-shown", (long)Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
        }

        void Failed(object sender, ExceptionRoutedEventArgs args)
        {
            Unhook();
            // A file Windows can't decode keeps the small picture under it (SEC-FILE-08).
            if (ReferenceEquals(image.Source, bitmap)) image.Source = null;
        }

        void Unhook()
        {
            bitmap.ImageOpened -= Opened;
            bitmap.ImageFailed -= Failed;
        }
    }
}
