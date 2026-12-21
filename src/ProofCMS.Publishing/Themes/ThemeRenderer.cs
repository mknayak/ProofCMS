using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fluid;
using Fluid.Ast;
using Fluid.Values;
using ProofCMS.Contracts;
using ProofCMS.Core;

namespace ProofCMS.Publishing.Themes;

/// <summary>
/// Renders published pages and blocks to HTML with a <see cref="Theme"/>'s Liquid templates (the Fluid library).
/// Liquid is sandboxed: a template can't touch files, the network or .NET objects, only the values listed here.
/// <para>Variables: <c>site</c>, <c>page</c>, <c>render</c> (preview, used_forms) everywhere; <c>block</c> and <c>data</c> in
/// block and component templates. Tags: <c>{% zone "main" %}</c> renders a zone's blocks, <c>{% component data.cta %}</c>
/// renders a nested component with its own template. Filters: see <see cref="CreateOptions"/>.</para>
/// </summary>
public static class ThemeRenderer
{
    private const string StateKey = "proofcms.render";
    private const string BlockKey = "proofcms.block";

    internal static readonly FluidParser Parser = CreateParser();

    /// <summary>What one render needs to know beyond the template variables.</summary>
    private sealed class RenderState(Theme theme, IReadOnlyDictionary<string, string> renderers, string siteKey, string? pageItemId, string? formsBaseUrl, bool preview,
        AssetUrl? assetUrl)
    {
        public Theme Theme { get; } = theme;
        public AssetUrl AssetUrl { get; } = assetUrl ?? DefaultAssetUrl;
        public IReadOnlyDictionary<string, string> Renderers { get; } = renderers;
        public string SiteKey { get; } = siteKey;
        public string? PageItemId { get; } = pageItemId;
        public string FormsBase { get; } = (formsBaseUrl ?? "").TrimEnd('/');
        public bool Preview { get; } = preview;
        public bool UsedForms { get; set; }
        public IReadOnlyDictionary<string, List<PublishedBlock>> Zones { get; init; } = new Dictionary<string, List<PublishedBlock>>();
        public FluidValue Site { get; init; } = NilValue.Instance;
        public FluidValue Page { get; init; } = NilValue.Instance;
    }

    /// <summary>Builds the link to a theme asset: the theme that holds it (it or a parent) and the path inside its assets folder.</summary>
    public delegate string AssetUrl(Theme owner, string path);

    /// <summary>Site-relative asset links, <c>/assets/theme/{name}/{hash}/{path}</c>, used when the caller gives no base.</summary>
    public static string DefaultAssetUrl(Theme owner, string path) => $"/assets/theme/{owner.Name}/{owner.Hash}/{path}";

    /// <summary>A whole page: the theme's layout.liquid with its zones.</summary>
    public static string RenderPage(Theme theme, PublishedPage page, Site site, string? canonicalBase = null, bool preview = false,
        IReadOnlyDictionary<string, string>? renderers = null, string? formsBaseUrl = null, AssetUrl? assetUrl = null)
    {
        var settings = Json.ParseObject(site.Settings);
        var state = new RenderState(theme, renderers ?? new Dictionary<string, string>(), site.Key, page.ItemId, formsBaseUrl, preview, assetUrl)
        {
            Zones = page.Zones,
            Site = SiteValue(site, settings),
            Page = PageValue(page, site, canonicalBase),
        };
        return Render(theme.Template("layout.liquid")!, NewContext(state));
    }

    /// <summary>The HTML of one block on its own (shared fragments).</summary>
    public static string RenderFragment(Theme theme, PublishedBlock block, IReadOnlyDictionary<string, string>? renderers = null,
        string? siteKey = null, string? formsBaseUrl = null, AssetUrl? assetUrl = null)
    {
        var state = new RenderState(theme, renderers ?? new Dictionary<string, string>(), siteKey ?? "", null, formsBaseUrl, false, assetUrl)
        {
            Site = TemplateValues.Object(new Dictionary<string, FluidValue> { ["key"] = TemplateValues.Text(siteKey ?? "") }),
        };
        return BlockHtml(block, state);
    }

