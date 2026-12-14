using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProofCMS.Contracts;
using ProofCMS.Core;

namespace ProofCMS.Publishing;

/// <summary>
/// Built-in web channel: turns published page JSON into static HTML for sites that don't build
/// their own front end. Known components get a dedicated renderer; anything else uses a generic fallback.
/// </summary>
public static partial class HtmlRenderer
{
    /// <summary>Renderers the built-in web channel offers; channel mappings and fallbacks must use one of these.</summary>
    public static readonly IReadOnlySet<string> BuiltInRenderers = new HashSet<string> { "Hero", "RichText", "Carousel", "Testimonial", "Form", "generic", "hidden" };

    /// <summary>Loads the web channel's component → renderer map (renderer, else fallback).</summary>
    public static async Task<IReadOnlyDictionary<string, string>> LoadWebMapAsync(ProofCMS.Repository.IStoreSession s, string siteId, CancellationToken ct)
    {
        var web = await s.Channels.GetByKeyAsync(siteId, "web", ct);
        if (web is null) return new Dictionary<string, string>();
        return (await s.Channels.ListComponentsAsync(web.Id, ct)).ToDictionary(m => m.ComponentKey, m => m.RendererRef ?? m.Fallback);
    }

    /// <summary>What a block needs to know about where it is rendered (forms build their action from it).</summary>
    private sealed class BlockContext(string siteKey, string? pageItemId, string? formsBaseUrl, bool preview)
    {
        public string SiteKey { get; } = siteKey;
        public string? PageItemId { get; } = pageItemId;
        public string FormsBase { get; } = (formsBaseUrl ?? "").TrimEnd('/');
        public bool Preview { get; } = preview;
        public bool UsedForms { get; set; }
    }

    /// <param name="formsBaseUrl">Origin of the ProofCMS host that receives form submissions (empty = same origin as the page).</param>
    public static string Render(PublishedPage page, Site site, string? canonicalBase = null, bool preview = false,
        IReadOnlyDictionary<string, string>? renderers = null, string? formsBaseUrl = null)
    {
        renderers ??= new Dictionary<string, string>();
        var bc = new BlockContext(site.Key, page.ItemId, formsBaseUrl, preview);
        var settings = Json.ParseObject(site.Settings);
        var layout = settings["layout"] as JsonObject;
        var accent = settings["theme"]?["accent"]?.ToString() is string a && AccentRegex().IsMatch(a) ? a : "#2563eb";
        var title = page.Meta.Title ?? site.Name;
        var sb = new StringBuilder(8192);
        sb.Append("<!DOCTYPE html>\n<html lang=\"").Append(E(page.Locale)).Append("\">\n<head>\n<meta charset=\"utf-8\">\n")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
          .Append("<title>").Append(E(title)).Append(" | ").Append(E(site.Name)).Append("</title>\n");
        if (!string.IsNullOrEmpty(page.Meta.Description))
            sb.Append("<meta name=\"description\" content=\"").Append(E(page.Meta.Description)).Append("\">\n");
        if (preview) sb.Append("<meta name=\"robots\" content=\"noindex, nofollow\">\n");
        else if (canonicalBase is not null) sb.Append("<link rel=\"canonical\" href=\"").Append(E(canonicalBase.TrimEnd('/') + page.Url)).Append("\">\n");
        if (page.Meta.Seo is JsonObject seo)
        {
            foreach (var (k, v) in seo)
                if (k.StartsWith("og:", StringComparison.Ordinal) && v is JsonValue)
                    sb.Append("<meta property=\"").Append(E(k)).Append("\" content=\"").Append(E(v.ToString())).Append("\">\n");
            if (seo["structured_data"] is JsonNode sd)
                sb.Append("<script type=\"application/ld+json\">").Append(sd.ToJsonString().Replace("</", "<\\/")).Append("</script>\n");
        }
        sb.Append("<style>").Append(Css.Replace("ACCENT", accent)).Append("</style>\n</head>\n<body>\n");
        if (preview) sb.Append("<div class=\"lc-preview\">Preview — draft content, not live</div>\n");

        sb.Append("<header class=\"lc-header\"><a class=\"lc-brand\" href=\"/\">").Append(E(site.Name)).Append("</a><nav>");
        if (layout?["nav"] is JsonArray nav)
            foreach (var n in nav.OfType<JsonObject>())
                sb.Append("<a href=\"").Append(E(n["url"]?.ToString() ?? "/")).Append("\">").Append(E(n["label"]?.ToString() ?? "")).Append("</a>");
        sb.Append("</nav></header>\n<main>\n");

        var hasHero = page.Zones.TryGetValue("hero", out var heroBlocks) && heroBlocks.Count > 0;
        if (hasHero) foreach (var b in heroBlocks!) Block(sb, b, renderers, bc);
        else sb.Append("<h1 class=\"lc-title\">").Append(E(title)).Append("</h1>\n");

        foreach (var (zone, blocks) in page.Zones)
        {
            if (zone == "hero") continue;
            sb.Append("<section class=\"lc-zone lc-zone-").Append(E(zone)).Append("\">\n");
            foreach (var b in blocks) Block(sb, b, renderers, bc);
            sb.Append("</section>\n");
        }
        sb.Append("</main>\n<footer class=\"lc-footer\">").Append(E(layout?["footer"]?.ToString() ?? $"© {site.Name}")).Append("</footer>\n");
        var hasIncludes = page.Zones.Values.Any(z => z.Any(b => b.Include is not null));
        if (hasIncludes)
            sb.Append("<script>").Append(IncludeScript.Replace("PAGEURL", page.Url.TrimEnd('/'))).Append("</script>\n");
        // Included fragments may hold forms; the script listens on the document, so it also handles forms added later.
        if (bc.UsedForms || hasIncludes) sb.Append("<script>").Append(FormScript).Append("</script>\n");
        sb.Append("</body>\n</html>\n");
        return sb.ToString();
    }

