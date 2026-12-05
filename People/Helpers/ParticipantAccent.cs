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

    private static void RefreshElement(FrameworkElement element)
    {
        if (element is PersonPicture pp)
        {
            ApplyAvatar(pp, GetAvatarSeed(pp));
        }
        else if (element is TextBlock tb)
        {
            if (GetQuoteSenderSeed(tb) != null)
            {
                ApplyQuoteSender(tb, GetQuoteSenderSeed(tb));
            }
            else
            {
                ApplyText(tb, GetTextSeed(tb));
            }
        }
        else if (element is Border border)
        {
            ApplyQuoteBorder(border, GetQuoteBorderSeed(border));
        }
    }

    private static void OnAvatarSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PersonPicture pp)
        {
            EnsureHooked(pp);
            ApplyAvatar(pp, e.NewValue as string);
        }
    }

    private static void OnTextSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock tb)
        {
            EnsureHooked(tb);
            ApplyText(tb, e.NewValue as string);
        }
    }

    private static void OnQuoteBorderSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Border border)
        {
            EnsureHooked(border);
            ApplyQuoteBorder(border, e.NewValue as string);
        }
    }

    private static void OnQuoteSenderSeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock tb)
        {
            EnsureHooked(tb);
            ApplyQuoteSender(tb, e.NewValue as string);
        }
    }

    private static void ApplyAvatar(PersonPicture pp, string? seed)
    {
        if (string.IsNullOrWhiteSpace(seed))
        {
            pp.ClearValue(Control.BackgroundProperty);
            pp.ClearValue(Control.ForegroundProperty);
            return;
        }

        bool isDark = pp.ActualTheme == ElementTheme.Dark;
        int idx = ParticipantColorHelper.GetColorIndex(seed);
        pp.Background = (isDark ? DarkAvatarBgBrushes : LightAvatarBgBrushes)[idx];
        pp.Foreground = (isDark ? DarkAvatarFgBrushes : LightAvatarFgBrushes)[idx];
    }

    private static void ApplyText(TextBlock tb, string? seed)
    {
        if (string.IsNullOrWhiteSpace(seed))
        {
            tb.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        bool isDark = tb.ActualTheme == ElementTheme.Dark;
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

    private static void ApplyQuoteBorder(Border border, string? encodedSeed)
    {
        if (!TryParseQuoteSeed(encodedSeed, out bool isOutgoing, out bool isGroup, out string seed))
        {
            border.ClearValue(Border.BorderBrushProperty);
            return;
        }

        bool isDark = border.ActualTheme == ElementTheme.Dark;
        if (!isOutgoing && isGroup && !string.IsNullOrWhiteSpace(seed))
        {
            int idx = ParticipantColorHelper.GetColorIndex(seed);
            border.BorderBrush = (isDark ? DarkNameTextBrushes : LightNameTextBrushes)[idx];
            return;
        }

        var key = isOutgoing ? "QuotedOutgoingBorderBrush" : "QuotedIncomingBorderBrush";
        border.BorderBrush = ResolveScopedBrush(border, key) ?? FallbackGrayBrush;
    }

    private static void ApplyQuoteSender(TextBlock tb, string? encodedSeed)
    {
        if (!TryParseQuoteSeed(encodedSeed, out bool isOutgoing, out bool isGroup, out string seed))
        {
            tb.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        bool isDark = tb.ActualTheme == ElementTheme.Dark;
        if (!isOutgoing && isGroup && !string.IsNullOrWhiteSpace(seed))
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
