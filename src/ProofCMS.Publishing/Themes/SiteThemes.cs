using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Repository;

namespace ProofCMS.Publishing.Themes;

/// <summary>
/// Picks the theme a site renders with. Site settings name it: <c>{ "theme": { "name": "acme", "version": 3 } }</c>.
/// A built-in name uses the built-in theme. Any other name is one of the site's own themes (stored in the database), at the
/// version the settings pin, else its latest. A name that matches nothing falls back to the default theme, so a publish never fails
/// over a theme. A site theme may extend a built-in theme or another of the site's own themes (at that theme's latest version), so a
/// package's theme layer can build on the layer of a package it needs.
/// </summary>
public static class SiteThemes
{
    // Theme versions never change, so a loaded one can be kept by id. Small: a host serves a few active themes.
    private static readonly ConcurrentDictionary<string, Theme> Loaded = new(StringComparer.Ordinal);
    private const int MaxLoaded = 200;

    /// <summary>The theme name and pinned version in a site's settings (either may be null).</summary>
    public static (string? Name, int? Version) Selection(JsonObject settings)
    {
        var theme = settings["theme"] as JsonObject;
        var name = theme?["name"]?.ToString() is { Length: > 0 } n ? n : null;
        int? version = theme?["version"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        return (name, version);
    }

    /// <summary>How many site themes deep a chain may go before the built-in theme at its root.</summary>
    public const int MaxDepth = 4;

    /// <summary>The theme a site renders with right now.</summary>
    public static async Task<Theme> ForSiteAsync(IStoreSession s, Site site, CancellationToken ct = default)
    {
        var (name, version) = Selection(Json.ParseObject(site.Settings));
        if (name is null) return ThemeLibrary.Default;
        if (ThemeLibrary.Find(name) is { } builtIn) return builtIn;
        var row = await s.Themes.FindAsync(site.Id, name, version, ct);
        if (row is null) return ThemeLibrary.Default;
        // A theme whose parent site theme is gone or now leads back to itself can't load; fall back rather than fail the publish.
        try { return await LoadAsync(s, row, ct); }
        catch (InvalidOperationException) { return ThemeLibrary.Default; }
    }

    /// <summary>A stored theme version as a renderable theme, with the site themes it extends (each at its latest version).</summary>
    public static async Task<Theme> LoadAsync(IStoreSession s, SiteTheme row, CancellationToken ct = default) =>
        Load(row, await ParentAsync(s, row.SiteId, row.Name, row.Extends, ct));

    /// <summary>
    /// The site theme that <paramref name="extends"/> names (its latest version, loaded with its own parents), or null when it names a
    /// built-in theme, nothing, or no theme on the site. Throws when the chain leads back to <paramref name="name"/> or goes deeper than
    /// <see cref="MaxDepth"/>.
    /// </summary>
    public static Task<Theme?> ParentAsync(IStoreSession s, string siteId, string name, string? extends, CancellationToken ct = default) =>
        ParentAsync(s, siteId, name, extends, new List<string> { name }, ct);

    private static async Task<Theme?> ParentAsync(IStoreSession s, string siteId, string name, string? extends, List<string> chain, CancellationToken ct)
    {
        if (extends is null || ThemeLibrary.IsBuiltIn(extends)) return null;
        if (chain.Contains(extends))
            throw new InvalidOperationException($"Theme '{name}' extends {string.Join(", which extends ", chain.Skip(1).Append(extends).Select(n => $"'{n}'"))}, which leads back to '{name}'.");
        chain.Add(extends);
        if (chain.Count > MaxDepth + 1)
            throw new InvalidOperationException($"Theme '{name}' extends a chain of more than {MaxDepth} site themes.");
        var row = await s.Themes.FindAsync(siteId, extends, null, ct);
        return row is null ? null : Load(row, await ParentAsync(s, siteId, name, row.Extends, chain, ct));
    }

    /// <summary>A stored theme version that extends a built-in theme (or nothing) as a renderable theme. Use <see cref="LoadAsync"/>
    /// for one that may extend a site theme.</summary>
    public static Theme Load(SiteTheme row) => Load(row, null);

    // Theme versions never change, so a loaded one is kept by its id and the ids of the site themes under it.
    private static Theme Load(SiteTheme row, Theme? siteParent)
    {
        var key = siteParent is null ? row.Id : string.Join('>', siteParent.Chain().Select(t => t.Id).Prepend(row.Id));
        if (Loaded.TryGetValue(key, out var cached)) return cached;
        if (Loaded.Count >= MaxLoaded) Loaded.Clear();
        return Loaded.GetOrAdd(key, _ => Theme.Load(Files(row), Resolver(siteParent), row.Id));
    }

    /// <summary>Finds a parent by name: a built-in theme, else <paramref name="siteParent"/> when it has that name.</summary>
    public static Func<string, Theme?> Resolver(Theme? siteParent) =>
        n => ThemeLibrary.Find(n) ?? (siteParent is not null && siteParent.Name == n ? siteParent : null);

    /// <summary>The stored files of a theme version (path → content).</summary>
    public static Dictionary<string, string> Files(SiteTheme row) =>
        (Json.ParseObject(row.Files)).ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<string>() ?? "", StringComparer.Ordinal);
}
