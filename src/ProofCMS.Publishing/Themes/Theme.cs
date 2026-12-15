using System.Collections.Concurrent;
using System.Reflection;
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
/// </list>
/// A file's final newline is dropped when the theme loads, so editors that add one don't change the output.
/// </summary>
public sealed class Theme
{
    private readonly Dictionary<string, string> _files;
    private readonly Dictionary<string, IFluidTemplate> _templates = new(StringComparer.Ordinal);

    private Theme(string name, string? description, Theme? parent, Dictionary<string, string> files)
    {
        Name = name;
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

    public string Name { get; }
    public string? Description { get; }
    public Theme? Parent { get; }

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
    public static Theme Load(IReadOnlyDictionary<string, string> files, Func<string, Theme?>? resolveParent = null)
    {
        var normalized = files.ToDictionary(f => f.Key.Replace('\\', '/'), f => DropFinalNewline(f.Value), StringComparer.Ordinal);
        var manifest = normalized.TryGetValue("theme.json", out var json) ? JsonNode.Parse(json) as JsonObject : null;
        var name = manifest?["name"]?.ToString() ?? throw new InvalidOperationException("A theme needs a theme.json with a name.");
        Theme? parent = null;
        if (manifest["extends"]?.ToString() is { Length: > 0 } parentName)
            parent = resolveParent?.Invoke(parentName) ?? throw new InvalidOperationException($"Theme '{name}' extends '{parentName}', which isn't available.");
        var theme = new Theme(name, manifest["description"]?.ToString(), parent, normalized);
        foreach (var required in new[] { "layout.liquid", "block.liquid", "components/_generic.liquid" })
            if (theme.Template(required) is null) throw new InvalidOperationException($"Theme '{name}' is missing {required}.");
        return theme;
    }

    private static string DropFinalNewline(string s) =>
        s.EndsWith("\r\n", StringComparison.Ordinal) ? s[..^2] : s.EndsWith('\n') ? s[..^1] : s;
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
