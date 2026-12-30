using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using People.Core.Helpers;
using People.Core.Models;
using People.Views;

namespace People.Helpers;

/// <summary>
/// Attached helpers that paint native WinUI controls (PersonPicture, TextBlock, Border)
/// with theme-aware deterministic participant/chat colors and react automatically to ActualThemeChanged.
/// </summary>
public static class ParticipantAccent
{
    private static readonly SolidColorBrush[] DarkAvatarBgBrushes = BuildBrushes(true, e => e.AvatarBackground);
    private static readonly SolidColorBrush[] DarkAvatarFgBrushes = BuildBrushes(true, e => e.AvatarForeground);
    private static readonly SolidColorBrush[] DarkNameTextBrushes = BuildBrushes(true, e => e.NameText);

    private static readonly SolidColorBrush[] LightAvatarBgBrushes = BuildBrushes(false, e => e.AvatarBackground);
    private static readonly SolidColorBrush[] LightAvatarFgBrushes = BuildBrushes(false, e => e.AvatarForeground);
    private static readonly SolidColorBrush[] LightNameTextBrushes = BuildBrushes(false, e => e.NameText);

    private static readonly SolidColorBrush FallbackGrayBrush = new(Colors.Gray);
    private static readonly SolidColorBrush FallbackWhiteBrush = new(Colors.White);
    private static readonly SolidColorBrush FallbackBlackBrush = new(Colors.Black);

