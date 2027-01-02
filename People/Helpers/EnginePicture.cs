using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using People.Core.Diagnostics;

namespace People.Helpers;

/// <summary>
/// Shows a received file's picture in an <see cref="Image"/> from its path (plan-09 C3a), decoded by
/// Windows at the size it is shown (UX-CHAT-25, PERF-IMG-01, SEC-FILE-08): the <c>BitmapImage</c> is
/// in the tree before its source is set, and a file URI lets repeat views share one decode. An
/// animated sticker shows its first frame (plan C3 decision 3), and a video the JPEG of its first
/// frame (<c>EngineVideoFrames</c>, plan-09 performance). It logs how long a picture took to show after
/// its path came (<c>media-shown</c>, budget 150 ms). View-only.
/// <para>
/// C3a retest budgets: memory rose by about 10 MB with each chat opened, and fell only when .NET next
/// collected, which a small managed heap makes rare. A picture that leaves the tree (another chat, a
/// closed viewer) now drops its decoded pixels at once; it is decoded again if it comes back. And a
/// recycled bubble whose new width comes after its new path is no longer decoded twice.
/// </para>
/// <para>
/// Public: the XAML compiler writes no setter for an internal class's attached properties, so a value
/// written as text in XAML (<c>DecodeWidth="-1600"</c>, outside x:Bind) failed at load. The send panel
/// never loaded and every attach crashed (d8 retest, 2026-12-27; XamlMarkupTests).
/// </para>
/// </summary>
public static class EnginePicture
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

    public static string? GetPath(DependencyObject element) => (string?)element.GetValue(PathProperty);

    public static void SetPath(DependencyObject element, string? value) => element.SetValue(PathProperty, value);

    public static int GetDecodeWidth(DependencyObject element) => (int)element.GetValue(DecodeWidthProperty);

    public static void SetDecodeWidth(DependencyObject element, int value) => element.SetValue(DecodeWidthProperty, value);

    /// <summary>A document's first page shows its top; a map its middle.</summary>
    public static VerticalAlignment Align(bool top) => top ? VerticalAlignment.Top : VerticalAlignment.Center;

    /// <summary>Set once an image's Loaded and Unloaded are followed.</summary>
    private static readonly DependencyProperty FollowedProperty = DependencyProperty.RegisterAttached(
        "Followed", typeof(bool), typeof(EnginePicture), new PropertyMetadata(false));

    // x:Bind may set the width after the path, as a recycled bubble gets its new message. A picture
    // decoded at least as wide already is kept: a second decode would cost time and memory for nothing.
    private static void OnDecodeWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image || GetPath(image) is not { } path) return;
        var width = (int)e.NewValue;
        if (image.Source is BitmapImage { UriSource: { } shown } bitmap && Same(shown, path)
            && width > 0 && bitmap.DecodePixelType == DecodePixelType.Logical && bitmap.DecodePixelWidth >= width) return;
        Show(image, path);
    }

    private static void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image) return;
        Follow(image);
        Show(image, e.NewValue as string);
    }

    private static bool Same(Uri shown, string path) =>
        Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri == shown;

    private static void Follow(Image image)
    {
        if ((bool)image.GetValue(FollowedProperty)) return;
        image.SetValue(FollowedProperty, true);
        image.Unloaded += (_, _) => Release(image);
        // Back in the tree, as a cached page or a chat shown again: its picture is decoded again.
        image.Loaded += (_, _) =>
        {
            if (image.Source is null && GetPath(image) is { } path) Show(image, path);
        };
    }

    /// <summary>Drops the decoded pixels now rather than at the next collection.</summary>
    private static void Release(Image image)
    {
        Waiting.Remove(image);
        if (image.Source is BitmapImage bitmap)
        {
            Loading.Remove(bitmap);
            Ended(bitmap);
            bitmap.UriSource = null;
        }
        image.Source = null;
    }

    // d17: a chat with large photos decoded seven or eight at once, 1.5 to 2.1 s each, and the one on screen
    // waited with the rest. A large file in a bubble now waits its turn behind two; the viewer's never wait.

    /// <summary>A file at least this large is decoded two at a time in the chat.</summary>
    private const long BigBytes = 3 * 1024 * 1024;

    private const int MostBigAtOnce = 2;

    /// <summary>The large files being decoded for bubbles now. UI thread only.</summary>
    private static readonly HashSet<BitmapImage> BigLoading = [];

    /// <summary>Bubbles whose large file waits its turn, in the order they came; their small picture shows meanwhile.</summary>
    private static readonly List<Image> Waiting = [];

    /// <summary>
    /// A large file's decode for a bubble ended, or was dropped: the next waiting one starts. A waiting image
    /// is in the tree or about to be (its Unloaded takes it off the list), so it starts whether or not its
    /// Loaded has come yet (BigPictureDecodeTests: six bubbles set before Loaded kept four waiting).
    /// </summary>
    private static void Ended(BitmapImage bitmap)
    {
        if (!BigLoading.Remove(bitmap)) return;
        while (BigLoading.Count < MostBigAtOnce && Waiting.Count > 0)
        {
            var next = Waiting[0];
            Waiting.RemoveAt(0);
            if (GetPath(next) is { } path) Show(next, path);
        }
    }

    /// <summary>Photos asked for and not yet shown, for the measurements (<see cref="PerfProbe"/>). UI thread only.</summary>
    private static readonly HashSet<BitmapImage> Loading = [];

    /// <summary>A file's size for the measurements; 0 when it can't be read.</summary>
    private static long FileBytes(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    private static void Show(Image image, string? path)
    {
        if (path is null || !Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            // Its pixels and its hold on the file go now: Free up space may be deleting it.
            Release(image);
            return;
        }

        var width = GetDecodeWidth(image);
        Waiting.Remove(image);
        var big = width > 0 && FileBytes(path) >= BigBytes;
        if (big && BigLoading.Count >= MostBigAtOnce)
        {
            Release(image);
            Waiting.Add(image);
            return;
        }
        var bitmap = new BitmapImage
        {
            AutoPlay = false,
            DecodePixelType = width >= 0 ? DecodePixelType.Logical : DecodePixelType.Physical,
            DecodePixelWidth = Math.Abs(width),
        };
        var asked = Stopwatch.GetTimestamp();
        // Measurements (PerfProbe): how many load at once, and how long this one waits to be in the tree.
        if (image.Source is BitmapImage replaced)
        {
            Loading.Remove(replaced);
            Ended(replaced);
        }
        Loading.Add(bitmap);
        if (big) BigLoading.Add(bitmap);
        var atOnce = Loading.Count;
        long inTree = image.IsLoaded ? asked : 0;
        if (inTree == 0) image.Loaded += InTree;
        bitmap.ImageOpened += Opened;
        bitmap.ImageFailed += Failed;
        image.Source = bitmap;
        bitmap.UriSource = uri;

        void InTree(object sender, RoutedEventArgs args)
        {
            image.Loaded -= InTree;
            inTree = Stopwatch.GetTimestamp();
        }

        void Opened(object sender, RoutedEventArgs args)
        {
            Unhook();
            Ended(bitmap);
            PerfProbe.Noted(PerfProbe.LateWork.Picture);
            var total = (long)Stopwatch.GetElapsedTime(asked).TotalMilliseconds;
            PerfLog.Stage("media-shown", total);
            Measured(true, total);
        }

        void Failed(object sender, ExceptionRoutedEventArgs args)
        {
            Unhook();
            Ended(bitmap);
            // A file Windows can't decode keeps the small picture under it (SEC-FILE-08).
            if (ReferenceEquals(image.Source, bitmap)) image.Source = null;
            Measured(false, (long)Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
        }

        void Measured(bool shown, long total)
        {
            if (!Loading.Remove(bitmap)) return;
            var waited = inTree == 0 ? total : (long)Stopwatch.GetElapsedTime(asked, inTree).TotalMilliseconds;
            PerfProbe.PhotoEnded(shown, total, waited, atOnce, bitmap.PixelWidth, bitmap.PixelHeight, bitmap.DecodePixelWidth, FileBytes(path));
        }

        void Unhook()
        {
            image.Loaded -= InTree;
            bitmap.ImageOpened -= Opened;
            bitmap.ImageFailed -= Failed;
        }
    }
}
