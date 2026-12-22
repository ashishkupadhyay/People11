using Microsoft.UI.Xaml;
using People.Core.Models;

namespace People.Helpers;

/// <summary>
/// Which double tick shows, for <c>x:Bind</c> in the new core's list and chat (plan-09 C2 test).
/// Each colour is a <c>{ThemeResource}</c> in XAML, so it follows the page's theme: the old
/// converter took its grey from the application's resources, which stayed dark in a Light page
/// and left the ticks barely visible (UX-COLOR-01). Visibility, not bool: the XAML compiler can't
/// cast a function's bool to Visibility.
/// </summary>
public static class EngineTicks
{
    public static Visibility IsRead(MessageStatus status) =>
        status == MessageStatus.Read ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility IsNotRead(MessageStatus status) =>
        status == MessageStatus.Read ? Visibility.Collapsed : Visibility.Visible;
}
