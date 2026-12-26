using System.Text.Json;
using People.Core.Models;

namespace People.Core.Engine;

/// <summary>What a business message's button does (plan-09 C4, item 3).</summary>
public enum TemplateAction
{
    /// <summary>Opens a web page: http and https only, its real host shown (SEC-FILE-05).</summary>
    Link,
    /// <summary>A number to call. People has no calls yet (plan-07), so it copies the number.</summary>
    Call,
    /// <summary>A code to copy, such as a coupon.</summary>
    Copy,
    /// <summary>An answer to send. Sending comes in phase D, so it shows, but does nothing yet.</summary>
    Reply,
}

/// <param name="Value">The page, number or code; null for a reply, or a link that isn't a web page.</param>
/// <param name="Host">A link's real host, in its ASCII form, so a look-alike shows as what it is.</param>
public sealed record TemplateButton(TemplateAction Action, string Text, string? Value, string? Host)
{
    /// <summary>A link that can't open, or a reply, shows but does nothing.</summary>
    public bool Works => Action switch
    {
        TemplateAction.Link => Host is not null,
        TemplateAction.Reply => false,
        _ => Value is not null,
    };
}

/// <summary>
/// A business message's bold title, grey footer and buttons across the bottom, as the phone shows
/// them (plan-09 C4, item 3, from Ashish's screenshots). The core reads them from the message's
/// kept <c>raw</c> and passes them in its details as <c>template</c>.
/// </summary>
public sealed record BusinessTemplate(string? Title, string? Footer, IReadOnlyList<TemplateButton> Buttons)
{
    public static BusinessTemplate? Of(MessageRow row)
    {
        // A business message with a picture, video or document above its words is that media (UX-CHAT-91),
        // and keeps its footer and buttons: the core sends them for these four kinds only.
        if (row.Kind is not (MessageKind.Text or MessageKind.Image or MessageKind.Video or MessageKind.Document) || row.Revoked
            || row.Details is not { ValueKind: JsonValueKind.Object } details
            || !details.TryGetProperty("template", out var template) || template.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var buttons = new List<TemplateButton>();
        if (template.TryGetProperty("buttons", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (Button(item) is { } button) buttons.Add(button);
            }
        }
        var title = Words(template, "title");
        var footer = Words(template, "footer");
        return title is null && footer is null && buttons.Count == 0 ? null : new BusinessTemplate(title, footer, buttons);
    }

    private static TemplateButton? Button(JsonElement item)
    {
        if (Words(item, "text") is not { } text) return null;
        switch (Words(item, "kind"))
        {
            case "url":
                var address = Words(item, "url");
                return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.IdnHost.Length > 0
                    ? new TemplateButton(TemplateAction.Link, text, uri.AbsoluteUri, uri.IdnHost)
                    : new TemplateButton(TemplateAction.Link, text, null, null);
            case "call":
                return new TemplateButton(TemplateAction.Call, text, Words(item, "phone"), null);
            case "copy":
                return new TemplateButton(TemplateAction.Copy, text, Words(item, "code"), null);
            default:
                return new TemplateButton(TemplateAction.Reply, text, null, null);
        }
    }

    private static string? Words(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } words
            && !string.IsNullOrWhiteSpace(words)
            ? words.Trim()
            : null;
}
