using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using People.Core.Engine;
using Windows.UI.Text;

namespace People.Helpers;

/// <summary>
/// A bubble's words in pieces (<see cref="MessageSpans"/>) as the inlines of a <c>RichTextBlock</c>
/// (UX-CHAT-67): bold, italic, strikethrough, a fixed-width font for code, and web links. A link is
/// a <see cref="Hyperlink"/> with its <see cref="Hyperlink.NavigateUri"/>, which WinUI opens in the
/// browser; <see cref="MessageSpans"/> lets only <c>http</c> and <c>https</c> through (SEC-FILE-05).
/// Only bubbles with formatting or links use this: plain words stay a <c>TextBlock</c> (PERF-LIST-04).
/// A mention with a chat and a phone number are hyperlinks without a page: the open chat handles their
/// click (<see cref="Views.EngineConversationView"/>, UX-CHAT-76). A mention without one and "@all" are
/// in the link colour and semibold, so that colour isn't all that marks them (UX-A11Y-10).
/// Someone else's mention of the user and "@all" also sit on a highlight, as on the phone (C5 test): one
/// <see cref="TextHighlighter"/> for the bubble, made only for these rare words, with no element of its
/// own. Its corners are square: a text highlight has no rounded ones (UX-CHAT-76).
/// </summary>
public static class EngineRichText
{
    private static readonly FontFamily Mono = new("Consolas");

    public static readonly DependencyProperty SpansProperty =
        DependencyProperty.RegisterAttached("Spans", typeof(IReadOnlyList<MessageSpan>), typeof(EngineRichText), new PropertyMetadata(null, OnChanged));

    public static IReadOnlyList<MessageSpan>? GetSpans(DependencyObject element) => (IReadOnlyList<MessageSpan>?)element.GetValue(SpansProperty);

    public static void SetSpans(DependencyObject element, IReadOnlyList<MessageSpan>? value) => element.SetValue(SpansProperty, value);

    /// <summary>The links' colour where the theme's link colour can't be read, as on an accent-coloured bubble.</summary>
    public static readonly DependencyProperty LinkForegroundProperty =
        DependencyProperty.RegisterAttached("LinkForeground", typeof(Brush), typeof(EngineRichText), new PropertyMetadata(null, OnChanged));

    public static Brush? GetLinkForeground(DependencyObject element) => (Brush?)element.GetValue(LinkForegroundProperty);

    public static void SetLinkForeground(DependencyObject element, Brush? value) => element.SetValue(LinkForegroundProperty, value);

    /// <summary>The colour of a mention that opens nothing, and of "@all": the bubble's link colour.</summary>
    public static readonly DependencyProperty MentionForegroundProperty =
        DependencyProperty.RegisterAttached("MentionForeground", typeof(Brush), typeof(EngineRichText), new PropertyMetadata(null, OnChanged));

    public static Brush? GetMentionForeground(DependencyObject element) => (Brush?)element.GetValue(MentionForegroundProperty);

    public static void SetMentionForeground(DependencyObject element, Brush? value) => element.SetValue(MentionForegroundProperty, value);

    /// <summary>The highlight under a mention of the user and "@all": a theme resource, so a theme change sets it again.</summary>
    public static readonly DependencyProperty HighlightBackgroundProperty =
        DependencyProperty.RegisterAttached("HighlightBackground", typeof(Brush), typeof(EngineRichText), new PropertyMetadata(null, OnChanged));

    public static Brush? GetHighlightBackground(DependencyObject element) => (Brush?)element.GetValue(HighlightBackgroundProperty);

    public static void SetHighlightBackground(DependencyObject element, Brush? value) => element.SetValue(HighlightBackgroundProperty, value);

    /// <summary>The words on that highlight in a contrast theme; transparent keeps the bubble's own colour.</summary>
    public static readonly DependencyProperty HighlightForegroundProperty =
        DependencyProperty.RegisterAttached("HighlightForeground", typeof(Brush), typeof(EngineRichText), new PropertyMetadata(null, OnChanged));

    public static Brush? GetHighlightForeground(DependencyObject element) => (Brush?)element.GetValue(HighlightForegroundProperty);

    public static void SetHighlightForeground(DependencyObject element, Brush? value) => element.SetValue(HighlightForegroundProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBlock block) return;
        block.Blocks.Clear();
        if (block.TextHighlighters.Count > 0) block.TextHighlighters.Clear();
        if (GetSpans(block) is not { Count: > 0 } spans) return;
        var paragraph = new Paragraph();
        var linkBrush = GetLinkForeground(block);
        TextHighlighter? highlighter = null;
        var at = 0;
        foreach (var span in spans)
        {
            var run = Styled(new Run { Text = span.Text }, span.Style);
            var highlighted = span.Target is { Highlighted: true } && GetHighlightBackground(block) is not null;
            if (highlighted)
            {
                highlighter ??= new TextHighlighter
                {
                    Background = GetHighlightBackground(block),
                    // A highlight without words of its own colour draws them black, also in Dark.
                    Foreground = GetHighlightForeground(block) is SolidColorBrush { Color.A: > 0 } words ? words : block.Foreground,
                };
                highlighter.Ranges.Add(new TextRange { StartIndex = at, Length = span.Text.Length });
            }
            at += span.Text.Length;
            if (span.Target is { } target)
            {
                if (target.Kind == SpanTargetKind.Number || target.Chat is not null)
                {
                    var opens = new Hyperlink();
                    if (linkBrush is not null) opens.Foreground = linkBrush;
                    opens.Click += (sender, _) => Views.EngineConversationView.Of(block)?.SpanTarget_Click(block, sender, target, span.Text);
                    opens.Inlines.Add(run);
                    paragraph.Inlines.Add(opens);
                }
                else
                {
                    run.FontWeight = FontWeights.SemiBold;
                    // On a highlight the words keep the bubble's colour, as on the phone.
                    if (!highlighted && (linkBrush ?? GetMentionForeground(block)) is { } brush) run.Foreground = brush;
                    paragraph.Inlines.Add(run);
                }
            }
            else if (span.Link is { } uri)
            {
                var link = new Hyperlink { NavigateUri = uri };
                if (linkBrush is not null) link.Foreground = linkBrush;
                link.Inlines.Add(run);
                paragraph.Inlines.Add(link);
            }
            else
            {
                paragraph.Inlines.Add(run);
            }
        }
        block.Blocks.Add(paragraph);
        if (highlighter is not null) block.TextHighlighters.Add(highlighter);
    }

    private static Run Styled(Run run, SpanStyle style)
    {
        if (style.HasFlag(SpanStyle.Bold)) run.FontWeight = FontWeights.Bold;
        if (style.HasFlag(SpanStyle.Italic)) run.FontStyle = FontStyle.Italic;
        if (style.HasFlag(SpanStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;
        if (style.HasFlag(SpanStyle.Mono)) run.FontFamily = Mono;
        return run;
    }
}