    private static TemplateContext NewContext(RenderState state)
    {
        var ctx = new TemplateContext(state.Theme.Options);
        ctx.AmbientValues[StateKey] = state;
        ctx.SetValue("site", state.Site);
        ctx.SetValue("page", state.Page);
        ctx.SetValue("render", DictionaryValue.Create(new LiveIndexable(new Dictionary<string, Func<FluidValue>>
        {
            ["preview"] = () => BooleanValue.Create(state.Preview),
            ["used_forms"] = () => BooleanValue.Create(state.UsedForms),
            // Where a published page posts to ProofCMS (forms, quiz checks): the configured origin, or "" for the page's own origin.
            ["forms_base"] = () => TemplateValues.Text(state.FormsBase),
        })));
        return ctx;
    }

    private static string Render(IFluidTemplate template, TemplateContext ctx) => template.Render(ctx, HtmlEntityEncoder.Instance, false);

    /// <summary>One block: skipped if its channel mapping says hidden, else block.liquid around the component's template.</summary>
    private static string BlockHtml(PublishedBlock b, RenderState state)
    {
        var renderer = state.Renderers.TryGetValue(b.Type, out var r) ? r : b.Type;
        if (renderer == "hidden") return "";
        var ctx = NewContext(state);
        var block = BlockValue(b);
        ctx.SetValue("block", block);
        string? content = null;
        if (b.Include is null)
        {
            var componentCtx = NewContext(state);
            componentCtx.AmbientValues[BlockKey] = b;
            componentCtx.SetValue("block", block);
            componentCtx.SetValue("data", TemplateValues.From(b.Data));
            content = Render(state.Theme.ComponentTemplate(renderer, b.Variant), componentCtx);
        }
        ctx.SetValue("content", TemplateValues.Raw(content ?? ""));
        return Render(state.Theme.Template("block.liquid")!, ctx);
    }

    private static FluidParser CreateParser()
    {
        var parser = new FluidParser();
        parser.RegisterExpressionTag("zone", async (expression, output, _, context) =>
        {
            var name = (await expression.EvaluateAsync(context)).ToStringValue(context);
            var state = (RenderState)context.AmbientValues[StateKey];
            if (state.Zones.TryGetValue(name, out var blocks))
                foreach (var b in blocks) output.Write(BlockHtml(b, state));
            return Completion.Normal;
        });
        parser.RegisterExpressionTag("component", async (expression, output, _, context) =>
        {
            var value = await expression.EvaluateAsync(context);
            if (TemplateValues.Json(value) is not JsonObject nested || Html.S(nested, "_component") is not string type) return Completion.Normal;
            var state = (RenderState)context.AmbientValues[StateKey];
            var ctx = NewContext(state);
            if (context.AmbientValues.TryGetValue(BlockKey, out var parent)) ctx.AmbientValues[BlockKey] = parent;
            ctx.SetValue("block", context.GetValue("block"));
            ctx.SetValue("data", value);
            output.Write(Render(state.Theme.ComponentTemplate(type, null), ctx));
            return Completion.Normal;
        });
        return parser;
    }

