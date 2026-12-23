using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// Turns a post's HTML (as an older CMS stored it) into blog body blocks that pass ProofCMS's content rules:
// RichText (one per h2 section, tags without attributes), CodeBlock, Diagram (Mermaid), Table, Callout, Takeaways and Figure.
// Nothing is invented: words stay as written, markup the rules don't allow is unwrapped, and anything left out
// (scripts, iframes, buttons) is named in the notes so the import report can list it.
// ------------------------------------------------------------------------------------------------------------------

/// <summary>An image found in the HTML. The importer turns it into a media item and fills <see cref="ItemId"/>.</summary>
public sealed record FoundImage(string Src, string? Alt, string? Caption);

/// <summary>The converted body: blocks in order (Figure blocks carry the image to resolve) and notes on what changed.</summary>
public sealed class ConvertedBody
{
    public List<JsonObject> Blocks { get; } = [];
    /// <summary>Figure blocks waiting for a media item, keyed by the block's id.</summary>
    public Dictionary<string, FoundImage> Images { get; } = new(StringComparer.Ordinal);
    public List<string> Notes { get; } = [];
    /// <summary>The text of each h2, in order: a brief's key points come from these.</summary>
    public List<string> Headings { get; } = [];
}

public static partial class HtmlBlocks
{
    public const int RichMax = 20000, CalloutMax = 4000, CodeMax = 50000, TakeawayItemMax = 300, TakeawaysMax = 12;
    public const int TableCols = 12, TableRows = 200, CellMax = 1000, CaptionMax = 200, FigureCaptionMax = 300;