    private static SolidColorBrush[] BuildBrushes(bool isDark, Func<ParticipantColorEntry, RgbColor> selector)
    {
        int count = ParticipantColorHelper.PaletteCount;
        var result = new SolidColorBrush[count];
        for (int i = 0; i < count; i++)
        {
            var entry = ParticipantColorHelper.GetEntryByIndex(i, isDark);
            var rgb = selector(entry);
            result[i] = new SolidColorBrush(ColorHelper.FromArgb(255, rgb.R, rgb.G, rgb.B));
        }
        return result;
    }

    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsHooked",
            typeof(bool),
            typeof(ParticipantAccent),
            new PropertyMetadata(false));

    public static readonly DependencyProperty AvatarSeedProperty =
        DependencyProperty.RegisterAttached(
            "AvatarSeed",
            typeof(string),
            typeof(ParticipantAccent),
            new PropertyMetadata(null, OnAvatarSeedChanged));

    public static string? GetAvatarSeed(DependencyObject obj) => (string?)obj.GetValue(AvatarSeedProperty);
    public static void SetAvatarSeed(DependencyObject obj, string? value) => obj.SetValue(AvatarSeedProperty, value);

    public static readonly DependencyProperty TextSeedProperty =
        DependencyProperty.RegisterAttached(
            "TextSeed",
            typeof(string),
            typeof(ParticipantAccent),
            new PropertyMetadata(null, OnTextSeedChanged));

    public static string? GetTextSeed(DependencyObject obj) => (string?)obj.GetValue(TextSeedProperty);
    public static void SetTextSeed(DependencyObject obj, string? value) => obj.SetValue(TextSeedProperty, value);

    public static readonly DependencyProperty QuoteBorderSeedProperty =
        DependencyProperty.RegisterAttached(
            "QuoteBorderSeed",
            typeof(string),
            typeof(ParticipantAccent),
            new PropertyMetadata(null, OnQuoteBorderSeedChanged));

    public static string? GetQuoteBorderSeed(DependencyObject obj) => (string?)obj.GetValue(QuoteBorderSeedProperty);
    public static void SetQuoteBorderSeed(DependencyObject obj, string? value) => obj.SetValue(QuoteBorderSeedProperty, value);

    public static readonly DependencyProperty QuoteSenderSeedProperty =
        DependencyProperty.RegisterAttached(
            "QuoteSenderSeed",
            typeof(string),
            typeof(ParticipantAccent),
            new PropertyMetadata(null, OnQuoteSenderSeedChanged));

    public static string? GetQuoteSenderSeed(DependencyObject obj) => (string?)obj.GetValue(QuoteSenderSeedProperty);
    public static void SetQuoteSenderSeed(DependencyObject obj, string? value) => obj.SetValue(QuoteSenderSeedProperty, value);

    private static void EnsureHooked(FrameworkElement element)
    {
        if ((bool)element.GetValue(IsHookedProperty))
            return;

        element.SetValue(IsHookedProperty, true);
        element.Loaded += OnElementLoaded;
        element.ActualThemeChanged += OnElementActualThemeChanged;
    }

    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            RefreshElement(element);
        }
    }

    private static void OnElementActualThemeChanged(FrameworkElement sender, object args)
    {
        RefreshElement(sender);
    }

    private static void RefreshElement(FrameworkElement element) => RefreshElement(element, IsDark(element));

    /// <summary>
    /// The theme of the nearest element that sets one, which is what <c>ActualTheme</c> should say. An
    /// element of a cached page that comes back into the tree can still report the old theme when its
    /// <c>Loaded</c> comes, and would be painted with it again (UX-COLOR-15, plan-09 C2 retest).
    /// </summary>
    private static bool IsDark(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { RequestedTheme: not ElementTheme.Default } themed)
            {
                return themed.RequestedTheme == ElementTheme.Dark;
            }
        }
        return element.ActualTheme == ElementTheme.Dark;
    }

    private static void RefreshElement(FrameworkElement element, bool isDark)
    {
        if (element is PersonPicture pp)
        {
            ApplyAvatar(pp, GetAvatarSeed(pp), isDark);
        }
        else if (element is TextBlock tb)
        {
            if (GetQuoteSenderSeed(tb) != null)
            {
                ApplyQuoteSender(tb, GetQuoteSenderSeed(tb), isDark);
            }
            else
            {
                ApplyText(tb, GetTextSeed(tb), isDark);
            }
        }
        else if (element is Border border)
        {
            ApplyQuoteBorder(border, GetQuoteBorderSeed(border), isDark);
        }
    }

    /// <summary>
    /// Paints every element under <paramref name="root"/> that this helper colours for
    /// <paramref name="theme"/>. Called by <see cref="CachedPageTheme"/> when it gives a cached page
    /// its theme: the elements in a list's items kept the old theme's colours, because their own
    /// <c>ActualThemeChanged</c> didn't come (plan-09 C2 retest, 2026-12-22: the chat list's
    /// avatars stayed Light in Dark, while the open chat's header was right). Only on a theme change.
    /// </summary>
    public static void Refresh(DependencyObject root, ElementTheme theme)
    {
        long started = People.Core.Diagnostics.PerfLog.Now;
        bool isDark = theme == ElementTheme.Dark;
        int painted = 0;
        var pending = new System.Collections.Generic.Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is FrameworkElement element && (bool)element.GetValue(IsHookedProperty))
            {
                RefreshElement(element, isDark);
                painted++;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                pending.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
        People.Core.Diagnostics.PerfLog.Stage("theme-repaint", People.Core.Diagnostics.PerfLog.Now - started, painted);
    }

    private static void OnAvatarSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PersonPicture pp)
        {
            EnsureHooked(pp);
            ApplyAvatar(pp, e.NewValue as string, pp.ActualTheme == ElementTheme.Dark);
        }
    }

    private static void OnTextSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock tb)
        {
            EnsureHooked(tb);
            ApplyText(tb, e.NewValue as string, tb.ActualTheme == ElementTheme.Dark);
        }
    }

    private static void OnQuoteBorderSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Border border)
        {
            EnsureHooked(border);
            ApplyQuoteBorder(border, e.NewValue as string, border.ActualTheme == ElementTheme.Dark);
        }
    }

    private static void OnQuoteSenderSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock tb)
        {
            EnsureHooked(tb);
            ApplyQuoteSender(tb, e.NewValue as string, tb.ActualTheme == ElementTheme.Dark);
        }
    }

    /// <summary>
    /// In a contrast theme, names and pictures take Windows' colours from their control and their
    /// bubble, as the rest of the text does (UX-COLOR-16): a colour per person isn't one of its pairs.
    /// </summary>
    private static bool Plain(string? seed) => string.IsNullOrWhiteSpace(seed) || People.Services.ThemeService.IsContrastOn;

    private static void ApplyAvatar(PersonPicture pp, string? seed, bool isDark)
    {
        if (Plain(seed))
        {
            pp.ClearValue(Control.BackgroundProperty);
            pp.ClearValue(Control.ForegroundProperty);
            return;
        }

        int idx = ParticipantColorHelper.GetColorIndex(seed);
        pp.Background = (isDark ? DarkAvatarBgBrushes : LightAvatarBgBrushes)[idx];
        pp.Foreground = (isDark ? DarkAvatarFgBrushes : LightAvatarFgBrushes)[idx];
    }

    private static void ApplyText(TextBlock tb, string? seed, bool isDark)
    {
        if (Plain(seed))
        {
            tb.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        int idx = ParticipantColorHelper.GetColorIndex(seed);
        tb.Foreground = (isDark ? DarkNameTextBrushes : LightNameTextBrushes)[idx];
    }

    private static bool TryParseQuoteSeed(string? encoded, out bool isOutgoing, out bool isGroup, out string seed)
    {
        isOutgoing = false;
        isGroup = false;
        seed = string.Empty;
        if (string.IsNullOrEmpty(encoded)) return false;

        var parts = encoded.Split(':', 3);
        if (parts.Length < 3) return false;
        isOutgoing = parts[0] == "O";
        isGroup = parts[1] == "G";
        seed = parts[2];
        return true;
    }

    private static void ApplyQuoteBorder(Border border, string? encodedSeed, bool isDark)
    {
        if (!TryParseQuoteSeed(encodedSeed, out bool isOutgoing, out bool isGroup, out string seed))
        {
            border.ClearValue(Border.BorderBrushProperty);
            return;
        }

        if (!isOutgoing && isGroup && !Plain(seed))
        {
            int idx = ParticipantColorHelper.GetColorIndex(seed);
            border.BorderBrush = (isDark ? DarkNameTextBrushes : LightNameTextBrushes)[idx];
            return;
        }

        var key = isOutgoing ? "QuotedOutgoingBorderBrush" : "QuotedIncomingBorderBrush";
        border.BorderBrush = ResolveScopedBrush(border, key) ?? FallbackGrayBrush;
    }

    private static void ApplyQuoteSender(TextBlock tb, string? encodedSeed, bool isDark)
    {
        if (!TryParseQuoteSeed(encodedSeed, out bool isOutgoing, out bool isGroup, out string seed))
        {
            tb.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        if (!isOutgoing && isGroup && !Plain(seed))
        {
            int idx = ParticipantColorHelper.GetColorIndex(seed);
            tb.Foreground = (isDark ? DarkNameTextBrushes : LightNameTextBrushes)[idx];
            return;
        }

        var key = isOutgoing ? "QuotedOutgoingSenderBrush" : "QuotedIncomingSenderBrush";
        tb.Foreground = ResolveScopedBrush(tb, key) ?? (isOutgoing ? FallbackWhiteBrush : FallbackBlackBrush);
    }

    private static Brush? ResolveScopedBrush(FrameworkElement element, string key)
    {
        bool inFlyout = element.XamlRoot != null &&
                        FlyoutWindow.CurrentFlyoutWindow?.Content?.XamlRoot == element.XamlRoot;
        if (inFlyout &&
            FlyoutWindow.CurrentFlyoutResources != null &&
            FlyoutWindow.CurrentFlyoutResources.TryGetValue(key, out var flyoutRes) &&
            flyoutRes is Brush fb)
        {
            return fb;
        }

        if (Application.Current.Resources.TryGetValue(key, out var appRes) && appRes is Brush ab)
        {
            return ab;
        }

        return null;
    }
}
