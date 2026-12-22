using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;

namespace People.Helpers;

public static partial class LinkifyHelper
{
    [GeneratedRegex(@"(https?:\/\/[^\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached(
            "Text",
            typeof(string),
            typeof(LinkifyHelper),
            new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject obj) => (string?)obj.GetValue(TextProperty);
    public static void SetText(DependencyObject obj, string? value) => obj.SetValue(TextProperty, value);

    /// <summary>
    /// The links' colour where the theme's link colour can't be read, as on an accent-coloured bubble
    /// (plan-09 C2 test). Unset, links keep the theme's colour. They are underlined either way.
    /// </summary>
    public static readonly DependencyProperty LinkForegroundProperty =
        DependencyProperty.RegisterAttached(
            "LinkForeground",
            typeof(Microsoft.UI.Xaml.Media.Brush),
            typeof(LinkifyHelper),
            new PropertyMetadata(null, OnLinkForegroundChanged));

    public static Microsoft.UI.Xaml.Media.Brush? GetLinkForeground(DependencyObject obj) => (Microsoft.UI.Xaml.Media.Brush?)obj.GetValue(LinkForegroundProperty);
    public static void SetLinkForeground(DependencyObject obj, Microsoft.UI.Xaml.Media.Brush? value) => obj.SetValue(LinkForegroundProperty, value);

    private static void OnLinkForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBlock rtb || e.NewValue is not Microsoft.UI.Xaml.Media.Brush brush) return;
        foreach (var block in rtb.Blocks)
        {
            if (block is not Paragraph paragraph) continue;
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is Hyperlink hyperlink) hyperlink.Foreground = brush;
            }
        }
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBlock rtb) return;

        rtb.Blocks.Clear();
        var text = e.NewValue as string;
        if (string.IsNullOrEmpty(text)) return;

        var paragraph = new Paragraph();
        if (!text.Contains("http", StringComparison.OrdinalIgnoreCase))
        {
            paragraph.Inlines.Add(new Run { Text = text });
            rtb.Blocks.Add(paragraph);
            return;
        }

        var matches = UrlRegex().Matches(text);
        int lastIndex = 0;

        foreach (Match match in matches)
        {
            if (match.Index > lastIndex)
            {
                paragraph.Inlines.Add(new Run { Text = text.Substring(lastIndex, match.Index - lastIndex) });
            }

            var urlStr = match.Value;
            var hyperlink = new Hyperlink();
            if (GetLinkForeground(rtb) is { } linkForeground) hyperlink.Foreground = linkForeground;
            hyperlink.Inlines.Add(new Run { Text = urlStr });
            hyperlink.Click += async (s, args) =>
            {
                if (Uri.TryCreate(urlStr, UriKind.Absolute, out var uri))
                {
                    try
                    {
                        await Launcher.LaunchUriAsync(uri);
                    }
                    catch
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = urlStr,
                                UseShellExecute = true
                            });
                        }
                        catch { }
                    }
                }
            };
            paragraph.Inlines.Add(hyperlink);

            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < text.Length)
        {
            paragraph.Inlines.Add(new Run { Text = text.Substring(lastIndex) });
        }

        rtb.Blocks.Add(paragraph);
    }
}

