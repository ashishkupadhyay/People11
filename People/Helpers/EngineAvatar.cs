using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace People.Helpers;

/// <summary>
/// A profile photo from the new core's avatars folder on a <see cref="PersonPicture"/> (plan-09 C3b):
/// decoded at the control's own size (PERF-IMG-01), and the initials show while there is none. Each
/// new photo has a new file name, so a decoded old one never shows for a new one.
/// </summary>
public static class EngineAvatar
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(EngineAvatar), new PropertyMetadata(null, OnPathChanged));

    /// <summary>
    /// The name a <see cref="PersonPicture"/> makes initials from: none for a number, hidden or not,
    /// so someone without a name gets the person glyph, not digits (C3c retest, 2026-12-23).
    /// </summary>
    public static string? Name(string? shown) => People.Core.Helpers.PhoneNumberHelper.IsPhoneNumber(shown) ? null : shown;

    public static string? GetPath(DependencyObject obj) => (string?)obj.GetValue(PathProperty);

    public static void SetPath(DependencyObject obj, string? value) => obj.SetValue(PathProperty, value);

    private static void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PersonPicture picture) return;
        if (e.NewValue is not string { Length: > 0 } path || !System.IO.Path.IsPathFullyQualified(path))
        {
            picture.ProfilePicture = null;
            return;
        }
        var side = double.IsNaN(picture.Width) || picture.Width <= 0 ? 48 : picture.Width;
        // A file that is gone fails to open; the initials stay.
        var photo = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = (int)side,
        };
        // Measurements (PerfProbe): a photo decoded while a chat opens can ask for another layout.
        photo.ImageOpened += (_, _) => People.Core.Diagnostics.PerfProbe.Noted(People.Core.Diagnostics.PerfProbe.LateWork.Photo);
        photo.UriSource = new System.Uri(path);
        picture.ProfilePicture = photo;
    }
}
