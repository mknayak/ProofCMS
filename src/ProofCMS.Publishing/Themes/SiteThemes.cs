using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Repository;

namespace ProofCMS.Publishing.Themes;

/// <summary>
/// Picks the theme a site renders with. Site settings name it: <c>{ "theme": { "name": "acme", "version": 3 } }</c>.
/// A built-in name uses the built-in theme. Any other name is one of the site's own themes (stored in the database), at the
/// version the settings pin, else its latest. A name that matches nothing falls back to the default theme, so a publish never fails
/// over a theme.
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

    /// <summary>The theme a site renders with right now.</summary>
    public static async Task<Theme> ForSiteAsync(IStoreSession s, Site site, CancellationToken ct = default)
    {
        var (name, version) = Selection(Json.ParseObject(site.Settings));
        if (name is null) return ThemeLibrary.Default;
        if (ThemeLibrary.Find(name) is { } builtIn) return builtIn;
        var row = await s.Themes.FindAsync(site.Id, name, version, ct);
        return row is null ? ThemeLibrary.Default : Load(row);
    }

    /// <summary>A stored theme version as a renderable theme (cached by id).</summary>
    public static Theme Load(SiteTheme row)
    {
        if (Loaded.TryGetValue(row.Id, out var cached)) return cached;
        if (Loaded.Count >= MaxLoaded) Loaded.Clear();
        return Loaded.GetOrAdd(row.Id, _ => Theme.Load(Files(row), ThemeLibrary.Find, row.Id));
    }

    /// <summary>The stored files of a theme version (path → content).</summary>
    public static Dictionary<string, string> Files(SiteTheme row) =>
        (Json.ParseObject(row.Files)).ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<string>() ?? "", StringComparer.Ordinal);
}