    /// <summary>Widely-shared blocks load their fragment, so editing the item doesn't rewrite every page that uses it.</summary>
    private const string IncludeScript = """
        (function(){var p=location.pathname.replace(/\/(index\.html)?$/,''),u='PAGEURL',root=u&&p.endsWith(u)?p.slice(0,p.length-u.length):p;
        document.querySelectorAll('[data-include]').forEach(function(el){fetch(root+'/_fragments/'+el.getAttribute('data-include')+'/').then(function(r){return r.ok?r.text():''}).then(function(h){if(h)el.outerHTML=h})})})();
        """;

    /// <summary>The HTML of one shared block on its own (for widely-shared items).</summary>
    public static string RenderFragment(PublishedBlock block, IReadOnlyDictionary<string, string>? renderers = null,
        string? siteKey = null, string? formsBaseUrl = null)
    {
        var sb = new StringBuilder();
        Block(sb, block, renderers ?? new Dictionary<string, string>(), new BlockContext(siteKey ?? "", null, formsBaseUrl, false));
        return sb.ToString();
    }

    private static void Block(StringBuilder sb, PublishedBlock b, IReadOnlyDictionary<string, string> renderers, BlockContext bc)
    {
        var renderer = renderers.TryGetValue(b.Type, out var r) ? r : b.Type;
        if (renderer == "hidden") return;
        if (b.Include is not null)
        {
            sb.Append("<div class=\"lc-block lc-include\" data-include=\"").Append(E(b.Include)).Append("\"></div>\n");
            return;
        }
        sb.Append("<div class=\"lc-block lc-").Append(E(b.Type.ToLowerInvariant()))
            .Append(b.Variant is { Length: > 0 } v && VariantRegex().IsMatch(v) ? $" lc-variant-{v}" : "").Append("\" data-block=\"").Append(E(b.Id)).Append("\">");
        var d = b.Data;
        switch (renderer)
        {
            case "Hero":
                sb.Append("<div class=\"lc-hero\">");
                if (Img(d["image"]) is string hi) sb.Append(hi);
                sb.Append("<div><h1>").Append(E(S(d, "title") ?? S(d, "headline") ?? "")).Append("</h1>");
                if (S(d, "subtitle") is string sub) sb.Append("<p>").Append(E(sub)).Append("</p>");
                if (d["cta"] is JsonObject cta) sb.Append(Link(cta, "lc-button"));
                sb.Append("</div></div>");
                break;
            case "RichText":
                sb.Append(RichText(S(d, "body") ?? ""));
                break;
            case "Carousel":
                if (S(d, "title") is string ct) sb.Append("<h2>").Append(E(ct)).Append("</h2>");
                sb.Append("<div class=\"lc-carousel\">");
                foreach (var s in (d["slides"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    sb.Append("<figure>");
                    if (Img(s["image"]) is string si) sb.Append(si);
                    var cap = S(s, "title") ?? S(s, "caption");
                    if (cap is not null)
                    {
                        sb.Append("<figcaption>");
                        if (s["link"] is JsonObject l && Href(l) is string lh) sb.Append("<a href=\"").Append(E(SafeUrl(lh))).Append('"').Append(NewTab(l)).Append('>').Append(E(cap)).Append("</a>");
                        else sb.Append(E(cap));
                        sb.Append("</figcaption>");
                    }
                    sb.Append("</figure>");
                }
                sb.Append("</div>");
                break;
            case "Testimonial":
                sb.Append("<blockquote><p>").Append(E(S(d, "quote") ?? "")).Append("</p><cite>").Append(E(S(d, "author") ?? ""));
                if (S(d, "role") is string role) sb.Append(", ").Append(E(role));
                sb.Append("</cite></blockquote>");
                break;
            case "Form":
                Form(sb, b, bc);
                break;
            default:
                Generic(sb, d);
                break;
        }
        sb.Append("</div>\n");
    }

    /// <summary>
    /// A form that posts to ProofCMS: shared forms by item id, inline ones by page item and block id. The server checks
    /// every answer again against the published definition, so the browser's checks here are only for convenience.
    /// </summary>
    private static void Form(StringBuilder sb, PublishedBlock b, BlockContext bc)
    {
        var d = b.Data;
        var action = b.Source == "shared" && b.ItemId is not null
            ? $"{bc.FormsBase}/forms/{Uri.EscapeDataString(bc.SiteKey)}/{Uri.EscapeDataString(b.ItemId)}"
            : $"{bc.FormsBase}/forms/{Uri.EscapeDataString(bc.SiteKey)}/{Uri.EscapeDataString(bc.PageItemId ?? "")}/{Uri.EscapeDataString(b.Id)}";
        bc.UsedForms = true;
        var idp = "f-" + IdSafeRegex().Replace(b.ItemId ?? b.Id, "-") + "-";
        sb.Append("<form class=\"lc-form\" method=\"post\" action=\"").Append(E(action)).Append("\" data-lc-form");
        if (S(d, "success_message") is string ok) sb.Append(" data-success=\"").Append(E(ok)).Append('"');
        sb.Append('>');
        if (S(d, "title") is string t) sb.Append("<h2>").Append(E(t)).Append("</h2>");
        if (S(d, "intro") is string intro) sb.Append("<p>").Append(E(intro)).Append("</p>");
        foreach (var f in ProofCMS.Schema.Forms.Fields(d))
        {
            if (f.Type == "hidden") continue; // the server adds the fixed value; nothing for the visitor to send
            var id = idp + f.Name;
            var req = f.Required ? " required" : "";
            var help = f.Help is null ? "" : $" aria-describedby=\"{id}-help\"";
            sb.Append("<div class=\"lc-field\">");
            switch (f.Type)
            {
                case "checkbox":
                    sb.Append("<label class=\"lc-check\"><input type=\"checkbox\" id=\"").Append(id).Append("\" name=\"").Append(f.Name)
                      .Append("\" value=\"yes\"").Append(req).Append(help).Append("> ").Append(E(f.Label)).Append("</label>");
                    break;
                case "radio":
                    sb.Append("<fieldset").Append(help).Append("><legend>").Append(E(f.Label)).Append(f.Required ? " <span aria-hidden=\"true\">*</span>" : "").Append("</legend>");
                    var n = 0;
                    foreach (var o in f.Options)
                        sb.Append("<label class=\"lc-check\"><input type=\"radio\" id=\"").Append(id).Append('-').Append(n++).Append("\" name=\"").Append(f.Name)
                          .Append("\" value=\"").Append(E(o)).Append('"').Append(req).Append("> ").Append(E(o)).Append("</label>");
                    sb.Append("</fieldset>");
                    break;
                default:
                    sb.Append("<label for=\"").Append(id).Append("\">").Append(E(f.Label)).Append(f.Required ? " <span aria-hidden=\"true\">*</span>" : "").Append("</label>");
                    if (f.Type == "textarea")
                        sb.Append("<textarea id=\"").Append(id).Append("\" name=\"").Append(f.Name).Append("\" rows=\"5\" maxlength=\"").Append(f.Limit).Append('"')
                          .Append(f.Placeholder is null ? "" : $" placeholder=\"{E(f.Placeholder)}\"").Append(req).Append(help).Append("></textarea>");
                    else if (f.Type == "select")
                    {
                        sb.Append("<select id=\"").Append(id).Append("\" name=\"").Append(f.Name).Append('"').Append(req).Append(help).Append('>')
                          .Append("<option value=\"\">").Append(E(f.Placeholder ?? "Choose…")).Append("</option>");
                        foreach (var o in f.Options) sb.Append("<option>").Append(E(o)).Append("</option>");
                        sb.Append("</select>");
                    }
                    else
                    {
                        var auto = f.Type switch { "email" => " autocomplete=\"email\"", "tel" => " autocomplete=\"tel\"", _ => "" };
                        sb.Append("<input type=\"").Append(f.Type).Append("\" id=\"").Append(id).Append("\" name=\"").Append(f.Name).Append('"')
                          .Append(f.Type is "date" or "number" ? "" : $" maxlength=\"{f.Limit}\"").Append(f.Type == "number" ? " step=\"any\"" : "")
                          .Append(f.Placeholder is null ? "" : $" placeholder=\"{E(f.Placeholder)}\"").Append(auto).Append(req).Append(help).Append('>');
                    }
                    break;
            }
            if (f.Help is string h) sb.Append("<small id=\"").Append(id).Append("-help\">").Append(E(h)).Append("</small>");
            sb.Append("</div>");
        }
        // Spam trap: off-screen and skipped by keyboard and screen readers; a filled-in value means a bot.
        sb.Append("<div class=\"lc-hp\" aria-hidden=\"true\"><label>Leave this empty <input type=\"text\" name=\"").Append(ProofCMS.Schema.Forms.HoneypotName)
          .Append("\" tabindex=\"-1\" autocomplete=\"off\"></label></div>");
        sb.Append("<button type=\"submit\" class=\"lc-button\"").Append(bc.Preview ? " disabled title=\"Forms don't send from a preview\"" : "").Append('>')
          .Append(E(S(d, "submit_label") ?? "Send")).Append("</button>");
        sb.Append("<p class=\"lc-form-status\" role=\"status\" aria-live=\"polite\"></p></form>");
    }

    /// <summary>Sends forms without leaving the page (a simple CORS request, so no preflight) and shows the result; without JavaScript the form posts normally.</summary>
    private const string FormScript = """
        document.addEventListener('submit',function(e){var f=e.target;if(!f.matches||!f.matches('form[data-lc-form]'))return;e.preventDefault();
        var st=f.querySelector('.lc-form-status'),btn=f.querySelector('button[type=submit]');btn.disabled=true;st.textContent='Sending…';
        fetch(f.action,{method:'POST',body:new URLSearchParams(new FormData(f)),headers:{'Accept':'application/json'}})
        .then(function(r){return r.json().catch(function(){return{ok:false,message:'Something went wrong. Please try again.'}})})
        .then(function(j){if(j.ok){var p=document.createElement('p');p.className='lc-form-done';p.setAttribute('role','status');p.textContent=f.getAttribute('data-success')||j.message||'Thank you.';f.replaceWith(p)}
        else{st.textContent=(j.problems&&j.problems.length?j.problems.join(' '):j.message)||'Please check the form.';btn.disabled=false}})
        .catch(function(){st.textContent='Could not send. Please check your connection and try again.';btn.disabled=false})});
        """;

    private static void Generic(StringBuilder sb, JsonObject d)
    {
        if (S(d, "title") is string t) sb.Append("<h2>").Append(E(t)).Append("</h2>");
        foreach (var (k, v) in d)
        {
            if (k is "title" or "id" or "type") continue;
            switch (v)
            {
                case JsonValue jv when jv.GetValueKind() == JsonValueKind.String:
                    var s = jv.GetValue<string>();
                    sb.Append(s.Length > 120 || s.Contains('\n') ? Markdown(s) : $"<p>{E(s)}</p>");
                    break;
                case JsonObject o when o["url"] is not null && (o["type"]?.ToString() is "Image" || o["alt"] is not null):
                    sb.Append(Img(o));
                    break;
                case JsonObject o when o["url"] is not null:
                    sb.Append("<p>").Append(Link(o, null)).Append("</p>");
                    break;
                case JsonArray a:
                    sb.Append("<ul>");
                    foreach (var el in a)
                        sb.Append("<li>").Append(el is JsonObject eo ? E(S(eo, "title") ?? S(eo, "name") ?? eo.ToJsonString()) : E(el?.ToString() ?? "")).Append("</li>");
                    sb.Append("</ul>");
                    break;
            }
        }
    }

    private static string? S(JsonObject o, string k) =>
        o[k] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static string? Img(JsonNode? n)
    {
        if (n is not JsonObject o || S(o, "url") is not string url) return null;
        var sb = new StringBuilder("<img src=\"").Append(E(url)).Append("\" alt=\"").Append(E(S(o, "alt") ?? "")).Append('"');
        if (o["width"] is JsonValue w) sb.Append(" width=\"").Append(E(w.ToString())).Append('"');
        if (o["height"] is JsonValue h) sb.Append(" height=\"").Append(E(h.ToString())).Append('"');
        return sb.Append(" loading=\"lazy\">").ToString();
    }

    private static string Link(JsonObject o, string? cls)
    {
        var url = Href(o) ?? "#";
        var label = S(o, "label") ?? S(o, "title") ?? url;
        return $"<a{(cls is null ? "" : $" class=\"{cls}\"")} href=\"{E(SafeUrl(url))}\"{NewTab(o)}>{E(label)}</a>";
    }

