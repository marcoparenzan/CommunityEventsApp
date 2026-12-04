using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;

namespace SpeakerApp.Services;

/// <summary>The HTML written in the mail editor: cleaning, plain text version and placeholders.</summary>
public static class MailContent
{
    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in new[] { "p", "br", "span", "strong", "b", "em", "i", "u", "s", "a", "img", "ul", "ol", "li", "h2", "h3", "blockquote" })
        {
            sanitizer.AllowedTags.Add(tag);
        }

        sanitizer.AllowedAttributes.Clear();
        foreach (var attribute in new[] { "href", "src", "alt", "width", "style" })
        {
            sanitizer.AllowedAttributes.Add(attribute);
        }

        sanitizer.AllowedCssProperties.Clear();
        foreach (var property in new[] { "color", "background-color", "text-align" })
        {
            sanitizer.AllowedCssProperties.Add(property);
        }

        sanitizer.AllowedSchemes.Clear();
        foreach (var scheme in new[] { "http", "https", "mailto" })
        {
            sanitizer.AllowedSchemes.Add(scheme);
        }

        return sanitizer;
    }

    public static string Clean(string? html) => Sanitizer.Sanitize(html ?? string.Empty).Trim();

    /// <summary>HTML as sent: mail programs need the spacing and the image size written on each element.</summary>
    public static string ToEmailHtml(string? html)
    {
        var document = new HtmlParser().ParseDocument(Clean(html));
        foreach (var paragraph in document.Body!.QuerySelectorAll("p"))
        {
            paragraph.SetAttribute("style", "margin:0;" + paragraph.GetAttribute("style"));
        }

        foreach (var image in document.Body.QuerySelectorAll("img"))
        {
            image.SetAttribute("style", "max-width:100%;height:auto");
        }

        return document.Body.InnerHtml;
    }

    public static string ToText(string? html)
    {
        var text = new StringBuilder();
        Append(new HtmlParser().ParseDocument(Clean(html)).Body!, text);
        return text.ToString().Trim();
    }

    private static void Append(INode node, StringBuilder text)
    {
        if (node is IText content)
        {
            text.Append(content.Data);
            return;
        }

        var element = node as IElement;
        if (element?.LocalName == "li")
        {
            text.Append("- ");
        }

        foreach (var child in node.ChildNodes)
        {
            Append(child, text);
        }

        switch (element?.LocalName)
        {
            case "a" when element.GetAttribute("href") is { Length: > 0 } link && link != element.TextContent:
                text.Append(" (").Append(link).Append(')');
                break;
            case "img":
                text.Append("[immagine: ").Append(element.GetAttribute("src")).Append(']');
                break;
            case "br" when element.ParentElement?.ChildNodes.Length > 1:
            case "p" or "li" or "h2" or "h3" or "blockquote":
                text.Append("\r\n");
                break;
        }
    }

    /// <summary>Replaces {evento} and {nome} in subject, plain text and HTML of one message.</summary>
    public static (string Subject, string Text, string Html) Compose(string subject, string body, string name, string eventName)
    {
        string Fill(string value, bool encode) => value
            .Replace("{evento}", encode ? WebUtility.HtmlEncode(eventName) : eventName, StringComparison.OrdinalIgnoreCase)
            .Replace("{nome}", encode ? WebUtility.HtmlEncode(name) : name, StringComparison.OrdinalIgnoreCase);

        // In the HTML the values are encoded: a name cannot add markup or links.
        return (Fill(subject, false), Fill(ToText(body), false), Fill(ToEmailHtml(body), true));
    }
}
