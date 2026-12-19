using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Fluid;

namespace ProofCMS.Publishing.Themes;

/// <summary>The result of checking a theme's files: what is wrong (blocks an upload) and what looks off (doesn't).</summary>
public sealed record ThemeCheck(
    string? Name, string? Description, string? Extends, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Templates, IReadOnlyList<string> Assets, IReadOnlyList<string> Components)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// The rules for a theme a site uploads: which files it may hold, how big they may be, and how its assets are stored and served.
/// Templates are Liquid, which can't run .NET code or reach files or the network. Assets are the only other files allowed:
/// CSS, JavaScript, fonts and small images, kept under <c>assets/</c> and published as static files.
/// </summary>
public static partial class ThemeFiles
{
    public const string AssetFolder = "assets/";
    public const int MaxFiles = 300;
    public const int MaxFileBytes = 512 * 1024;
    public const int MaxTotalBytes = 5 * 1024 * 1024;

    private static readonly Dictionary<string, (string ContentType, bool Binary)> AssetTypes = new(StringComparer.Ordinal)
    {
        ["css"] = ("text/css; charset=utf-8", false),
        ["js"] = ("text/javascript; charset=utf-8", false),
        ["svg"] = ("image/svg+xml", false),
        ["woff"] = ("font/woff", true),
        ["woff2"] = ("font/woff2", true),
        ["png"] = ("image/png", true),
        ["ico"] = ("image/x-icon", true),
    };

    /// <summary>Asset extensions a theme may carry (these are allowed only inside a theme, not as media uploads).</summary>
    public static IReadOnlyCollection<string> AssetExtensions => AssetTypes.Keys;

    public static string ContentType(string path) =>
        AssetTypes.TryGetValue(Extension(path), out var t) ? t.ContentType : "application/octet-stream";

    /// <summary>Whether an asset is stored as base64 (fonts and raster images) rather than as text.</summary>
    public static bool IsBinary(string path) => AssetTypes.TryGetValue(Extension(path), out var t) && t.Binary;

    /// <summary>An asset's bytes: base64 decoded for binary types, UTF-8 for text.</summary>
    public static byte[] Bytes(string path, string content) =>
        IsBinary(path) ? Convert.FromBase64String(content) : System.Text.Encoding.UTF8.GetBytes(content);

    /// <summary>A path inside a theme's assets folder that is safe to put in a URL and a storage key.</summary>
    public static bool IsAssetPath(string path) =>
        AssetPathRegex().IsMatch(path) && !path.Split('/').Any(seg => seg.StartsWith('.')) && AssetTypes.ContainsKey(Extension(path));

    /// <summary>
    /// Checks a theme's files: allowed paths and types, sizes, a theme.json with a name, a parent that exists,
    /// every template parses, and the required templates exist (in the theme or its parent).
    /// </summary>
    /// <param name="resolveParent">Finds the theme named in <c>extends</c>; uploads may extend built-in themes and the site's own themes.</param>
    /// <summary>The name and extends in a theme's theme.json, or nulls when it is missing or not valid JSON (Check reports that).</summary>
    public static (string? Name, string? Extends) Manifest(IReadOnlyDictionary<string, string> files)
    {
        if (!files.TryGetValue("theme.json", out var json)) return (null, null);
        try
        {
            var manifest = JsonNode.Parse(json) as JsonObject;
            return (manifest?["name"]?.ToString(), manifest?["extends"]?.ToString() is { Length: > 0 } e ? e : null);
        }
        catch (JsonException) { return (null, null); }
    }

    public static ThemeCheck Check(IReadOnlyDictionary<string, string> files, Func<string, Theme?> resolveParent)
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        var templates = new List<string>();
        var assets = new List<string>();
        string? name = null, description = null, extends = null;

        if (files.Count == 0) problems.Add("The theme has no files.");
        if (files.Count > MaxFiles) problems.Add($"The theme has {files.Count} files; the most allowed is {MaxFiles}.");
        long total = 0;