    /// <summary>Where a link points: the published Link's href, else a plain url (older content and page references).</summary>
    private static string? Href(JsonObject o) => S(o, "href") ?? S(o, "url");

    private static string NewTab(JsonObject o) =>
        o["new_tab"] is JsonValue v && v.GetValueKind() == JsonValueKind.True ? " target=\"_blank\" rel=\"noopener\"" : "";

    private static string SafeUrl(string url) =>
        url.StartsWith('/') || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || url.StartsWith('#') ? url : "#";

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>
    /// Rich text: allowlisted HTML (when the text starts with a block tag) or the Markdown subset.
    /// Either way everything is escaped first and only bare allowlisted tags (and a with a safe href) come back.
    /// </summary>
    public static string RichText(string text) =>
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
    public static string Markdown(string md)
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
    [GeneratedRegex("^[a-z][a-z0-9-]{0,30}$")] private static partial Regex VariantRegex();
    [GeneratedRegex("^#[0-9a-fA-F]{3,8}$")] private static partial Regex AccentRegex();
    [GeneratedRegex("[^A-Za-z0-9_-]")] private static partial Regex IdSafeRegex();
    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex HeadingRegex();
    [GeneratedRegex(@"^\s*[-*]\s+(.*)$")] private static partial Regex ListRegex();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRegex();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex BoldRegex();
    [GeneratedRegex(@"(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])")] private static partial Regex ItalicRegex();

