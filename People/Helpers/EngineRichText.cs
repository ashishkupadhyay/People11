using System;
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
/// Someone else's mention of the user and "@all" also sit on a highlight in the outgoing bubble's colour,
/// with rounded corners, as on Android (UX-CHAT-88, C5 retest). A <see cref="TextHighlighter"/> can't round its corners,
/// so <see cref="Marks"/> draws rounded rectangles on a canvas behind the words, one per line the words
/// take, from where the text puts each letter. The canvas is made only for a bubble with such words; the
/// words stay ordinary runs, so selection and wrapping are the block's own (UX-CHAT-76).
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
        var marks = block.GetValue(MarksProperty) as Marks;
        marks?.Clear();
        if (GetSpans(block) is not { Count: > 0 } spans) return;
        var paragraph = new Paragraph();
        var linkBrush = GetLinkForeground(block);
        var words = GetHighlightForeground(block) is SolidColorBrush { Color.A: > 0 } on ? on : null;
        foreach (var span in spans)
        {
            var run = Styled(new Run { Text = span.Text }, span.Style);
            var highlighted = span.Target is { Highlighted: true } && GetHighlightBackground(block) is not null;
            if (highlighted)
            {
                if (marks is null)
                {
                    marks = new Marks(block);
                    block.SetValue(MarksProperty, marks);
                }
                marks.Runs.Add(run);
                if (words is not null) run.Foreground = words;
            }
            if (span.Target is { } target)
            {
                if (target.Kind == SpanTargetKind.Number || target.Chat is not null)
                {
                    var opens = new Hyperlink();
                    // On the highlight the link takes the highlight's words colour: the link colour is lost on it.
                    Brush? opensBrush = highlighted && words is not null ? words : linkBrush;
                    if (opensBrush is not null) opens.Foreground = opensBrush;
                    opens.Click += (sender, _) => Views.EngineConversationView.Of(block)?.SpanTarget_Click(block, sender, target, span.Text);
                    opens.Inlines.Add(run);
                    paragraph.Inlines.Add(opens);
                }
                else
                {
                    run.FontWeight = FontWeights.SemiBold;
                    // On a highlight the words have the highlight's own colour (set above).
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
        marks?.DrawAfterLayout();
    }

    private static readonly DependencyProperty MarksProperty =
        DependencyProperty.RegisterAttached("Marks", typeof(Marks), typeof(EngineRichText), new PropertyMetadata(null));

    /// <summary>
    /// The rounded highlights of one block: a canvas put first in the block's parent grid, under the words.
    /// The canvas goes in as the words are set, before the bubble's first layout, and the highlights are
    /// drawn when that layout sizes the block: a canvas or highlights added after it asked the whole list
    /// for a second layout pass before the chat's first frame (C5 follow-up). Drawn again after a later
    /// layout for new words, and on a new width.
    /// </summary>
    private sealed class Marks
    {
        // 1.5 epx either side of the letters leaves most of a space between the highlight and the next word,
        // the same on both sides (C5 retest 2: "@all" almost touched the word after it).
        private const double Radius = 4, PadX = 1.5;
        private readonly RichTextBlock _block;
        private Canvas? _layer;
        private bool _waiting;

        public Marks(RichTextBlock block)
        {
            _block = block;
            block.SizeChanged += (_, _) => Draw();
            Layer();
        }

        public List<Run> Runs { get; } = [];

        public void Clear()
        {
            Runs.Clear();
            _layer?.Children.Clear();
        }

        public void DrawAfterLayout()
        {
            // Not laid out yet: its first layout sizes it, and SizeChanged draws them then.
            if (Runs.Count == 0 || _waiting || _block.ActualWidth <= 0) return;
            _waiting = true;
            _block.LayoutUpdated += OnLayoutUpdated;
        }

        /// <summary>The canvas, first in the block's grid; null while the block has no grid.</summary>
        private Canvas? Layer()
        {
            if (_layer is not null || _block.Parent is not Grid grid) return _layer;
            _layer = new Canvas { IsHitTestVisible = false };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_layer, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            grid.Children.Insert(0, _layer);
            return _layer;
        }

        private void OnLayoutUpdated(object? sender, object e)
        {
            _block.LayoutUpdated -= OnLayoutUpdated;
            _waiting = false;
            Draw();
        }

        private void Draw()
        {
            _layer?.Children.Clear();
            if (Runs.Count == 0 || GetHighlightBackground(_block) is not { } fill || Layer() is not { } layer) return;
            People.Core.Diagnostics.PerfProbe.Noted(People.Core.Diagnostics.PerfProbe.LateWork.Highlight);
            foreach (var run in Runs)
            {
                foreach (var line in Lines(run))
                {
                    var mark = new Microsoft.UI.Xaml.Shapes.Rectangle
                    {
                        Width = line.Width + 2 * PadX,
                        Height = line.Height,
                        RadiusX = Radius,
                        RadiusY = Radius,
                        Fill = fill,
                    };
                    Canvas.SetLeft(mark, line.X - PadX);
                    Canvas.SetTop(mark, line.Y);
                    layer.Children.Add(mark);
                }
            }
        }

        /// <summary>Where the run's letters are, one rectangle per line it takes.</summary>
        private static List<Windows.Foundation.Rect> Lines(Run run)
        {
            var lines = new List<Windows.Foundation.Rect>();
            var length = run.Text.Length;
            for (var i = 0; i < length; i++)
            {
                var start = run.ContentStart.GetPositionAtOffset(i, LogicalDirection.Forward).GetCharacterRect(LogicalDirection.Forward);
                // A letter ends where the next one starts. Backward, the rectangle is the letter's own start, which
                // left the last letter out: the highlight ended 2 epx inside it on the right (C5 retest 2).
                var after = run.ContentStart.GetPositionAtOffset(i + 1, LogicalDirection.Forward);
                var end = after.GetCharacterRect(LogicalDirection.Forward);
                if (Math.Abs(end.Y - start.Y) >= 0.5) end = after.GetCharacterRect(LogicalDirection.Backward);
                if (end.X < start.X || start.Height <= 0) continue;
                if (lines.Count > 0 && Math.Abs(lines[^1].Y - start.Y) < 0.5)
                {
                    var last = lines[^1];
                    var right = Math.Max(last.X + last.Width, end.X);
                    var left = Math.Min(last.X, start.X);
                    lines[^1] = new Windows.Foundation.Rect(left, last.Y, right - left, Math.Max(last.Height, start.Height));
                }
                else
                {
                    lines.Add(new Windows.Foundation.Rect(start.X, start.Y, end.X - start.X, start.Height));
                }
            }
            return lines;
        }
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