    /// <summary>
    /// Filters themes can use besides Liquid's standard ones:
    /// <c>str</c> (the value if it is text, else nil), <c>img</c>, <c>link_to: "class"</c>, <c>href</c> (a safe URL),
    /// <c>new_tab</c> (target and rel attributes), <c>rich</c> and <c>markdown</c> (sanitised rich text),
    /// <c>objects</c> (only the objects of a list), <c>entries</c> (an object's fields for generic templates),
    /// <c>form</c> (a Form block's action, fields and ids) and <c>asset_url</c> (the published link to a file in the theme's
    /// assets folder, from the theme or its parent; nil if neither has it).
    /// </summary>
    internal static TemplateOptions CreateOptions(Theme theme) => new TemplateOptionsBuilder()
        .WithCultureInfo(CultureInfo.InvariantCulture)
        .WithFileProvider(new SnippetProvider(theme))
        .WithMaxRecursion(16)
        .AddFilter("str", (input, _, _) => new(input.Type == FluidValues.String ? input : NilValue.Instance))
        .AddFilter("img", (input, _, _) => new(TemplateValues.Raw(Html.Img(TemplateValues.Json(input)))))
        .AddFilter("link_to", (input, args, ctx) =>
        {
            var cls = args.At(0) is { } a && !a.IsNil() ? a.ToStringValue(ctx) : null;
            return new(TemplateValues.Json(input) is JsonObject o ? TemplateValues.Raw(Html.Link(o, cls)) : NilValue.Instance);
        })
        .AddFilter("href", (input, _, _) =>
            new(TemplateValues.Json(input) is JsonObject o && Html.Href(o) is string h ? TemplateValues.Text(Html.SafeUrl(h)) : NilValue.Instance))
        .AddFilter("new_tab", (input, _, _) =>
            new(TemplateValues.Json(input) is JsonObject o ? TemplateValues.Raw(Html.NewTab(o)) : NilValue.Instance))
        .AddFilter("rich", (input, _, ctx) => new(TemplateValues.Raw(Html.RichText(input.IsNil() ? "" : input.ToStringValue(ctx)))))
        .AddFilter("markdown", (input, _, ctx) => new(TemplateValues.Raw(Html.Markdown(input.IsNil() ? "" : input.ToStringValue(ctx)))))
        .AddFilter("objects", (input, _, _) =>
            new(input is ArrayValue arr ? TemplateValues.List(arr.Values.Where(v => TemplateValues.Json(v) is not null)) : ArrayValue.Empty))
        .AddFilter("entries", (input, _, _) => new(TemplateValues.Json(input) is JsonObject o ? Entries(o) : ArrayValue.Empty))
        .AddFilter("form", (_, _, ctx) => new(FormValue(ctx)))
        .AddFilter("asset_url", (input, _, ctx) =>
        {
            var path = input.IsNil() ? "" : input.ToStringValue(ctx).TrimStart('/');
            var state = (RenderState)ctx.AmbientValues[StateKey];
            return new(ThemeFiles.IsAssetPath(path) && state.Theme.AssetOwner(path) is { } owner
                ? TemplateValues.Text(state.AssetUrl(owner, path)) : NilValue.Instance);
        })
        .Build();

