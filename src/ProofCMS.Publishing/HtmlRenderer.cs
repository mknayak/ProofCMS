using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Publishing.Themes;

namespace ProofCMS.Publishing;

/// <summary>
/// Built-in web channel: turns published page JSON into static HTML for sites that don't build their own front end.
/// The look comes from a Liquid theme (<see cref="ThemeLibrary"/>): the one the site's settings name in
/// <c>theme.name</c>, else the default theme. A component the theme has no template for uses its generic template.
/// </summary>
public static class HtmlRenderer
{
    /// <summary>Renderers the built-in web channel offers; channel mappings and fallbacks must use one of these.</summary>
    public static readonly IReadOnlySet<string> BuiltInRenderers = new HashSet<string> { "Hero", "RichText", "Carousel", "Testimonial", "Form", "PostList", "generic", "hidden" };

    /// <summary>Loads the web channel's component → renderer map (renderer, else fallback).</summary>
    public static async Task<IReadOnlyDictionary<string, string>> LoadWebMapAsync(ProofCMS.Repository.IStoreSession s, string siteId, CancellationToken ct)
    {
        var web = await s.Channels.GetByKeyAsync(siteId, "web", ct);
        if (web is null) return new Dictionary<string, string>();
        return (await s.Channels.ListComponentsAsync(web.Id, ct)).ToDictionary(m => m.ComponentKey, m => m.RendererRef ?? m.Fallback);
    }

    /// <summary>
    /// The built-in theme a site's settings name, else the default theme. Sites with their own themes resolve through
    /// <see cref="SiteThemes.ForSiteAsync"/>, which needs the store.
    /// </summary>
    public static Theme ThemeFor(Site site) => ThemeLibrary.ForSite(Json.ParseObject(site.Settings));

    /// <summary>Renderers the built-in web channel offers with a theme: the built-in ones plus every component the theme has a template for.</summary>
    public static IReadOnlySet<string> RenderersFor(Theme theme) => BuiltInRenderers.Concat(theme.Components).ToHashSet(StringComparer.Ordinal);

    /// <param name="formsBaseUrl">Origin of the ProofCMS host that receives form submissions (empty = same origin as the page).</param>
    /// <param name="theme">The theme to use; defaults to <see cref="ThemeFor"/>.</param>
    public static string Render(PublishedPage page, Site site, string? canonicalBase = null, bool preview = false,
        IReadOnlyDictionary<string, string>? renderers = null, string? formsBaseUrl = null, Theme? theme = null, ThemeRenderer.AssetUrl? assetUrl = null) =>
        ThemeRenderer.RenderPage(theme ?? ThemeFor(site), page, site, canonicalBase, preview, renderers, formsBaseUrl, assetUrl);

    /// <summary>The HTML of one shared block on its own (for widely-shared items).</summary>
    public static string RenderFragment(PublishedBlock block, IReadOnlyDictionary<string, string>? renderers = null,
        string? siteKey = null, string? formsBaseUrl = null, Theme? theme = null, ThemeRenderer.AssetUrl? assetUrl = null) =>
        ThemeRenderer.RenderFragment(theme ?? ThemeLibrary.Default, block, renderers, siteKey, formsBaseUrl, assetUrl);

    /// <summary>
    /// Public links to a site's theme assets: <c>{base}/assets/theme/{name}/{hash}/{path}</c>, where base is the site's public base URL,
    /// else https:// and its first domain, else nothing (site-relative). The hash changes with every theme version.
    /// </summary>
    public static ThemeRenderer.AssetUrl PublicAssetUrls(Site site, string? publicBaseUrl)
    {
        var baseUrl = (publicBaseUrl ?? (site.Domains.Length > 0 ? $"https://{site.Domains[0]}" : "")).TrimEnd('/');
        return (owner, path) => baseUrl + ThemeRenderer.DefaultAssetUrl(owner, path);
    }

    /// <summary>
    /// Rich text: allowlisted HTML (when the text starts with a block tag) or the Markdown subset.
    /// Either way everything is escaped first and only bare allowlisted tags (and a with a safe href) come back.
    /// </summary>
    public static string RichText(string text) => Html.RichText(text);

    /// <summary>Small, safe Markdown subset: headings, paragraphs, lists, bold, italic, links. Raw HTML is escaped.</summary>
    public static string Markdown(string md) => Html.Markdown(md);
}
