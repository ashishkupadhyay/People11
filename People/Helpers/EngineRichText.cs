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

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBlock block) return;
        block.Blocks.Clear();
        if (GetSpans(block) is not { Count: > 0 } spans) return;
        var paragraph = new Paragraph();
        var linkBrush = GetLinkForeground(block);
        foreach (var span in spans)
        {
            var run = Styled(new Run { Text = span.Text }, span.Style);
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
                    if ((linkBrush ?? GetMentionForeground(block)) is { } brush) run.Foreground = brush;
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
