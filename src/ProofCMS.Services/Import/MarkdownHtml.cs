using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// Markdown to HTML for import packages, so a body written in Markdown goes through the same HtmlBlocks conversion as HTML.
// Covers what converters and AI tools write: ATX headings, paragraphs, emphasis, links, images, inline code, fenced and
// indented code (```mermaid becomes a diagram), block quotes, GitHub alerts (> [!TIP]) as callouts, nested lists, pipe
// tables, rules and raw HTML blocks. Anything it doesn't know stays as text.
// ------------------------------------------------------------------------------------------------------------------

public static partial class MarkdownHtml
{
    public static string ToHtml(string markdown)
    {
        var lines = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n').ToList();
        var sb = new StringBuilder();
        Blocks(lines, sb);
        return sb.ToString();
    }

    /// <summary>Converts Markdown and then the HTML into body blocks.</summary>
    public static ConvertedBody ToBlocks(string markdown) => HtmlBlocks.Convert(ToHtml(markdown));

    private static readonly HashSet<string> HtmlBlockTags =
    [
        "div", "section", "aside", "article", "figure", "table", "pre", "details", "p", "ul", "ol", "dl", "blockquote", "h1", "h2", "h3", "h4",
        "h5", "h6", "iframe", "script", "style", "video", "audio", "picture", "img", "hr", "header", "footer", "nav", "form", "svg", "center",
    ];

