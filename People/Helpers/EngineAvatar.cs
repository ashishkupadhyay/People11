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
        picture.ProfilePicture = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = (int)side,
            UriSource = new System.Uri(path),
        };
    }
}
