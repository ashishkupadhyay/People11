using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace People.Helpers;

/// <summary>
/// One width for a dialog whose content comes or changes while it is open: as wide as a dialog may be,
/// or as the window allows (d17 test: the Forward dialog opened narrow and grew as the names came, and
/// its search icon stood off the box's edge). Without it, a <see cref="ContentDialog"/> takes its
/// content's width, between its minimum and maximum. View-only.
/// </summary>
public static class DialogWidth
{
    /// <summary>Gives <paramref name="body"/> the width while <paramref name="dialog"/> is open, and again when the window changes.</summary>
    public static void Keep(ContentDialog dialog, FrameworkElement body)
    {
        void Changed(XamlRoot root, XamlRootChangedEventArgs args) => Fit(root, body);
        dialog.Loaded += (_, _) =>
        {
            Fit(dialog.XamlRoot, body);
            dialog.XamlRoot.Changed += Changed;
        };
        dialog.Unloaded += (_, _) =>
        {
            if (dialog.XamlRoot is { } root) root.Changed -= Changed;
        };
    }

    private static void Fit(XamlRoot? root, FrameworkElement body)
    {
        if (root is null) return;
        var resources = Application.Current.Resources;
        var widest = resources.TryGetValue("ContentDialogMaxWidth", out var most) && most is double max ? max : 548;
        var padding = resources.TryGetValue("ContentDialogPadding", out var value) && value is Thickness thickness ? thickness.Left + thickness.Right : 48;
        // The dialog keeps a margin from the window's edges, and has a border of 1 epx.
        body.Width = Math.Max(0, Math.Min(widest, root.Size.Width - 24) - padding - 2);
    }
}