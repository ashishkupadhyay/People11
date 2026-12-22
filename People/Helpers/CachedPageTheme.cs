using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace People.Helpers;

/// <summary>
/// Keeps a cached page (<c>NavigationCacheMode</c> Enabled or Required) on the theme of the
/// window it is shown in, as a workaround for a WinUI bug (UX-COLOR-15).
/// <para>
/// A cached page is out of the visual tree while another page is shown. When the theme changes
/// then, as it does from Settings, WinUI only half-updates the page when it comes back: text
/// follows the new theme, but colours that controls set in their visual states (an InfoBar's
/// background, for example) keep the old theme, and <c>PersonPicture</c> drops its photo for the
/// initials (People retest 5, 2026-12-15; reproduced in a bare WinUI app on Windows App SDK
/// 2.5.4-experimental). Setting the page's own <see cref="FrameworkElement.RequestedTheme"/> once
/// it is back in the tree updates everything; setting it while the page is still out of the tree,
/// or switching it away and back, does not.
/// </para>
/// <para>
/// The page only mirrors the theme of its parent, which comes from <c>IThemeService</c> on the
/// window's root, so the theme keeps one source of truth. While the page is shown it follows its
/// parent's changes, including Windows' own when the app follows Windows. Setting the same value
/// again does nothing, so an ordinary navigation costs nothing.
/// </para>
/// </summary>
internal static class CachedPageTheme
{
    /// <summary>Call once from the page's constructor.</summary>
    public static void Follow(FrameworkElement page)
    {
        FrameworkElement? parent = null;

        void OnParentThemeChanged(FrameworkElement sender, object args) => Apply(page, sender);

        page.Loaded += (_, _) =>
        {
            if (parent != null) parent.ActualThemeChanged -= OnParentThemeChanged;
            parent = page.Parent as FrameworkElement ?? VisualTreeHelper.GetParent(page) as FrameworkElement;
            if (parent == null) return;
            Apply(page, parent);
            parent.ActualThemeChanged += OnParentThemeChanged;
        };
        page.Unloaded += (_, _) =>
        {
            // WinUI can raise Unloaded after the Loaded of the page's next visit.
            if (page.IsLoaded) return;
            if (parent != null) parent.ActualThemeChanged -= OnParentThemeChanged;
            parent = null;
        };
    }

    private static void Apply(FrameworkElement page, FrameworkElement parent)
    {
        var theme = parent.ActualTheme;
        if (theme != ElementTheme.Default && page.RequestedTheme != theme)
        {
            page.RequestedTheme = theme;
            // Colours set from code for a theme don't all follow by themselves (plan-09 C2 retest).
            ParticipantAccent.Refresh(page, theme);
        }
    }
}
