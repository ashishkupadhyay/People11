using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;
using People.Core.Models;

namespace People.ViewModels.Engine;

/// <summary>
/// One of a business message's buttons, as its bubble shows it (plan-09 C4 item 3, UX-CHAT-65).
/// <paramref name="Tip"/> is a link's real host, so a look-alike shows as what it is (SEC-FILE-05).
/// </summary>
public sealed record TemplateButtonItem(TemplateButton Button, string Glyph, string Name, string? Tip)
{
    public string Text => Button.Text;

    public bool Works => Button.Works;
}

/// <summary>
/// A business message's bold title above its words, grey footer below them and buttons across the
/// bottom, as the phone shows them (plan-09 C4 item 3, UX-CHAT-65).
/// </summary>
public sealed partial class MessageItemViewModel
{
    [ObservableProperty] public partial string TemplateTitle { get; private set; } = string.Empty;

    [ObservableProperty] public partial string TemplateFooter { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTemplateButtons))]
    public partial IReadOnlyList<TemplateButtonItem> TemplateButtons { get; private set; } = [];

    public bool HasTemplateTitle => TemplateTitle.Length > 0;

    public bool HasTemplateFooter => TemplateFooter.Length > 0;

    public bool HasTemplateButtons => TemplateButtons.Count > 0;

    private void ShowTemplate(MessageRow row)
    {
        var template = BusinessTemplate.Of(row);
        // A template with only a title shows it as its words (the core's choice): not twice.
        TemplateTitle = template?.Title is { } title && title != row.Text?.Trim() ? title : string.Empty;
        TemplateFooter = template?.Footer ?? string.Empty;
        OnPropertyChanged(nameof(HasTemplateTitle));
        OnPropertyChanged(nameof(HasTemplateFooter));
        var buttons = template?.Buttons ?? [];
        // A new list only when the buttons changed: the bubble would rebuild them for nothing.
        if (!buttons.SequenceEqual(TemplateButtons.Select(item => item.Button)))
        {
            TemplateButtons = buttons.Select(Item).ToArray();
        }
        if (HasTemplateButtons) BubbleMaxWidth = CardBubbleWidth;
    }

    // A link button opens the browser: Segoe Fluent's OpenInNewWindow, as the phone's icon (UX-CHAT-87, C5 retest).
    private TemplateButtonItem Item(TemplateButton button) => button.Action switch
    {
        TemplateAction.Link when button.Host is { } host =>
            new(button, "\uE8A7", Format("EngineOpenLink", button.Text, host), host),
        TemplateAction.Link => new(button, "\uE8A7", Format("EngineTemplateNoLink", button.Text), null),
        TemplateAction.Call => new(button, "\uE717", Format("EngineTemplateCall", button.Text), button.Value),
        TemplateAction.Copy => new(button, "\uE8C8", Format("EngineTemplateCopy", button.Text), null),
        _ => new(button, "\uE97A", Format("EngineTemplateReply", button.Text), null),
    };

    private string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, Text(key), values);

    /// <summary>A button's link, only http or https (SEC-FILE-05); null for any other button.</summary>
    public static Uri? TemplateLink(TemplateButton button) =>
        button is { Action: TemplateAction.Link, Value: { } value } && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri
            : null;

    /// <summary>What a call or copy button puts on the clipboard: People has no calls yet (plan-07).</summary>
    public static string? TemplateCopy(TemplateButton button) =>
        button.Action is TemplateAction.Call or TemplateAction.Copy ? button.Value : null;
}
