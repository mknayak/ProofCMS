using ProofCMS.Core;

namespace ProofCMS.Publishing;

/// <summary>
/// The published store (delivery side). Keys follow the design:
/// {site}/objects/{hash}, {site}/manifests/{snapshot}, {site}/live, {site}/redirects, {site}/sitemap.xml, {site}/html/_media/{file}.
/// File system for development; Cloudflare/AWS later.
/// </summary>
public interface IPublishTarget
{
    Task<bool> ExistsAsync(string key, CancellationToken ct = default);
    Task WriteAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct = default);
    Task<byte[]?> ReadAsync(string key, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
    /// <summary>Called after the live pointer switches, with the keys whose content changed (for CDN purge).</summary>
    Task PurgeAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);
}

public static class Keys
{
    public static string Object(string site, string hash) => $"{site}/objects/{hash}.json";
    public static string Manifest(string site, string snapshot) => $"{site}/manifests/{snapshot}.json";
    public static string Live(string site) => $"{site}/live.json";
    /// <summary>A published schema version: {site}/schemas/{key}@{version}.json (immutable).</summary>
    public static string Schema(string site, string key, int version) => $"{site}/schemas/{key}@{version}.json";
    public static string Redirects(string site) => $"{site}/redirects.json";
    public static string Sitemap(string site) => $"{site}/sitemap.xml";
    public static string SearchIndex(string site) => $"{site}/search-index.json";
    /// <summary>Built-in web renderer output: {site}/html/{url}/index.html.</summary>
    public static string Html(string site, string url) => url == "/" ? $"{site}/html/index.html" : $"{site}/html{url}/index.html";
    /// <summary>HTML fragment for a widely-shared item, fetched by pages that include it: served at /_fragments/{item}/.</summary>
    public static string Fragment(string site, string itemId) => Html(site, "/_fragments/" + itemId);
    /// <summary>Answers for AI assistants and crawlers: {site}/llms.txt (and llms-full.txt) per llmstxt.org.</summary>
    public static string LlmsTxt(string site) => $"{site}/llms.txt";
    public static string LlmsFullTxt(string site) => $"{site}/llms-full.txt";
    /// <summary>A published media file, beside the site's HTML so the same CDN serves it at /_media/{file}.</summary>
    public static string Media(string site, string file) => $"{site}/html/_media/{file}";
    /// <summary>A theme asset, beside the site's HTML so the same CDN serves it at /assets/theme/{name}/{hash}/{path}. Immutable.</summary>
    public static string ThemeAsset(string site, string theme, string hash, string path) => $"{site}/html/assets/theme/{theme}/{hash}/{path}";
}

public sealed record PublishRequest(string SiteId, IReadOnlyCollection<string> ItemIds, bool FullRebuild, string RequestedBy)
{
    /// <summary>The versions this publish makes live, recorded on the job so each live version links to the job and snapshot.</summary>
    public IReadOnlyCollection<string> VersionIds { get; init; } = [];
}

public interface IPublisher
{
    /// <summary>
    /// Compiles the given items (and every live page that references them) into hashed JSON,
    /// writes only changed objects plus a new manifest, then switches the live pointer.
    /// </summary>
    Task<PublishJob> PublishAsync(PublishRequest request, CancellationToken ct = default);
}

public sealed class PublishingOptions
{
    /// <summary>Public base URL of the delivery plane, used for sitemap and canonical links.</summary>
    public string? PublicBaseUrl { get; set; }
    /// <summary>
    /// Origin of the ProofCMS host that receives form submissions (POST /forms/...), e.g. https://cms.example.com.
    /// Published sites are static, so their forms post here. Empty = the page's own origin (the development host serves both).
    /// </summary>
    public string? FormsBaseUrl { get; set; }
    /// <summary>Also write static HTML with the built-in web renderer.</summary>
    public bool RenderHtml { get; set; } = true;
    /// <summary>Maximum depth of reference resolution.</summary>
    public int MaxReferenceDepth { get; set; } = 3;
    /// <summary>Shared items used by more than this many live pages are published once and included, not embedded.</summary>
    public int WidelySharedThreshold { get; set; } = 100;
}
