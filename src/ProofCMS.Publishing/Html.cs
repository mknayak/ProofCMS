using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProofCMS.Publishing;

/// <summary>
/// HTML building blocks shared by the theme filters: escaping, safe URLs, images, links and rich text.
/// Moved unchanged from the C# renderer that the default theme replaced, so output stays the same.
/// </summary>
internal static partial class Html
{
    internal static string? S(JsonObject o, string k) =>
        o[k] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    internal static string? Img(JsonNode? n)
    {
        if (n is not JsonObject o || S(o, "url") is not string url) return null;
        var sb = new StringBuilder("<img src=\"").Append(E(url)).Append("\" alt=\"").Append(E(S(o, "alt") ?? "")).Append('"');
        if (o["width"] is JsonValue w) sb.Append(" width=\"").Append(E(w.ToString())).Append('"');
        if (o["height"] is JsonValue h) sb.Append(" height=\"").Append(E(h.ToString())).Append('"');
        return sb.Append(" loading=\"lazy\">").ToString();
    }

    internal static string Link(JsonObject o, string? cls)
    {
        var url = Href(o) ?? "#";
        var label = S(o, "label") ?? S(o, "title") ?? url;
        return $"<a{(cls is null ? "" : $" class=\"{cls}\"")} href=\"{E(SafeUrl(url))}\"{NewTab(o)}>{E(label)}</a>";
    }

    /// <summary>Where a link points: the published Link's href, else a plain url (older content and page references).</summary>
    internal static string? Href(JsonObject o) => S(o, "href") ?? S(o, "url");

    internal static string NewTab(JsonObject o) =>
        o["new_tab"] is JsonValue v && v.GetValueKind() == JsonValueKind.True ? " target=\"_blank\" rel=\"noopener\"" : "";

    internal static string SafeUrl(string url) =>
        url.StartsWith('/') || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || url.StartsWith('#') ? url : "#";

    internal static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>
    /// Rich text: allowlisted HTML (when the text starts with a block tag) or the Markdown subset.
    /// Either way everything is escaped first and only bare allowlisted tags (and a with a safe href) come back.
    /// </summary>
    internal static string RichText(string text) =>
        HtmlBlockStart().IsMatch(text) ? Allowlisted(E(text)) : Markdown(text);

    private static string Allowlisted(string escaped)
    {
        var s = AllowedTagRegex().Replace(escaped, m => $"<{m.Groups[1].Value}{m.Groups[2].Value.ToLowerInvariant()}>");
        s = EscapedAnchorRegex().Replace(s, m =>
        {
            var url = WebUtility.HtmlDecode(WebUtility.HtmlDecode(m.Groups[1].Value));
            return $"<a href=\"{E(SafeUrl(url))}\">";
        });
        return s.Replace("&lt;/a&gt;", "</a>");
    }

    /// <summary>Small, safe Markdown subset: headings, paragraphs, lists, bold, italic, links. Raw HTML is escaped.</summary>
    internal static string Markdown(string md)
    {
        var sb = new StringBuilder();
        var inList = false;
        var para = new List<string>();
        void FlushPara()
        {
            if (para.Count == 0) return;
            sb.Append("<p>").Append(Inline(string.Join(" ", para))).Append("</p>");
            para.Clear();
        }
        foreach (var raw in md.Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            var h = HeadingRegex().Match(line);
            var li = ListRegex().Match(line);
            if (line.Length == 0) { FlushPara(); if (inList) { sb.Append("</ul>"); inList = false; } continue; }
            if (h.Success)
            {
                FlushPara();
                if (inList) { sb.Append("</ul>"); inList = false; }
                var level = Math.Clamp(h.Groups[1].Length, 2, 4);
                sb.Append($"<h{level}>").Append(Inline(h.Groups[2].Value)).Append($"</h{level}>");
            }
            else if (li.Success)
            {
                FlushPara();
                if (!inList) { sb.Append("<ul>"); inList = true; }
                sb.Append("<li>").Append(Inline(li.Groups[1].Value)).Append("</li>");
            }
            else para.Add(line.Trim());
        }
        FlushPara();
        if (inList) sb.Append("</ul>");
        return sb.ToString();
    }

    private static string Inline(string s)
    {
        var e = E(s);
        e = LinkRegex().Replace(e, m => $"<a href=\"{(SafeUrl(WebUtility.HtmlDecode(m.Groups[2].Value)) == "#" ? "#" : m.Groups[2].Value)}\">{m.Groups[1].Value}</a>");
        e = BoldRegex().Replace(e, "<strong>$1</strong>");
        e = ItalicRegex().Replace(e, "<em>$1</em>");
        return Allowlisted(e);
    }

    [GeneratedRegex(@"^\s*<(p|h[2-4]|ul|ol|blockquote|pre)>", RegexOptions.IgnoreCase)] private static partial Regex HtmlBlockStart();
    [GeneratedRegex(@"&lt;(/?)(p|h2|h3|h4|ul|ol|li|strong|em|blockquote|code|pre|br)\s*/?&gt;", RegexOptions.IgnoreCase)] private static partial Regex AllowedTagRegex();
    [GeneratedRegex(@"&lt;a\s+href=&quot;([^&]*(?:&amp;[^&]*)*)&quot;\s*&gt;", RegexOptions.IgnoreCase)] private static partial Regex EscapedAnchorRegex();
    [GeneratedRegex("^[a-z][a-z0-9-]{0,30}$")] internal static partial Regex VariantRegex();
    [GeneratedRegex("^#[0-9a-fA-F]{3,8}$")] internal static partial Regex AccentRegex();
    [GeneratedRegex("[^A-Za-z0-9_-]")] internal static partial Regex IdSafeRegex();
    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex HeadingRegex();
    [GeneratedRegex(@"^\s*[-*]\s+(.*)$")] private static partial Regex ListRegex();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRegex();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex BoldRegex();
    [GeneratedRegex(@"(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])")] private static partial Regex ItalicRegex();
}