        foreach (var (rawPath, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var path = rawPath.Replace('\\', '/');
            if (path.StartsWith(AssetFolder, StringComparison.Ordinal))
            {
                var asset = path[AssetFolder.Length..];
                if (!IsAssetPath(asset))
                {
                    problems.Add($"{path}: assets must be {string.Join(", ", AssetTypes.Keys)} files with plain names (letters, digits, - _ . and /).");
                    continue;
                }
                byte[] bytes;
                try { bytes = Bytes(asset, content); }
                catch (FormatException)
                {
                    problems.Add($"{path}: {Extension(asset)} files must be sent as base64.");
                    continue;
                }
                if (bytes.Length > MaxFileBytes) problems.Add($"{path} is {bytes.Length / 1024} KB; the most for one file is {MaxFileBytes / 1024} KB.");
                total += bytes.Length;
                assets.Add(asset);
                continue;
            }

            total += System.Text.Encoding.UTF8.GetByteCount(content);
            if (path == "theme.json") continue;
            if (!TemplatePathRegex().IsMatch(path))
            {
                problems.Add($"{path}: not a theme file. Use theme.json, layout.liquid, block.liquid, components/{{Type}}.liquid, " +
                             "components/{Type}.{variant}.liquid, snippets/{name}.liquid or assets/....");
                continue;
            }
            if (System.Text.Encoding.UTF8.GetByteCount(content) > MaxFileBytes) problems.Add($"{path} is larger than {MaxFileBytes / 1024} KB.");
            if (!ThemeRenderer.Parser.TryParse(content, out _, out var error)) problems.Add($"{path} is not valid Liquid: {error}");
            templates.Add(path);
        }
        if (total > MaxTotalBytes) problems.Add($"The theme is {total / 1024} KB in all; the most allowed is {MaxTotalBytes / 1024 / 1024} MB.");

        if (!files.TryGetValue("theme.json", out var json)) problems.Add("theme.json is missing. It needs at least a name.");
        else
        {
            JsonObject? manifest = null;
            try { manifest = JsonNode.Parse(json) as JsonObject; }
            catch (JsonException e) { problems.Add($"theme.json is not valid JSON: {e.Message}"); }
            if (manifest is not null)
            {
                name = manifest["name"]?.ToString();
                description = manifest["description"]?.ToString();
                extends = manifest["extends"]?.ToString() is { Length: > 0 } e ? e : null;
                if (name is null) problems.Add("theme.json needs a name.");
                else if (!NameRegex().IsMatch(name)) problems.Add($"Theme name '{name}' is not valid. Use 2 to 40 lower-case letters, digits and hyphens, starting with a letter.");
                else if (ThemeLibrary.IsBuiltIn(name)) problems.Add($"'{name}' is a built-in theme's name. Pick another name, and use \"extends\": \"{name}\" to build on it.");
                foreach (var key in manifest.Select(kv => kv.Key).Where(k => k is not ("name" or "description" or "extends")))
                    warnings.Add($"theme.json: '{key}' is not used.");
            }
        }

        Theme? parent = null;
        if (extends is not null && extends == name) problems.Add("theme.json: a theme can't extend itself.");
        else if (extends is not null && (parent = resolveParent(extends)) is null)
            problems.Add($"theme.json extends '{extends}', which is not a theme here. Built-in themes: {string.Join(", ", ThemeLibrary.Names)}; " +
                         "a theme may also extend one of the site's own themes.");

        foreach (var required in new[] { "layout.liquid", "block.liquid", "components/_generic.liquid" })
            if (!files.ContainsKey(required) && parent?.Source(required) is null)
                problems.Add(extends is null
                    ? $"{required} is missing. Add it, or extend a theme that has it (\"extends\": \"{ThemeLibrary.DefaultName}\")."
                    : $"{required} is missing here and in '{extends}'.");

        // Assets a template links with asset_url but the theme (and its parent) doesn't have.
        foreach (var path in templates)
            foreach (Match m in AssetUrlRegex().Matches(files[path]))
            {
                var asset = m.Groups[1].Value.TrimStart('/');
                if (!assets.Contains(asset) && parent?.AssetOwner(asset) is null)
                    warnings.Add($"{path} links assets/{asset}, which the theme doesn't have.");
            }

        var components = templates.Where(t => t.StartsWith("components/", StringComparison.Ordinal))
            .Select(t => t["components/".Length..^".liquid".Length].Split('.')[0]).Where(c => c != "_generic")
            .Concat(parent?.Components ?? (IEnumerable<string>)[]).Distinct().Order(StringComparer.Ordinal).ToList();
        return new ThemeCheck(name, description, extends, problems, warnings, templates, assets, components);
    }

    private static string Extension(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    [GeneratedRegex("^[a-z][a-z0-9-]{1,39}$")] public static partial Regex NameRegex();
    [GeneratedRegex(@"^(layout\.liquid|block\.liquid|components/[A-Za-z_][A-Za-z0-9_]*(\.[a-z0-9][a-z0-9-]{0,39})?\.liquid|snippets/[a-z0-9_][a-z0-9_-]{0,63}\.liquid)$")]
    private static partial Regex TemplatePathRegex();
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}(/[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}){0,4}$")] private static partial Regex AssetPathRegex();
    [GeneratedRegex(@"['""]([^'""]+)['""]\s*\|\s*asset_url")] private static partial Regex AssetUrlRegex();
}