    private static readonly string[] Languages =
        ["plaintext", "csharp", "javascript", "typescript", "python", "java", "go", "rust", "sql", "json", "yaml", "xml", "html", "css", "bash", "powershell", "dockerfile", "markdown"];

    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs"] = "csharp", ["c#"] = "csharp", ["dotnet"] = "csharp", ["py"] = "python", ["python3"] = "python", ["js"] = "javascript",
        ["jsx"] = "javascript", ["node"] = "javascript", ["ts"] = "typescript", ["tsx"] = "typescript", ["golang"] = "go", ["rs"] = "rust",
        ["tsql"] = "sql", ["postgresql"] = "sql", ["postgres"] = "sql", ["plsql"] = "sql", ["mysql"] = "sql", ["yml"] = "yaml", ["xaml"] = "xml",
        ["csproj"] = "xml", ["markup"] = "html", ["razor"] = "html", ["cshtml"] = "html", ["scss"] = "css", ["sh"] = "bash", ["shell"] = "bash",
        ["zsh"] = "bash", ["console"] = "bash", ["terminal"] = "bash", ["ps1"] = "powershell", ["ps"] = "powershell", ["pwsh"] = "powershell",
        ["docker"] = "dockerfile", ["md"] = "markdown", ["text"] = "plaintext", ["txt"] = "plaintext", ["none"] = "plaintext", ["plain"] = "plaintext",
    };

    /// <summary>Converts a post body. Block ids are b1, b2, … in order.</summary>
    public static ConvertedBody Convert(string html)
    {
        var body = new ConvertedBody();
        var walker = new Walker(body);
        walker.Walk(HtmlTree.Parse(html ?? ""));
        walker.Finish();
        return body;
    }

    /// <summary>Rich text for a field such as a series intro: the same clean-up as a body, flattened to one string. Null when empty.</summary>
    public static string? RichOnly(string html, List<string> notes)
    {
        var converted = Convert(html);
        notes.AddRange(converted.Notes);
        var rich = converted.Blocks.Where(b => b["type"]?.ToString() == "RichText").Select(b => b["inline"]?["body"]?.ToString()).Where(s => !string.IsNullOrEmpty(s));
        var text = string.Join("", rich);
        if (converted.Blocks.Any(b => b["type"]?.ToString() != "RichText")) notes.Add("code, tables or images in the intro were left out");
        return text.Length == 0 ? null : text;
    }

    /// <summary>Plain text of a fragment: tags removed, entities decoded, white space collapsed.</summary>
    public static string PlainText(string html) => Plain(HtmlTree.Parse(html ?? ""));

    /// <summary>Shortens text at a word boundary to at most <paramref name="max"/> characters, ending with an ellipsis.</summary>
    public static string Shorten(string text, int max)
    {
        var t = text.Trim();
        if (t.Length <= max) return t;
        var cut = t[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        if (space > max / 2) cut = cut[..space];
        return cut.TrimEnd(' ', ',', ';', ':', '.', '-') + "…";
    }

    public static string? Language(string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint)) return null;
        var h = hint.Trim().ToLowerInvariant();
        if (Languages.Contains(h)) return h;
        return LanguageAliases.TryGetValue(h, out var a) ? a : null;
    }

    // --------------------------------------------------------------------------------------------------------------
    // Block walk
    // --------------------------------------------------------------------------------------------------------------

    private sealed class Walker(ConvertedBody body)
    {
        private readonly StringBuilder _rich = new();     // the RichText block being built
        private readonly StringBuilder _inline = new();   // loose inline content waiting for a <p>
        private int _next = 1;
        private readonly HashSet<string> _noted = new(StringComparer.Ordinal);

        private void Note(string note)
        {
            if (_noted.Add(note)) body.Notes.Add(note);
        }

        public void Finish()
        {
            FlushInline();
            FlushRich();
        }

        private string NextId() => $"b{_next++}";

        private void Add(string type, JsonObject inline)
        {
            FlushInline();
            FlushRich();
            body.Blocks.Add(new JsonObject { ["id"] = NextId(), ["type"] = type, ["inline"] = inline });
        }

        private void FlushInline()
        {
            var text = _inline.ToString().Trim();
            _inline.Clear();
            if (text.Length == 0) return;
            AppendRich($"<p>{text}</p>");
        }

        private void FlushRich()
        {
            var text = _rich.ToString().Trim();
            _rich.Clear();
            if (text.Length == 0) return;
            body.Blocks.Add(new JsonObject { ["id"] = NextId(), ["type"] = "RichText", ["inline"] = new JsonObject { ["body"] = text } });
        }

        private void AppendRich(string html)
        {
            if (html.Length == 0) return;
            if (_rich.Length > 0 && _rich.Length + html.Length > RichMax) FlushRich();
            if (html.Length > RichMax) Note("a section is longer than one text block allows (20,000 characters); check it in the editor");
            _rich.Append(html);
        }

        public void Walk(IEnumerable<HtmlNode> nodes)
        {
            foreach (var node in nodes) Visit(node);
        }

        private void Visit(HtmlNode node)
        {
            if (node.Tag is null)
            {
                if (!string.IsNullOrWhiteSpace(node.Text)) _inline.Append(Rich.Text(node.Text!));
                else if (_inline.Length > 0 && node.Text is not null) _inline.Append(' ');
                return;
            }

            var tag = node.Tag;
            switch (tag)
            {
                case "script" or "style" or "noscript" or "template" or "link" or "meta" or "head" or "title":
                    Note($"<{tag}> left out");
                    return;
                case "iframe" or "embed" or "object" or "video" or "audio" or "canvas" or "svg":
                    Note(node.Attr("src") is { Length: > 0 } src ? $"embedded {tag} left out ({src})" : $"embedded {tag} left out");
                    return;
                case "button" or "input" or "select" or "textarea" or "option":
                    Note("buttons and form controls left out");
                    return;
                case "form":
                    Note("a form was left out (its text kept)");
                    Walk(node.Children);
                    return;
                case "pre":
                    Code(node);
                    return;
                case "table":
                    Table(node);
                    return;
                case "img":
                    Figure(node, null);
                    return;
                case "picture":
                    if (node.Find("img") is { } pic) Figure(pic, null);
                    return;
                case "figure":
                    FigureElement(node);
                    return;
                case "hr":
                    FlushInline();
                    FlushRich();
                    return;
                case "h2" or "h1":
                    FlushInline();
                    FlushRich();
                    var heading = Plain(node);
                    if (heading.Length > 0) body.Headings.Add(heading);
                    AppendRich(Rich.Element(node, this, "h2"));
                    return;
            }

            if (node.HasClass("mermaid"))
            {
                Diagram(HtmlBlocks.Code(node.InnerRaw ?? ""));
                return;
            }
            if (node.HasClass("code-tabs")) { CodeTabs(node); return; }
            if (IsCallout(node)) { Callout(node); return; }
            if (IsTakeaways(node)) { Takeaways(node); return; }

            if (Rich.Blocks.Contains(tag))
            {
                FlushInline();
                // Images, tables and code inside a paragraph or list become blocks of their own after it.
                var lifted = node.Descendants().Where(d => d.Tag is "img" or "table" || (d.Tag == "pre" && tag is "p")).ToList();
                AppendRich(Rich.Element(node, this, null, skip: lifted));
                foreach (var l in lifted) Visit(l);
                return;
            }
            if (Rich.Containers.Contains(tag))
            {
                if (tag == "details") Note("a collapsible section was opened out");
                if (tag == "summary")
                {
                    FlushInline();
                    AppendRich($"<p><strong>{Rich.Serialize(node.Children, this)}</strong></p>");
                    return;
                }
                FlushInline();
                Walk(node.Children);
                FlushInline();
                return;
            }
            // Inline markup at block level (a, strong, span, code, …) joins the paragraph being built.
            var lift = node.Descendants().Where(d => d.Tag is "img").ToList();
            _inline.Append(Rich.Inline(node, this, lift));
            foreach (var l in lift) Visit(l);
        }

        internal void NoteFrom(string note) => Note(note);

        // ---- code and diagrams

        private string? _caption;

        /// <summary>Tabbed code (C# / Python): each tab becomes a code block captioned with its tab's label.</summary>
        private void CodeTabs(HtmlNode node)
        {
            var labels = node.Descendants().Where(d => d.Tag == "button").Select(d => Plain(d.Children)).ToList();
            var tabs = node.Descendants().Where(d => d.HasClass("tab-content")).ToList();
            if (tabs.Count == 0) { Walk(node.Children.Where(c => !c.HasClass("tab-buttons"))); return; }
            for (var t = 0; t < tabs.Count; t++)
            {
                _caption = t < labels.Count && labels[t].Length is > 0 and <= CaptionMax ? labels[t] : null;
                Walk(tabs[t].Children);
                _caption = null;
            }
        }

        private void Code(HtmlNode pre)
        {
            var raw = pre.InnerRaw ?? "";
            var codeTag = CodeOpen().Match(raw);
            var classes = (pre.Attr("class") ?? "") + " " + (codeTag.Success ? ClassOf(codeTag.Value) : "");
            var text = HtmlBlocks.Code(raw);
            if (Regex.IsMatch(classes, @"(^|\s)(mermaid|language-mermaid|lang-mermaid)(\s|$)", RegexOptions.IgnoreCase))
            {
                Diagram(text);
                return;
            }
            if (text.Trim().Length == 0) return;
            string? hint = null;
            foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = c.StartsWith("language-", StringComparison.OrdinalIgnoreCase) ? c[9..] : c.StartsWith("lang-", StringComparison.OrdinalIgnoreCase) ? c[5..] : null;
                if (name is not null) { hint = name; break; }
                if (Language(c) is not null && !c.Equals("plaintext", StringComparison.OrdinalIgnoreCase)) hint ??= c;
            }
            var language = Language(hint);
            if (hint is not null && language is null) Note($"code in '{hint}' is shown as plain text (no highlighting for that language)");
            if (text.Length > CodeMax) Note("a code sample is longer than 50,000 characters; check it in the editor");
            var inline = new JsonObject { ["language"] = language ?? "plaintext", ["code"] = text };
            if (_caption is not null) inline["caption"] = _caption;
            Add("CodeBlock", inline);
        }

        private void Diagram(string source)
        {
            if (source.Trim().Length == 0) return;
            Add("Diagram", new JsonObject { ["kind"] = "mermaid", ["source"] = source.Trim() });
        }

        // ---- tables

        private void Table(HtmlNode table)
        {
            var rows = table.Descendants().Where(d => d.Tag == "tr" && d.Closest("table") == table).ToList();
            if (rows.Count == 0) { Walk(table.Children); return; }
            List<string>? header = null;
            var cellRows = new List<List<string>>();
            foreach (var tr in rows)
            {
                var cells = tr.Children.Where(c => c.Tag is "td" or "th").ToList();
                var texts = cells.Select(c => Shorten(Plain(c), CellMax)).ToList();
                if (cells.Any(c => Plain(c).Length > CellMax)) Note("a table cell was shortened to 1,000 characters");
                var isHeader = header is null && cellRows.Count == 0 && (tr.Closest("thead") is not null || (cells.Count > 0 && cells.All(c => c.Tag == "th")));
                if (texts.Count > TableCols) { Note("a table had more than 12 columns; the extra columns were left out"); texts = texts.Take(TableCols).ToList(); }
                if (isHeader) header = texts;
                else cellRows.Add(texts);
            }
            if (cellRows.Count == 0 && header is not null) { cellRows.Add(header); header = null; }
            if (cellRows.Count > TableRows) { Note("a table had more than 200 rows; the rest were left out"); cellRows = cellRows.Take(TableRows).ToList(); }
            var inline = new JsonObject();
            var caption = table.Children.FirstOrDefault(c => c.Tag == "caption");
            if (caption is not null && Plain(caption) is { Length: > 0 } cap) inline["caption"] = Shorten(cap, CaptionMax);
            if (header is not null) inline["header"] = new JsonArray(header.Select(h => (JsonNode)JsonValue.Create(h)).ToArray());
            inline["rows"] = new JsonArray(cellRows.Select(r => (JsonNode)new JsonArray(r.Select(c => (JsonNode)JsonValue.Create(c)).ToArray())).ToArray());
            Add("Table", inline);
            if (table.Descendants().Any(d => d.Tag is "img" or "pre" or "a")) Note("links, images or code inside table cells are kept as plain text");
        }

        // ---- figures

        private void FigureElement(HtmlNode figure)
        {
            var img = figure.Find("img");
            var caption = figure.Find("figcaption") is { } fc ? Plain(fc) : null;
            if (img is null)
            {
                // A figure around code or a diagram: convert what is inside, keep the caption as text.
                Walk(figure.Children.Where(c => c.Tag != "figcaption"));
                if (!string.IsNullOrEmpty(caption)) AppendRich($"<p>{Rich.Text(WebUtility.HtmlEncode(caption))}</p>");
                return;
            }
            Figure(img, caption);
        }

        private void Figure(HtmlNode img, string? caption)
        {
            var src = img.Attr("src") ?? img.Attr("data-src");
            if (string.IsNullOrWhiteSpace(src)) { Note("an image without a source was left out"); return; }
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) { Note("an image embedded as data was left out"); return; }
            var id = NextIdPeek();
            var inline = new JsonObject();
            if (!string.IsNullOrWhiteSpace(caption)) inline["caption"] = Shorten(caption, FigureCaptionMax);
            Add("Figure", inline);
            var alt = img.Attr("alt");
            body.Images[id] = new FoundImage(src.Trim(), string.IsNullOrWhiteSpace(alt) ? null : WebUtility.HtmlDecode(alt).Trim(), caption);
        }

        private string NextIdPeek()
        {
            // Add() flushes pending text first, which may take an id; flush now so the figure's id is the next one.
            FlushInline();
            FlushRich();
            return $"b{_next}";
        }

        // ---- callouts and takeaways

        private static bool IsCallout(HtmlNode n) =>
            n.Tag is "div" or "aside" or "section" or "blockquote" && n.Classes.Any(c => c is "tw-callout" or "callout" or "alert" or "admonition" or "note-box");

        private static bool IsTakeaways(HtmlNode n) =>
            n.Tag is "div" or "aside" or "section" && n.Classes.Any(c => c is "tw-takeaways" or "takeaways" or "key-takeaways");

        private void Callout(HtmlNode node)
        {
            var cls = string.Join(' ', node.Classes);
            var tone = Regex.IsMatch(cls, @"\b(tip|success)\b") ? "tip"
                     : Regex.IsMatch(cls, @"\b(warn|warning)\b") ? "warning"
                     : Regex.IsMatch(cls, @"\b(danger|error|critical)\b") ? "danger" : "info";
            // Icons (a div holding an emoji) carry no words worth keeping.
            var parts = Flatten(node.Children.Where(c => !(c.Tag is not null && c.HasClass("ic")))).ToList();
            string? title = null;
            var first = parts.FirstOrDefault(p => p.Tag is not null || !string.IsNullOrWhiteSpace(p.Text));
            if (first is { Tag: "strong" or "b" or "h3" or "h4" or "h5" or "h6" })
            {
                title = Plain(first);
                parts.Remove(first);
            }
            var bodyHtml = Rich.Serialize(WrapLoose(parts), this).Trim();
            if (bodyHtml.Length == 0 && title is not null) { bodyHtml = $"<p>{WebUtility.HtmlEncode(title)}</p>"; title = null; }
            if (bodyHtml.Length == 0) return;
            if (bodyHtml.Length > CalloutMax || (title?.Length ?? 0) > 120 || parts.Any(p => p.Tag is "pre" or "table" or "img" || p.Descendants().Any(d => d.Tag is "pre" or "table" or "img")))
            {
                Note("a note box too long or too rich for a Callout was kept as ordinary text");
                FlushInline();
                if (title is not null) AppendRich($"<p><strong>{WebUtility.HtmlEncode(title)}</strong></p>");
                Walk(parts);
                FlushInline();
                return;
            }
            var inline = new JsonObject { ["tone"] = tone };
            if (!string.IsNullOrWhiteSpace(title)) inline["title"] = title.TrimEnd(':').Trim();
            inline["body"] = bodyHtml;
            Add("Callout", inline);
        }

        private void Takeaways(HtmlNode node)
        {
            var heading = node.Descendants().FirstOrDefault(d => d.Tag is "h2" or "h3" or "h4" or "h5")
                          ?? node.Children.FirstOrDefault(d => d.Tag is "strong");
            var items = node.Descendants().Where(d => d.Tag == "li").Select(Plain).Where(t => t.Length > 0).ToList();
            if (items.Count == 0 || items.Count > TakeawaysMax || items.Any(i => i.Length > TakeawayItemMax))
            {
                Note("a key-takeaways box that doesn't fit the Takeaways block (1 to 12 short points) was kept as ordinary text");
                FlushInline();
                Walk(node.Children);
                FlushInline();
                return;
            }
            var inline = new JsonObject();
            if (heading is not null && Plain(heading) is { Length: > 0 and <= 120 } t) inline["title"] = t;
            inline["items"] = new JsonArray(items.Select(i => (JsonNode)JsonValue.Create(i)).ToArray());
            Add("Takeaways", inline);
        }

        /// <summary>Divs inside a callout only group things: their children are what counts.</summary>
        private static IEnumerable<HtmlNode> Flatten(IEnumerable<HtmlNode> nodes)
        {
            foreach (var n in nodes)
                if (n.Tag is "div" or "section" or "span" && !n.HasClass("mermaid")) foreach (var c in Flatten(n.Children)) yield return c;
                else yield return n;
        }

        /// <summary>Runs of text and inline tags inside a callout get a paragraph, so the body reads as rich text.</summary>
        private static List<HtmlNode> WrapLoose(List<HtmlNode> parts)
        {
            var result = new List<HtmlNode>();
            HtmlNode? p = null;
            foreach (var n in parts)
            {
                var isBlock = n.Tag is not null && (Rich.Blocks.Contains(n.Tag) || n.Tag is "h2" or "h1" or "pre" or "table");
                if (isBlock) { p = null; result.Add(n); continue; }
                if (n.Tag is null && string.IsNullOrWhiteSpace(n.Text) && p is null) continue;
                if (p is null) { p = new HtmlNode { Tag = "p" }; result.Add(p); }
                p.Children.Add(n);
            }
            return result;
        }
    }

    // --------------------------------------------------------------------------------------------------------------
    // Rich text: the allowed tags, no attributes, a with href only
    // --------------------------------------------------------------------------------------------------------------

    private static class Rich
    {
        public static readonly HashSet<string> Blocks = ["p", "h3", "h4", "h5", "h6", "ul", "ol", "dl", "blockquote"];
        public static readonly HashSet<string> Containers =
            ["div", "section", "article", "header", "footer", "main", "aside", "nav", "details", "summary", "center", "body", "html", "fieldset", "address", "hgroup"];

        /// <summary>A block element as rich text; <paramref name="rename"/> maps its own tag (h1 → h2).</summary>
        public static string Element(HtmlNode node, Walker? w, string? rename, IReadOnlyCollection<HtmlNode>? skip = null)
        {
            var tag = rename ?? node.Tag!;
            var inner = Serialize(node.Children, w, skip);
            if (inner.Trim().Length == 0) return "";
            return tag switch
            {
                "h5" or "h6" => $"<h4>{inner.Trim()}</h4>",
                "dl" => inner,
                _ => $"<{tag}>{inner.Trim()}</{tag}>",
            };
        }

        public static string Inline(HtmlNode node, Walker? w, IReadOnlyCollection<HtmlNode>? skip = null) => Serialize([node], w, skip);

        public static string Serialize(IEnumerable<HtmlNode> nodes, Walker? w, IReadOnlyCollection<HtmlNode>? skip = null)
        {
            var sb = new StringBuilder();
            foreach (var n in nodes) Write(sb, n, w, skip);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, HtmlNode n, Walker? w, IReadOnlyCollection<HtmlNode>? skip)
        {
            if (skip is not null && skip.Contains(n)) return;
            if (n.Tag is null) { sb.Append(Text(n.Text ?? "")); return; }
            string Inner() => Serialize(n.Children, w, skip);
            switch (n.Tag)
            {
                case "p" or "ul" or "ol" or "li" or "blockquote" or "h3" or "h4" or "strong" or "em" or "code":
                    var inner = Inner();
                    if (inner.Trim().Length == 0 && n.Tag is not "li") return;
                    sb.Append('<').Append(n.Tag).Append('>').Append(n.Tag is "code" ? inner : inner.Trim()).Append("</").Append(n.Tag).Append('>');
                    return;
                case "h1" or "h2":
                    sb.Append("<h2>").Append(Inner().Trim()).Append("</h2>");
                    return;
                case "h5" or "h6":
                    sb.Append("<h4>").Append(Inner().Trim()).Append("</h4>");
                    return;
                case "b":
                    sb.Append("<strong>").Append(Inner()).Append("</strong>");
                    return;
                case "i" or "var" or "cite" or "dfn":
                    sb.Append("<em>").Append(Inner()).Append("</em>");
                    return;
                case "kbd" or "samp" or "tt":
                    sb.Append("<code>").Append(Inner()).Append("</code>");
                    return;
                case "br":
                    sb.Append("<br>");
                    return;
                case "pre":
                    // Code inside a list stays in the list, as plain pre/code text.
                    sb.Append("<pre><code>").Append(EscapeLines(WebUtility.HtmlEncode(HtmlBlocks.Code(n.InnerRaw ?? "")))).Append("</code></pre>");
                    return;
                case "dt":
                    sb.Append("<p><strong>").Append(Inner().Trim()).Append("</strong></p>");
                    return;
                case "dd" or "figcaption" or "summary":
                    sb.Append("<p>").Append(Inner().Trim()).Append("</p>");
                    return;
                case "a":
                    var href = n.Attr("href")?.Trim();
                    var text = Inner();
                    if (href is null || href.Length == 0) { sb.Append(text); return; }
                    var link = LinkFor(href);
                    if (link is null)
                    {
                        w?.NoteFrom($"a link that isn't https or a site path was kept as text ({Clip(href)})");
                        sb.Append(text);
                        return;
                    }
                    sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(link)).Append("\">").Append(text).Append("</a>");
                    return;
                case "img" or "table" or "script" or "style" or "button" or "iframe" or "svg" or "input" or "select" or "textarea" or "noscript":
                    if (n.Tag is not ("img" or "table")) w?.NoteFrom($"<{n.Tag}> left out");
                    return;
                default:
                    // span, mark, small, div inside a list item, …: keep the words, drop the tag.
                    sb.Append(Inner());
                    return;
            }
        }

        /// <summary>Text as stored (entities kept), with control characters removed and Markdown look-alikes made literal.</summary>
        public static string Text(string raw)
        {
            var t = ControlChars().Replace(raw, "");
            t = WhiteRun().Replace(t, " ");
            return EscapeLines(t);
        }

        /// <summary>
        /// Rich text also reads Markdown, so a line starting with "# " would become a heading and "](x)" a link. Writing those
        /// characters as entities keeps them as the reader saw them.
        /// </summary>
        public static string EscapeLines(string t) =>
            HashLine().Replace(MarkdownLinkStart().Replace(t, "&#93;("), m => m.Groups[1].Value + "&#35;");

        private static string? LinkFor(string href)
        {
            if (href.StartsWith('#')) return href;
            if (href.StartsWith("//", StringComparison.Ordinal)) return null;
            if (href.StartsWith('/')) return href;
            if (href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return Uri.TryCreate(href, UriKind.Absolute, out _) ? href : null;
            if (href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && href.Contains('@')) return href;
            return null;
        }

        private static string Clip(string s) => s.Length > 60 ? s[..57] + "…" : s;
    }

    // --------------------------------------------------------------------------------------------------------------
    // Text helpers
    // --------------------------------------------------------------------------------------------------------------

    /// <summary>Source code from the inside of a pre: highlighting tags removed, line breaks kept, entities decoded.</summary>
    public static string Code(string innerRaw)
    {
        var t = innerRaw.Replace("\r\n", "\n").Replace('\r', '\n');
        t = BrTag().Replace(t, "\n");
        t = FormattingTag().Replace(t, "");
        t = WebUtility.HtmlDecode(t);
        t = ControlChars().Replace(t, "");
        // Drop blank lines at the ends, keep indentation.
        var lines = t.Split('\n').ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines.Select(l => l.TrimEnd()));
    }

    private static string Plain(HtmlNode node) => Plain([node]);

    private static string Plain(IEnumerable<HtmlNode> nodes)
    {
        var sb = new StringBuilder();
        void Go(HtmlNode n)
        {
            if (n.Tag is null) { sb.Append(n.Text); return; }
            if (n.Tag is "script" or "style" or "button") return;
            if (n.Tag == "pre" && n.InnerRaw is not null) { sb.Append(' ').Append(WebUtility.HtmlEncode(Code(n.InnerRaw))).Append(' '); return; }
            var block = n.Tag is "p" or "div" or "li" or "br" or "tr" or "td" or "th" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            if (block) sb.Append(' ');
            foreach (var c in n.Children) Go(c);
            if (block) sb.Append(' ');
        }
        foreach (var n in nodes) Go(n);
        var text = WebUtility.HtmlDecode(sb.ToString());
        return KeepBrackets(ControlChars().Replace(WhiteRun().Replace(text, " "), "").Trim());
    }

    /// <summary>
    /// Plain-text fields refuse anything that looks like a tag, so "List&lt;T&gt;" in a table cell would be refused. A word joiner
    /// (U+2060, invisible) after the "&lt;" keeps the text exactly as readers see it without reading as markup.
    /// </summary>
    public static string KeepBrackets(string text) => TagStart().Replace(text, "<\u2060$1");

    private static string ClassOf(string openTag) => ClassAttr().Match(openTag) is { Success: true } m ? m.Groups[2].Value : "";

    [GeneratedRegex(@"<code\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex CodeOpen();

    [GeneratedRegex(@"\bclass\s*=\s*(""|')(.*?)\1", RegexOptions.IgnoreCase)]
    private static partial Regex ClassAttr();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BrTag();

    /// <summary>Tags that only colour or wrap code. Anything else inside a pre (List&lt;string&gt; written raw) is kept as text.</summary>
    [GeneratedRegex(@"</?(span|code|b|strong|i|em|mark|a|font|u|small|sub|sup|del|ins|div|p)(\s[^<>]*)?/?>", RegexOptions.IgnoreCase)]
    private static partial Regex FormattingTag();

    [GeneratedRegex(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]")]
    private static partial Regex ControlChars();

    [GeneratedRegex(@"[ \t\r\n\f]+")]
    private static partial Regex WhiteRun();

    [GeneratedRegex(@"(^|\n)#(?=\s)")]
    private static partial Regex HashLine();

    [GeneratedRegex(@"<([a-zA-Z/!])")]
    private static partial Regex TagStart();

    [GeneratedRegex(@"\]\(")]
    private static partial Regex MarkdownLinkStart();
}
