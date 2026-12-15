using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Fluid;

namespace ProofCMS.Publishing.Themes;

/// <summary>
/// A theme: a folder of Liquid templates that decides how published content looks on the built-in web channel.
/// <list type="bullet">
/// <item><c>theme.json</c>: name, description, and optionally <c>extends</c> (a parent theme to fall back to).</item>
/// <item><c>layout.liquid</c>: the page around the zones.</item>
/// <item><c>block.liquid</c>: the wrapper around each block.</item>
/// <item><c>components/{Type}.liquid</c> and <c>components/{Type}.{variant}.liquid</c>: one template per component and look;
/// <c>components/_generic.liquid</c> renders any component the theme doesn't cover.</item>
/// <item><c>snippets/*.liquid</c>: partials for <c>{% render 'name' %}</c>.</item>
/// <item><c>assets/**</c>: CSS, JS, fonts and small images, published under <c>/assets/theme/{name}/{hash}/</c>
/// (see <see cref="ThemeFiles"/>); templates link them with the <c>asset_url</c> filter.</item>
/// </list>
/// A template's or theme.json's final newline is dropped when the theme loads, so editors that add one don't change the output.
/// </summary>
public sealed class Theme
{
    private readonly Dictionary<string, string> _files;
    private readonly Dictionary<string, IFluidTemplate> _templates = new(StringComparer.Ordinal);

    private Theme(string id, string name, string? description, Theme? parent, Dictionary<string, string> files)
    {
        Id = id;
        Name = name;
        Hash = ContentHash(files);
        Description = description;
        Parent = parent;
        _files = files;
        foreach (var (path, source) in files.Where(f => f.Key.EndsWith(".liquid", StringComparison.Ordinal)))
        {
            if (!ThemeRenderer.Parser.TryParse(source, out var template, out var error))
                throw new InvalidOperationException($"Theme '{name}': {path} is not valid Liquid. {error}");
            _templates[path] = template;
        }
        Options = ThemeRenderer.CreateOptions(this);
    }

    /// <summary><c>builtin-{name}</c> for a built-in theme, else the site theme version's id (<c>thm_...</c>).</summary>
    public string Id { get; }
    public string Name { get; }
    public string? Description { get; }
    public Theme? Parent { get; }
    /// <summary>Short hash of this theme's own files; asset URLs carry it.</summary>
    public string Hash { get; }

    /// <summary>This theme's own asset files (paths without the <c>assets/</c> prefix), not its parent's.</summary>
    public IEnumerable<string> AssetPaths =>
        _files.Keys.Where(k => k.StartsWith(ThemeFiles.AssetFolder, StringComparison.Ordinal)).Select(k => k[ThemeFiles.AssetFolder.Length..]).Order(StringComparer.Ordinal);

    /// <summary>The theme (this one or a parent) that holds an asset, or null.</summary>
    public Theme? AssetOwner(string path) =>
        _files.ContainsKey(ThemeFiles.AssetFolder + path) ? this : Parent?.AssetOwner(path);

    /// <summary>The bytes of one of this theme's own assets (base64 files decoded), or null.</summary>
    public byte[]? AssetBytes(string path) =>
        _files.TryGetValue(ThemeFiles.AssetFolder + path, out var content) ? ThemeFiles.Bytes(path, content) : null;

    /// <summary>This theme and the themes it extends, nearest first.</summary>
    public IEnumerable<Theme> Chain()
    {
        for (var t = this; t is not null; t = t.Parent) yield return t;
    }

    /// <summary>Component templates this theme renders, its parent's included (without the generic fallback).</summary>
    public IReadOnlySet<string> Components =>
        _templates.Keys.Where(k => k.StartsWith("components/", StringComparison.Ordinal))
            .Select(k => Path.GetFileNameWithoutExtension(k["components/".Length..]).Split('.')[0])
            .Where(c => c != "_generic")
            .Concat(Parent?.Components ?? (IEnumerable<string>)[])
            .ToHashSet(StringComparer.Ordinal);

    internal TemplateOptions Options { get; }

    /// <summary>A template by path in this theme, else in its parent.</summary>
    internal IFluidTemplate? Template(string path) =>
        _templates.TryGetValue(path, out var t) ? t : Parent?.Template(path);

    /// <summary>The raw source of a file by path in this theme, else in its parent.</summary>
    internal string? Source(string path) =>
        _files.TryGetValue(path, out var s) ? s : Parent?.Source(path);

    /// <summary>
    /// The template for one component: <c>{Type}.{variant}</c>, then <c>{Type}</c>, in this theme and then its parent,
    /// then the generic fallback.
    /// </summary>
    internal IFluidTemplate ComponentTemplate(string name, string? variant)
    {
        if (name == "generic") name = "_generic";
        if (variant is { Length: > 0 } && Html.VariantRegex().IsMatch(variant)
            && Template($"components/{name}.{variant}.liquid") is { } withVariant) return withVariant;
        return Template($"components/{name}.liquid")
            ?? Template("components/_generic.liquid")
            ?? throw new InvalidOperationException($"Theme '{Name}' has no components/_generic.liquid.");
    }

