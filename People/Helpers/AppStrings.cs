using System;
using Microsoft.Windows.ApplicationModel.Resources;

namespace People.Helpers;

/// <summary>
/// The app's user-visible strings from <c>Strings/en-US/Resources.resw</c> (UX-LOC-01), for code that
/// builds UI in code (dialogs, menus). XAML uses <c>x:Uid</c> instead.
/// </summary>
internal static class AppStrings
{
    private static readonly Lazy<ResourceLoader> s_loader = new(() => new ResourceLoader());

    public static string Get(string key) => s_loader.Value.GetString(key);

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);
}