    private static void Blocks(List<string> lines, StringBuilder sb)
    {
        var para = new List<string>();
        void FlushPara()
        {
            if (para.Count == 0) return;
            Paragraph(para, sb);
            para.Clear();
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) { FlushPara(); continue; }

            // Fenced code: ``` or ~~~, with the language as the first word of the info string.
            if (FenceOpen().Match(line) is { Success: true } fence)
            {
                FlushPara();
                var marker = fence.Groups[2].Value;
                var info = fence.Groups[3].Value.Trim();
                var indent = fence.Groups[1].Value.Length;
                var code = new List<string>();
                i++;
                for (; i < lines.Count; i++)
                {
                    var l = lines[i];
                    var t = l.TrimStart();
                    if (t.StartsWith(marker, StringComparison.Ordinal) && t.TrimEnd().All(c => c == marker[0]) && t.TrimEnd().Length >= marker.Length) break;
                    code.Add(StripIndent(l, indent));
                }
                var lang = info.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('{', '}', '.');
                var cls = string.IsNullOrEmpty(lang) ? "" : $" class=\"language-{WebUtility.HtmlEncode(lang)}\"";
                sb.Append($"<pre><code{cls}>{WebUtility.HtmlEncode(string.Join('\n', code))}</code></pre>\n");
                continue;
            }

            // Indented code, when no paragraph is open.
            if (para.Count == 0 && line.StartsWith("    ", StringComparison.Ordinal))
            {
                var code = new List<string>();
                for (; i < lines.Count && (lines[i].StartsWith("    ", StringComparison.Ordinal) || lines[i].Trim().Length == 0); i++) code.Add(lines[i].Length >= 4 ? lines[i][4..] : "");
                i--;
                while (code.Count > 0 && code[^1].Trim().Length == 0) code.RemoveAt(code.Count - 1);
                sb.Append($"<pre><code>{WebUtility.HtmlEncode(string.Join('\n', code))}</code></pre>\n");
                continue;
            }

            if (Heading().Match(line) is { Success: true } h)
            {
                FlushPara();
                var level = h.Groups[1].Value.Length;
                sb.Append($"<h{level}>{Inline(h.Groups[2].Value)}</h{level}>\n");
                continue;
            }

            if (Rule().IsMatch(line))
            {
                FlushPara();
                sb.Append("<hr>\n");
                continue;
            }

            // A pipe table: a header row, then a row of dashes.
            if (line.Contains('|') && i + 1 < lines.Count && TableDivider().IsMatch(lines[i + 1]))
            {
                FlushPara();
                var header = Cells(line);
                i += 2;
                var rows = new List<List<string>>();
                for (; i < lines.Count && lines[i].Trim().Length > 0 && lines[i].Contains('|'); i++) rows.Add(Cells(lines[i]));
                i--;
                sb.Append("<table><thead><tr>");
                foreach (var c in header) sb.Append($"<th>{Inline(c)}</th>");
                sb.Append("</tr></thead><tbody>");
                foreach (var r in rows)
                {
                    sb.Append("<tr>");
                    foreach (var c in r) sb.Append($"<td>{Inline(c)}</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>\n");
                continue;
            }

            if (Quote().IsMatch(line))
            {
                FlushPara();
                var inner = new List<string>();
                for (; i < lines.Count && Quote().IsMatch(lines[i]); i++) inner.Add(Quote().Replace(lines[i], "", 1));
                i--;
                if (inner.Count > 0 && Alert().Match(inner[0]) is { Success: true } alert)
                {
                    var kind = alert.Groups[1].Value.ToUpperInvariant();
                    var tone = kind switch { "TIP" => "tip", "WARNING" => "warning", "CAUTION" => "danger", _ => "info" };
                    var title = char.ToUpperInvariant(kind[0]) + kind[1..].ToLowerInvariant();
                    var rest = alert.Groups[2].Value.Trim();
                    inner.RemoveAt(0);
                    if (rest.Length > 0) inner.Insert(0, rest);
                    var body = new StringBuilder();
                    Blocks(inner, body);
                    sb.Append($"<div class=\"callout callout-{tone}\"><strong>{title}</strong>{body}</div>\n");
                    continue;
                }
                var quoted = new StringBuilder();
                Blocks(inner, quoted);
                sb.Append($"<blockquote>{quoted}</blockquote>\n");
                continue;
            }

            // A list may interrupt a paragraph when it is a bullet list or an ordered list starting at 1 (as in CommonMark).
            if (ListItem().Match(line) is { Success: true } li && li.Groups[3].Value.Trim().Length > 0
                && (para.Count == 0 || !char.IsDigit(li.Groups[2].Value[0]) || li.Groups[2].Value.TrimEnd('.', ')') == "1"))
            {
                FlushPara();
                i = List(lines, i, sb) - 1;
                continue;
            }

            // A raw HTML block runs to the next blank line (or, for pre, script and style, to the closing tag).
            if (para.Count == 0 && HtmlOpen().Match(line) is { Success: true } html && HtmlBlockTags.Contains(html.Groups[1].Value.ToLowerInvariant()))
            {
                var tag = html.Groups[1].Value.ToLowerInvariant();
                var raw = new List<string>();
                if (tag is "pre" or "script" or "style")
                {
                    for (; i < lines.Count; i++)
                    {
                        raw.Add(lines[i]);
                        if (lines[i].Contains($"</{tag}>", StringComparison.OrdinalIgnoreCase)) break;
                    }
                }
                else
                {
                    for (; i < lines.Count && lines[i].Trim().Length > 0; i++) raw.Add(lines[i]);
                    i--;
                }
                sb.Append(string.Join('\n', raw)).Append('\n');
                continue;
            }

            para.Add(line);
        }
        FlushPara();
    }

    private static void Paragraph(List<string> lines, StringBuilder sb)
    {
        var text = string.Join('\n', lines.Select(l => l.Trim()));
        // An image on its own becomes a figure, its title (if any) the caption.
        if (LoneImage().Match(text) is { Success: true } img)
        {
            var alt = WebUtility.HtmlEncode(img.Groups[1].Value);
            var src = WebUtility.HtmlEncode(img.Groups[2].Value);
            var caption = img.Groups[3].Success ? $"<figcaption>{Inline(img.Groups[3].Value)}</figcaption>" : "";
            sb.Append($"<figure><img src=\"{src}\" alt=\"{alt}\">{caption}</figure>\n");
            return;
        }
        var html = string.Join("", lines.Select((l, n) =>
        {
            var hard = l.EndsWith("  ", StringComparison.Ordinal) || l.TrimEnd().EndsWith('\\');
            var t = Inline(l.Trim().TrimEnd('\\'));
            return n == lines.Count - 1 ? t : t + (hard ? "<br>" : " ");
        }));
        sb.Append($"<p>{html}</p>\n");
    }