    /// <summary>Loads a theme from its files (path relative to the theme folder, with / separators).</summary>
    /// <param name="id">A stable id for the theme's asset links; defaults to <c>builtin-{name}</c>.</param>
    public static Theme Load(IReadOnlyDictionary<string, string> files, Func<string, Theme?>? resolveParent = null, string? id = null)
    {
        var normalized = files.ToDictionary(f => f.Key.Replace('\\', '/'),
            f => f.Key.EndsWith(".liquid", StringComparison.Ordinal) || f.Key.EndsWith(".json", StringComparison.Ordinal) ? DropFinalNewline(f.Value) : f.Value,
            StringComparer.Ordinal);
        var manifest = normalized.TryGetValue("theme.json", out var json) ? JsonNode.Parse(json) as JsonObject : null;
        var name = manifest?["name"]?.ToString() ?? throw new InvalidOperationException("A theme needs a theme.json with a name.");
        Theme? parent = null;
        if (manifest["extends"]?.ToString() is { Length: > 0 } parentName)
            parent = resolveParent?.Invoke(parentName) ?? throw new InvalidOperationException($"Theme '{name}' extends '{parentName}', which isn't available.");
        var theme = new Theme(id ?? "builtin-" + name, name, manifest["description"]?.ToString(), parent, normalized);
        foreach (var required in new[] { "layout.liquid", "block.liquid", "components/_generic.liquid" })
            if (theme.Template(required) is null) throw new InvalidOperationException($"Theme '{name}' is missing {required}.");
        return theme;
    }

    private static string DropFinalNewline(string s) =>
        s.EndsWith("\r\n", StringComparison.Ordinal) ? s[..^2] : s.EndsWith('\n') ? s[..^1] : s;

    /// <summary>12 hex characters of SHA-256 over every path and content, in path order.</summary>
    public static string ContentHash(IReadOnlyDictionary<string, string> files)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(path));
            sha.AppendData([0]);
            sha.AppendData(Encoding.UTF8.GetBytes(content));
            sha.AppendData([0]);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset())[..12];
    }
}

/// <summary>The themes this host can render: the built-in ones shipped inside ProofCMS.Publishing.</summary>
public static class ThemeLibrary
{
    public const string DefaultName = "default";
    private const string ResourcePrefix = "ProofCMS.Themes/";
    private static readonly ConcurrentDictionary<string, Theme> Loaded = new(StringComparer.Ordinal);
    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> BuiltIn = new(ReadBuiltIn);

    /// <summary>Names of the themes a site can choose in its settings (<c>theme.name</c>).</summary>
    public static IReadOnlyCollection<string> Names => BuiltIn.Value.Keys.Order(StringComparer.Ordinal).ToList();

    /// <summary>A theme by name, or null if there is none.</summary>
    public static Theme? Find(string name) =>
        Loaded.TryGetValue(name, out var t) ? t
        : BuiltIn.Value.TryGetValue(name, out var files) ? Loaded.GetOrAdd(name, _ => Theme.Load(files, Find))
        : null;

    /// <summary>The theme a site's settings pick (<c>theme.name</c>), else the default theme.</summary>
    public static Theme ForSite(JsonObject settings) =>
        settings["theme"]?["name"]?.ToString() is { Length: > 0 } name && Find(name) is { } theme ? theme : Default;

    public static Theme Default => Find(DefaultName)!;

    /// <summary>Whether a theme with this name ships inside ProofCMS (site themes can't take these names).</summary>
    public static bool IsBuiltIn(string name) => BuiltIn.Value.ContainsKey(name);

    private static Dictionary<string, Dictionary<string, string>> ReadBuiltIn()
    {
        var asm = typeof(ThemeLibrary).Assembly;
        var themes = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var resource in asm.GetManifestResourceNames().Where(r => r.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            var path = resource[ResourcePrefix.Length..].Replace('\\', '/');
            var slash = path.IndexOf('/');
            if (slash <= 0) continue;
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var folder = path[..slash];
            if (!themes.TryGetValue(folder, out var files)) themes[folder] = files = new(StringComparer.Ordinal);
            files[path[(slash + 1)..]] = reader.ReadToEnd();
        }
        // Key each theme by the name in its theme.json, not its folder.
        return themes.ToDictionary(t => JsonNode.Parse(t.Value.GetValueOrDefault("theme.json") ?? "{}")?["name"]?.ToString() ?? t.Key, t => t.Value, StringComparer.Ordinal);
    }
}