    private const string Css = """
        :root{--accent:ACCENT;--ink:#111827;--muted:#6b7280;--line:#e5e7eb}
        *{box-sizing:border-box}body{margin:0;font:17px/1.6 system-ui,-apple-system,Segoe UI,Roboto,sans-serif;color:var(--ink)}
        .lc-header{display:flex;gap:24px;align-items:center;padding:16px 32px;border-bottom:1px solid var(--line)}
        .lc-brand{font-weight:700;color:var(--ink);text-decoration:none}.lc-header nav a{margin-right:16px;color:var(--muted);text-decoration:none}
        main{max-width:960px;margin:0 auto;padding:32px}.lc-title{font-size:2.2rem;line-height:1.2}
        .lc-variant-dark{background:#111827;color:#f9fafb;padding:24px;border-radius:12px}.lc-variant-centered{text-align:center}.lc-hero{display:grid;gap:24px;align-items:center;padding:24px 0}.lc-hero h1{font-size:2.4rem;line-height:1.15;margin:0 0 8px}
        .lc-hero img{width:100%;height:auto;border-radius:12px}@media(min-width:800px){.lc-hero{grid-template-columns:1fr 1fr}}
        .lc-button{display:inline-block;background:var(--accent);color:#fff;padding:10px 18px;border-radius:8px;text-decoration:none}
        .lc-block{margin:24px 0}.lc-carousel{display:flex;gap:16px;overflow-x:auto;scroll-snap-type:x mandatory}
        .lc-carousel figure{margin:0;flex:0 0 280px;scroll-snap-align:start}.lc-carousel img{width:100%;height:180px;object-fit:cover;border-radius:8px}
        blockquote{margin:0;padding:16px 24px;border-left:4px solid var(--accent);background:#f9fafb}cite{color:var(--muted)}
        a{color:var(--accent)}.lc-footer{padding:24px 32px;border-top:1px solid var(--line);color:var(--muted);font-size:.9rem}
        .lc-preview{background:#fef3c7;color:#92400e;padding:6px 32px;font-size:.85rem}
        .lc-form{display:grid;gap:16px;max-width:560px}.lc-form h2,.lc-form>p{margin:0}.lc-field{display:grid;gap:4px}.lc-field label,.lc-field legend{font-weight:600}
        .lc-field input,.lc-field textarea,.lc-field select{font:inherit;padding:8px 10px;border:1px solid #d1d5db;border-radius:6px;width:100%}
        .lc-field fieldset{border:0;padding:0;margin:0;display:grid;gap:4px}.lc-check{font-weight:400!important;display:flex;gap:8px;align-items:center}
        .lc-check input{width:auto}.lc-field small{color:var(--muted)}.lc-form button{justify-self:start;border:0;font:inherit;cursor:pointer}
        .lc-form button:disabled{opacity:.6;cursor:default}.lc-hp{position:absolute;left:-10000px;width:1px;height:1px;overflow:hidden}
        """;
}
