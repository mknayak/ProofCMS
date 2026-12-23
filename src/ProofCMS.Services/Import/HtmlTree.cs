using System.Text;

namespace ProofCMS.Services.Import;

/// <summary>A node of a parsed HTML fragment: an element (Tag set) or text (Text set, entities as written).</summary>
public sealed class HtmlNode
{
    public string? Tag { get; init; }
    public string? Text { get; set; }
    public Dictionary<string, string> Attrs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<HtmlNode> Children { get; } = [];
    public HtmlNode? Parent { get; set; }
    /// <summary>The element's inner HTML exactly as written (for code and diagram sources).</summary>
    public string? InnerRaw { get; set; }

    public string? Attr(string name) => Attrs.TryGetValue(name, out var v) ? v : null;

    public IEnumerable<string> Classes =>
        (Attr("class") ?? "").Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(c => c.ToLowerInvariant());

    public bool HasClass(string name) => Classes.Contains(name, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<HtmlNode> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }

    public HtmlNode? Find(string tag) => Descendants().FirstOrDefault(d => d.Tag == tag);

    public HtmlNode? Closest(string tag)
    {
        for (var p = Parent; p is not null; p = p.Parent)
            if (p.Tag == tag) return p;
        return null;
    }
}

/// <summary>
/// A forgiving HTML fragment parser, enough for content written by people and editors: it never throws, closes what was
/// left open, and treats a "tag" that isn't HTML (List&lt;string&gt; written raw) as text.
/// </summary>
public static class HtmlTree
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br", "button",
        "canvas", "caption", "center", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn", "dialog",
        "div", "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "font", "footer", "form", "h1", "h2", "h3", "h4", "h5",
        "h6", "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label", "legend", "li", "link",
        "main", "map", "mark", "meta", "meter", "nav", "noscript", "object", "ol", "optgroup", "option", "output", "p", "param",
        "picture", "pre", "progress", "q", "s", "samp", "script", "section", "select", "small", "source", "span", "strike", "strong",
        "style", "sub", "summary", "sup", "svg", "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time",
        "title", "tr", "track", "tt", "u", "ul", "var", "video", "wbr",
    };

    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase)
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };

    /// <summary>Elements whose content is kept raw and not parsed (code keeps its own angle brackets).</summary>
    private static readonly HashSet<string> Raw = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "pre", "textarea", "svg" };

    /// <summary>Opening one of these ends an open paragraph.</summary>
    private static readonly HashSet<string> ClosesP = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "details", "div", "dl", "fieldset", "figure", "footer", "form", "h1", "h2", "h3",
        "h4", "h5", "h6", "header", "hr", "main", "nav", "ol", "p", "pre", "section", "table", "ul",
    };

    public static List<HtmlNode> Parse(string html)
    {
        var root = new HtmlNode { Tag = "#root" };
        var stack = new List<(HtmlNode Node, int InnerStart)> { (root, 0) };
        var text = new StringBuilder();
        var i = 0;

        HtmlNode Top() => stack[^1].Node;

        void FlushText()
        {
            if (text.Length == 0) return;
            var node = new HtmlNode { Text = text.ToString(), Parent = Top() };
            Top().Children.Add(node);
            text.Clear();
        }

        void Close(int index, int at)
        {
            // Closes stack[index] and everything above it; each gets its inner HTML up to `at`.
            for (var k = stack.Count - 1; k >= index; k--)
            {
                var (node, start) = stack[k];
                node.InnerRaw = at >= start ? html[start..at] : "";
                stack.RemoveAt(k);
            }
        }

        int FindOpen(string tag)
        {
            for (var k = stack.Count - 1; k >= 1; k--)
                if (string.Equals(stack[k].Node.Tag, tag, StringComparison.OrdinalIgnoreCase)) return k;
            return -1;
        }

        while (i < html.Length)
        {
            var c = html[i];
            if (c != '<') { text.Append(c); i++; continue; }

            // Comments and doctype: dropped.
            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }
            if (i + 1 < html.Length && (html[i + 1] == '!' || html[i + 1] == '?'))
            {
                var end = html.IndexOf('>', i);
                i = end < 0 ? html.Length : end + 1;
                continue;
            }

            var closing = i + 1 < html.Length && html[i + 1] == '/';
            var nameStart = i + (closing ? 2 : 1);
            var nameEnd = nameStart;
            while (nameEnd < html.Length && (char.IsLetterOrDigit(html[nameEnd]) || html[nameEnd] == '-' || html[nameEnd] == ':')) nameEnd++;
            if (nameEnd == nameStart || !char.IsLetter(html[nameStart]))
            {
                text.Append("&lt;");
                i++;
                continue;
            }
            var name = html[nameStart..nameEnd].ToLowerInvariant();
            var tagEnd = FindTagEnd(html, nameEnd);
            if (!Known.Contains(name) || tagEnd < 0)
            {
                // Not HTML (a generic type written raw, an XML sample): keep it as the reader saw it.
                text.Append("&lt;");
                i++;
                continue;
            }

            FlushText();
            if (closing)
            {
                var open = FindOpen(name);
                if (open >= 1) Close(open, i);
                i = tagEnd + 1;
                continue;
            }

            var attrs = ParseAttrs(html, nameEnd, tagEnd);
            var selfClosing = html[tagEnd - 1] == '/';

            // Implied ends: a new paragraph or block ends an open <p>; a new <li>, <tr> or cell ends its sibling.
            if (ClosesP.Contains(name) && FindOpen("p") is var p and >= 1 && !stack.Skip(p + 1).Any(s => s.Node.Tag is "div" or "li" or "td" or "th" or "blockquote"))
                Close(p, i);
            if (name == "li" && FindOpen("li") is var li and >= 1 && !stack.Skip(li + 1).Any(s => s.Node.Tag is "ul" or "ol")) Close(li, i);
            if (name is "td" or "th")
            {
                var cell = Math.Max(FindOpen("td"), FindOpen("th"));
                if (cell >= 1 && !stack.Skip(cell + 1).Any(s => s.Node.Tag == "table")) Close(cell, i);
            }
            if (name == "tr" && FindOpen("tr") is var tr and >= 1 && !stack.Skip(tr + 1).Any(s => s.Node.Tag == "table")) Close(tr, i);
            if (name is "dt" or "dd")
            {
                var d = Math.Max(FindOpen("dt"), FindOpen("dd"));
                if (d >= 1 && !stack.Skip(d + 1).Any(s => s.Node.Tag == "dl")) Close(d, i);
            }

            var element = new HtmlNode { Tag = name, Parent = Top() };
            foreach (var (k, v) in attrs) element.Attrs[k] = v;
            Top().Children.Add(element);
            i = tagEnd + 1;

            if (Void.Contains(name) || selfClosing) { element.InnerRaw = ""; continue; }
            if (Raw.Contains(name))
            {
                var close = IndexOfClose(html, name, i);
                var end = close < 0 ? html.Length : close;
                element.InnerRaw = html[i..end];
                if (!name.Equals("pre", StringComparison.OrdinalIgnoreCase) && element.InnerRaw.Length > 0)
                    element.Children.Add(new HtmlNode { Text = element.InnerRaw, Parent = element });
                i = close < 0 ? html.Length : html.IndexOf('>', close) is var gt and >= 0 ? gt + 1 : html.Length;
                continue;
            }
            stack.Add((element, i));
        }
        FlushText();
        Close(1, html.Length);
        foreach (var n in root.Children) n.Parent = null;
        return root.Children;
    }

    /// <summary>The index of the '>' that ends a tag, skipping quoted attribute values; -1 if the tag never ends.</summary>
    private static int FindTagEnd(string html, int from)
    {
        char? quote = null;
        for (var k = from; k < html.Length; k++)
        {
            var ch = html[k];
            if (quote is not null) { if (ch == quote) quote = null; continue; }
            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch == '>') return k;
            if (ch == '<') return -1;
        }
        return -1;
    }

    private static int IndexOfClose(string html, string name, int from)
    {
        var k = from;
        while (true)
        {
            k = html.IndexOf("</", k, StringComparison.Ordinal);
            if (k < 0) return -1;
            if (string.Compare(html, k + 2, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (k + 2 + name.Length >= html.Length || !char.IsLetterOrDigit(html[k + 2 + name.Length]))) return k;
            k += 2;
        }
    }

    private static List<(string Name, string Value)> ParseAttrs(string html, int from, int to)
    {
        var list = new List<(string, string)>();
        var k = from;
        while (k < to)
        {
            while (k < to && (char.IsWhiteSpace(html[k]) || html[k] == '/')) k++;
            var ns = k;
            while (k < to && !char.IsWhiteSpace(html[k]) && html[k] != '=' && html[k] != '/') k++;
            if (k == ns) { k++; continue; }
            var name = html[ns..k];
            while (k < to && char.IsWhiteSpace(html[k])) k++;
            var value = "";
            if (k < to && html[k] == '=')
            {
                k++;
                while (k < to && char.IsWhiteSpace(html[k])) k++;
                if (k < to && html[k] is '"' or '\'')
                {
                    var q = html[k++];
                    var vs = k;
                    while (k < to && html[k] != q) k++;
                    value = html[vs..k];
                    k++;
                }
                else
                {
                    var vs = k;
                    while (k < to && !char.IsWhiteSpace(html[k])) k++;
                    value = html[vs..k];
                }
            }
            list.Add((name, value));
        }
        return list;
    }
}