    /// <summary>A list starting at line <paramref name="start"/>; returns the index after it. Items may hold paragraphs and nested lists.</summary>
    private static int List(List<string> lines, int start, StringBuilder sb)
    {
        var first = ListItem().Match(lines[start]);
        var baseIndent = first.Groups[1].Value.Length;
        var ordered = char.IsDigit(first.Groups[2].Value[0]);
        var startNo = ordered ? int.Parse(first.Groups[2].Value.TrimEnd('.', ')'), System.Globalization.CultureInfo.InvariantCulture) : 1;
        var items = new List<List<string>>();
        var loose = false;
        var i = start;
        while (i < lines.Count)
        {
            var m = ListItem().Match(lines[i]);
            if (!m.Success || m.Groups[1].Value.Length != baseIndent || char.IsDigit(m.Groups[2].Value[0]) != ordered) break;
            var contentIndent = m.Groups[1].Value.Length + m.Groups[2].Value.Length + 1;
            var item = new List<string> { m.Groups[3].Value };
            i++;
            while (i < lines.Count)
            {
                var l = lines[i];
                if (l.Trim().Length == 0)
                {
                    // A blank line continues the item only when indented content follows it.
                    var next = i + 1 < lines.Count ? lines[i + 1] : "";
                    if (next.Trim().Length > 0 && Indent(next) >= Math.Min(contentIndent, baseIndent + 2)) { item.Add(""); loose = true; i++; continue; }
                    break;
                }
                var sub = ListItem().Match(l);
                if (sub.Success && sub.Groups[1].Value.Length <= baseIndent) break;
                if (Indent(l) >= Math.Min(contentIndent, baseIndent + 2)) { item.Add(StripIndent(l, Math.Min(contentIndent, Indent(l)))); i++; continue; }
                if (!sub.Success && !Heading().IsMatch(l) && !FenceOpen().IsMatch(l) && !Quote().IsMatch(l)) { item.Add(l.Trim()); i++; continue; }  // lazy continuation
                break;
            }
            items.Add(item);
            // A blank line between items makes the list loose.
            if (i < lines.Count && lines[i].Trim().Length == 0 && i + 1 < lines.Count && ListItem().Match(lines[i + 1]) is { Success: true } nx
                && nx.Groups[1].Value.Length == baseIndent) { loose = true; i++; }
        }
        sb.Append(ordered ? (startNo != 1 ? $"<ol start=\"{startNo}\">" : "<ol>") : "<ul>");
        foreach (var item in items)
        {
            var inner = new StringBuilder();
            Blocks(item, inner);
            var html = inner.ToString().Trim();
            if (!loose) html = TightParagraph().Replace(html, "$1");
            sb.Append($"<li>{html}</li>");
        }
        sb.Append(ordered ? "</ol>\n" : "</ul>\n");
        return i;
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    private static string StripIndent(string line, int n)
    {
        var k = 0;
        while (k < n && k < line.Length && line[k] == ' ') k++;
        return line[k..];
    }

    private static List<string> Cells(string row)
    {
        var t = row.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|') && !t.EndsWith("\\|", StringComparison.Ordinal)) t = t[..^1];
        var cells = new List<string>();
        var cur = new StringBuilder();
        var inCode = false;
        for (var k = 0; k < t.Length; k++)
        {
            var c = t[k];
            if (c == '\\' && k + 1 < t.Length && t[k + 1] == '|') { cur.Append('|'); k++; continue; }
            if (c == '`') inCode = !inCode;
            if (c == '|' && !inCode) { cells.Add(cur.ToString().Trim()); cur.Clear(); continue; }
            cur.Append(c);
        }
        cells.Add(cur.ToString().Trim());
        return cells;
    }

    // ---- inline

    /// <summary>Inline Markdown to HTML: code, escapes, images, links, autolinks, strong and emphasis.</summary>
    public static string Inline(string text)
    {
        var saved = new List<string>();
        string Keep(string html) { saved.Add(html); return $"\u0001{saved.Count - 1}\u0002"; }

        var t = CodeSpan().Replace(text, m => Keep($"<code>{WebUtility.HtmlEncode(m.Groups[2].Value.Trim())}</code>"));
        t = Escape().Replace(t, m => Keep(WebUtility.HtmlEncode(m.Groups[1].Value)));
        t = Image().Replace(t, m =>
        {
            var title = m.Groups[3].Success ? $" title=\"{WebUtility.HtmlEncode(m.Groups[3].Value)}\"" : "";
            return Keep($"<img src=\"{WebUtility.HtmlEncode(m.Groups[2].Value)}\" alt=\"{WebUtility.HtmlEncode(m.Groups[1].Value)}\"{title}>");
        });
        t = Link().Replace(t, m => Keep($"<a href=\"{WebUtility.HtmlEncode(m.Groups[2].Value)}\">") + Emphasis(Text(m.Groups[1].Value)) + Keep("</a>"));
        t = AutoLink().Replace(t, m => Keep($"<a href=\"{WebUtility.HtmlEncode(m.Groups[1].Value)}\">{WebUtility.HtmlEncode(m.Groups[1].Value)}</a>"));
        t = Emphasis(Text(t));
        return Restore().Replace(t, m => saved[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]);
    }

    /// <summary>Plain text for HTML: &amp; always, and &lt; where it can't start a tag. A tag-like run (List&lt;string&gt;, &lt;br&gt;)
    /// is left for the HTML reader, which keeps the tags it knows and shows the rest as text.</summary>
    private static string Text(string t) => LooseLt().Replace(BareAmp().Replace(t, "&amp;"), "&lt;").Replace(" > ", " &gt; ");

    private static string Emphasis(string t)
    {
        t = Strong().Replace(t, "<strong>$2</strong>");
        t = EmStar().Replace(t, "<em>$1</em>");
        t = EmUnderscore().Replace(t, "<em>$1</em>");
        return t;
    }

    [GeneratedRegex(@"^( {0,3})(`{3,}|~{3,})(.*)$")] private static partial Regex FenceOpen();
    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$")] private static partial Regex Heading();
    [GeneratedRegex(@"^ {0,3}([-*_])( *\1){2,} *$")] private static partial Regex Rule();
    [GeneratedRegex(@"^\s*\|?\s*:?-{1,}:?\s*(\|\s*:?-{1,}:?\s*)*\|?\s*$")] private static partial Regex TableDivider();
    [GeneratedRegex(@"^ {0,3}> ?")] private static partial Regex Quote();
    [GeneratedRegex(@"^\s*\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*(.*)$", RegexOptions.IgnoreCase)] private static partial Regex Alert();
    [GeneratedRegex(@"^( *)([-*+]|\d{1,9}[.)])(?:[ ]+(.*)|$)")] private static partial Regex ListItem();
    [GeneratedRegex(@"^\s*</?([A-Za-z][A-Za-z0-9-]*)[\s>/]")] private static partial Regex HtmlOpen();
    [GeneratedRegex(@"<p>(.*?)</p>\s*", RegexOptions.Singleline)] private static partial Regex TightParagraph();
    [GeneratedRegex(@"^!\[([^\]]*)\]\(\s*<?([^\s)>]+)>?(?:\s+""([^""]*)"")?\s*\)$")] private static partial Regex LoneImage();
    [GeneratedRegex(@"(`+)(.+?)\1")] private static partial Regex CodeSpan();
    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!|<>~])")] private static partial Regex Escape();
    [GeneratedRegex(@"!\[([^\]]*)\]\(\s*<?([^\s)>]+)>?(?:\s+""([^""]*)"")?\s*\)")] private static partial Regex Image();
    [GeneratedRegex(@"\[([^\]]+)\]\(\s*<?([^\s)>]+)>?(?:\s+""[^""]*"")?\s*\)")] private static partial Regex Link();
    [GeneratedRegex(@"<((?:https?|mailto):[^\s<>]+)>")] private static partial Regex AutoLink();
    [GeneratedRegex(@"(\*\*|__)(?=\S)(.+?)(?<=\S)\1")] private static partial Regex Strong();
    [GeneratedRegex(@"(?<![*\w])\*(?=\S)(.+?)(?<=\S)\*(?![*\w])")] private static partial Regex EmStar();
    [GeneratedRegex(@"(?<![_\w])_(?=\S)(.+?)(?<=\S)_(?![_\w])")] private static partial Regex EmUnderscore();
    [GeneratedRegex("\u0001(\\d+)\u0002")] private static partial Regex Restore();
    [GeneratedRegex(@"&(?!#?[A-Za-z0-9]+;)")] private static partial Regex BareAmp();
    [GeneratedRegex(@"<(?![A-Za-z/!])")] private static partial Regex LooseLt();
}