    /// <summary>Partials for {% render 'name' %}: snippets/name.liquid in the theme or its parent.</summary>
    private sealed class SnippetProvider(Theme theme) : ITemplateFileProvider
    {
        public ValueTask<TemplateSourceInfo> GetFileInfoAsync(string path, TemplateContext context, CancellationToken cancellationToken)
        {
            var file = "snippets/" + (path.EndsWith(".liquid", StringComparison.Ordinal) ? path : path + ".liquid");
            if (path.Contains("..", StringComparison.Ordinal) || theme.Source(file) is not string source) return new((TemplateSourceInfo)null!);
            return new(new TemplateSourceInfo(DateTimeOffset.MinValue,
                _ => new ValueTask<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(source))), $"{theme.Name}/{file}"));
        }
    }

    private static FluidValue SiteValue(Site site, JsonObject settings)
    {
        var layout = settings["layout"] as JsonObject;
        var accent = settings["theme"]?["accent"]?.ToString() is string a && Html.AccentRegex().IsMatch(a) ? a : "#2563eb";
        var nav = (layout?["nav"] as JsonArray ?? []).OfType<JsonObject>().Select(n => TemplateValues.Object(new Dictionary<string, FluidValue>
        {
            ["url"] = TemplateValues.Text(n["url"]?.ToString() ?? "/"),
            ["label"] = TemplateValues.Text(n["label"]?.ToString() ?? ""),
        }));
        return TemplateValues.Object(new Dictionary<string, FluidValue>
        {
            ["key"] = TemplateValues.Text(site.Key),
            ["name"] = TemplateValues.Text(site.Name),
            ["accent"] = TemplateValues.Text(accent),
            ["nav"] = TemplateValues.List(nav),
            ["footer"] = TemplateValues.Text(layout?["footer"]?.ToString() ?? $"© {site.Name}"),
            ["settings"] = TemplateValues.From(settings),
        });
    }

    private static FluidValue PageValue(PublishedPage page, Site site, string? canonicalBase)
    {
        var og = new List<FluidValue>();
        string? structured = null;
        if (page.Meta.Seo is JsonObject seo)
        {
            foreach (var (k, v) in seo)
                if (k.StartsWith("og:", StringComparison.Ordinal) && v is JsonValue)
                    og.Add(TemplateValues.Object(new Dictionary<string, FluidValue> { ["property"] = TemplateValues.Text(k), ["content"] = TemplateValues.Text(v.ToString()) }));
            if (seo["structured_data"] is JsonNode sd) structured = sd.ToJsonString().Replace("</", "<\\/");
        }
        return TemplateValues.Object(new Dictionary<string, FluidValue>
        {
            ["url"] = TemplateValues.Text(page.Url),
            ["url_trimmed"] = TemplateValues.Text(page.Url.TrimEnd('/')),
            ["locale"] = TemplateValues.Text(page.Locale),
            ["item_id"] = TemplateValues.Text(page.ItemId),
            ["schema"] = TemplateValues.Text(page.Schema),
            ["title"] = TemplateValues.Text(page.Meta.Title ?? site.Name),
            ["description"] = TemplateValues.Text(string.IsNullOrEmpty(page.Meta.Description) ? null : page.Meta.Description),
            ["canonical"] = TemplateValues.Text(canonicalBase is null ? null : canonicalBase.TrimEnd('/') + page.Url),
            ["og"] = TemplateValues.List(og),
            // Already serialised as JSON with </ escaped, so it prints as is inside <script type="application/ld+json">.
            ["structured_data"] = TemplateValues.Raw(structured),
            ["fields"] = TemplateValues.From(page.Fields),
            ["zones"] = TemplateValues.List(page.Zones.Keys.Select(z => TemplateValues.Text(z))),
            ["has_hero"] = BooleanValue.Create(page.Zones.TryGetValue("hero", out var hero) && hero.Count > 0),
            ["has_includes"] = BooleanValue.Create(page.Zones.Values.Any(z => z.Any(b => b.Include is not null))),
            ["sequence"] = page.Sequence is null ? NilValue.Instance : TemplateValues.From(System.Text.Json.JsonSerializer.SerializeToNode(page.Sequence, Json.Options)),
            ["block_types"] = TemplateValues.List(page.Zones.Values.SelectMany(z => z).Select(b => b.Type).Distinct(StringComparer.Ordinal).Select(t => TemplateValues.Text(t))),
        });
    }

    private static FluidValue BlockValue(PublishedBlock b) => TemplateValues.Object(new Dictionary<string, FluidValue>
    {
        ["id"] = TemplateValues.Text(b.Id),
        ["type"] = TemplateValues.Text(b.Type),
        ["schema"] = TemplateValues.Text(b.Schema),
        ["source"] = TemplateValues.Text(b.Source),
        ["item_id"] = TemplateValues.Text(b.ItemId),
        ["include"] = TemplateValues.Text(b.Include),
        ["variant"] = TemplateValues.Text(b.Variant),
        // Safe to use in class names: the type in lower case, and the variant only if it is a plain slug.
        ["css"] = TemplateValues.Text(b.Type.ToLowerInvariant()),
        ["variant_class"] = TemplateValues.Text(b.Variant is { Length: > 0 } v && Html.VariantRegex().IsMatch(v) ? v : null),
    });

    /// <summary>An object's fields in order, sorted into what a generic template can show: text, html, link or list.</summary>
    private static FluidValue Entries(JsonObject d)
    {
        var entries = new List<FluidValue>();
        FluidValue Entry(string key, string kind, FluidValue value) => TemplateValues.Object(new Dictionary<string, FluidValue>
            { ["key"] = TemplateValues.Text(key), ["kind"] = TemplateValues.Text(kind), ["value"] = value });
        foreach (var (k, v) in d)
        {
            if (k is "title" or "id" or "type") continue;
            switch (v)
            {
                case JsonValue jv when jv.GetValueKind() == JsonValueKind.String:
                    var s = jv.GetValue<string>();
                    entries.Add(s.Length > 120 || s.Contains('\n') ? Entry(k, "html", TemplateValues.Raw(Html.Markdown(s))) : Entry(k, "text", TemplateValues.Text(s)));
                    break;
                case JsonObject o when o["url"] is not null && (o["type"]?.ToString() is "Image" || o["alt"] is not null):
                    entries.Add(Entry(k, "html", TemplateValues.Raw(Html.Img(o) ?? "")));
                    break;
                case JsonObject o when o["url"] is not null:
                    entries.Add(Entry(k, "link", TemplateValues.Raw(Html.Link(o, null))));
                    break;
                case JsonArray a:
                    entries.Add(Entry(k, "list", TemplateValues.List(a.Select(el => TemplateValues.Text(
                        el is JsonObject eo ? Html.S(eo, "title") ?? Html.S(eo, "name") ?? eo.ToJsonString() : el?.ToString() ?? "")))));
                    break;
            }
        }
        return TemplateValues.List(entries);
    }

    /// <summary>
    /// The current Form block, ready to render: where it posts (shared forms by item id, inline ones by page item and block id),
    /// its fields with element ids, and its texts. The server checks every answer again against the published definition.
    /// </summary>
    private static FluidValue FormValue(TemplateContext ctx)
    {
        if (!ctx.AmbientValues.TryGetValue(BlockKey, out var current) || current is not PublishedBlock b) return NilValue.Instance;
        var state = (RenderState)ctx.AmbientValues[StateKey];
        state.UsedForms = true;
        var d = b.Data;
        var action = b.Source == "shared" && b.ItemId is not null
            ? $"{state.FormsBase}/forms/{Uri.EscapeDataString(state.SiteKey)}/{Uri.EscapeDataString(b.ItemId)}"
            : $"{state.FormsBase}/forms/{Uri.EscapeDataString(state.SiteKey)}/{Uri.EscapeDataString(state.PageItemId ?? "")}/{Uri.EscapeDataString(b.Id)}";
        var idp = "f-" + Html.IdSafeRegex().Replace(b.ItemId ?? b.Id, "-") + "-";
        var fields = ProofCMS.Schema.Forms.Fields(d).Select(f => TemplateValues.Object(new Dictionary<string, FluidValue>
        {
            ["name"] = TemplateValues.Text(f.Name),
            ["id"] = TemplateValues.Text(idp + f.Name),
            ["label"] = TemplateValues.Text(f.Label),
            ["type"] = TemplateValues.Text(f.Type),
            ["required"] = BooleanValue.Create(f.Required),
            ["placeholder"] = TemplateValues.Text(f.Placeholder),
            ["help"] = TemplateValues.Text(f.Help),
            ["limit"] = NumberValue.Create(f.Limit),
            ["options"] = TemplateValues.List(f.Options.Select(o => TemplateValues.Text(o))),
            ["value"] = TemplateValues.Text(f.Value),
        }));
        return TemplateValues.Object(new Dictionary<string, FluidValue>
        {
            ["action"] = TemplateValues.Text(action),
            ["title"] = TemplateValues.Text(Html.S(d, "title")),
            ["intro"] = TemplateValues.Text(Html.S(d, "intro")),
            ["success_message"] = TemplateValues.Text(Html.S(d, "success_message")),
            ["submit_label"] = TemplateValues.Text(Html.S(d, "submit_label") ?? "Send"),
            ["fields"] = TemplateValues.List(fields),
            ["honeypot"] = TemplateValues.Text(ProofCMS.Schema.Forms.HoneypotName),
            ["preview"] = BooleanValue.Create(state.Preview),
        });
    }
}
