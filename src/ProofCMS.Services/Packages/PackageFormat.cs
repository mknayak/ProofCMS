using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProofCMS.Core;

namespace ProofCMS.Services.Packages;

/// <summary>A package version: major.minor.patch. A minor or patch version may only add; a major version may break.</summary>
public readonly partial record struct PackageVersion(int Major, int Minor, int Patch) : IComparable<PackageVersion>
{
    public static bool TryParse(string? text, out PackageVersion version)
    {
        version = default;
        var m = text is null ? null : VersionRegex().Match(text);
        if (m is null || !m.Success) return false;
        version = new PackageVersion(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        return true;
    }

    public int CompareTo(PackageVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major) : Minor != other.Minor ? Minor.CompareTo(other.Minor) : Patch.CompareTo(other.Patch);

    public static bool operator >(PackageVersion a, PackageVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(PackageVersion a, PackageVersion b) => a.CompareTo(b) < 0;
    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    [GeneratedRegex(@"^(0|[1-9]\d{0,5})\.(0|[1-9]\d{0,5})\.(0|[1-9]\d{0,5})$")] private static partial Regex VersionRegex();
}

public sealed record PackageSchema(string Key, string Name, string Kind, JsonObject Schema);
public sealed record PackagePrompt(string Key, string Title, string Body, Role[] Roles, bool Starter, int Sort);

/// <summary>A parsed, checked package: data only (JSON, Liquid and Markdown), never code.</summary>
public sealed record ContentPackage(
    string Name, PackageVersion Version, string? Description, IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, PackageVersion> Packages, IReadOnlyList<PackageSchema> Schemas, IReadOnlyList<PackagePrompt> Prompts, IReadOnlyDictionary<string, string>? Theme,
    IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Warnings);

/// <summary>
/// The package folder format:
/// <c>package.json</c> (name, version, description, requires { proofcms, features, packages }, schemas [keys in install order], theme { extends }),
/// <c>schemas/{Key}.json</c> ({ name, kind, schema }), <c>prompts/{key}.md</c> (front matter: title, roles, starter, sort; then the body),
/// <c>theme/…</c> (a theme layer, installed as the site theme named after the package) and an optional <c>README.md</c>.
/// </summary>
public static partial class PackageFormat
{
    /// <summary>Features this ProofCMS offers; a package that requires another feature is refused.</summary>
    public static readonly IReadOnlySet<string> Features = new HashSet<string>(StringComparer.Ordinal) { "schemas", "prompts", "site-themes", "post-list" };
    public const int MaxFiles = 300;
    public const int MaxTotalBytes = 4 * 1024 * 1024;

    public static ContentPackage Parse(IReadOnlyDictionary<string, string> raw)
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        var files = raw.ToDictionary(f => f.Key.Replace('\\', '/').TrimStart('/'), f => f.Value, StringComparer.Ordinal);
        if (files.Count == 0) throw CmsException.Invalid("The package has no files.", "Send package.json and the package's other files.");
        if (files.Count > MaxFiles) problems.Add($"The package has {files.Count} files; the most allowed is {MaxFiles}.");
        var total = files.Sum(f => (long)System.Text.Encoding.UTF8.GetByteCount(f.Value));
        if (total > MaxTotalBytes) problems.Add($"The package is {total / 1024} KB in all; the most allowed is {MaxTotalBytes / 1024 / 1024} MB.");

        // package.json
        JsonObject manifest;
        if (!files.TryGetValue("package.json", out var manifestText)) throw CmsException.Invalid("package.json is missing.", "Add package.json with at least a name and a version.");
        try { manifest = JsonNode.Parse(manifestText) as JsonObject ?? throw new JsonException("it is not an object"); }
        catch (JsonException e) { throw CmsException.Invalid($"package.json is not valid JSON: {e.Message}"); }

        var name = Str(manifest, "name");
        if (name is null || !NameRegex().IsMatch(name))
            problems.Add($"package.json: name '{name}' is not valid. Use 2 to 40 lower-case letters, digits and hyphens, starting with a letter.");
        if (!PackageVersion.TryParse(Str(manifest, "version"), out var version))
            problems.Add($"package.json: version '{Str(manifest, "version")}' is not valid. Use major.minor.patch, like 1.0.0.");
        var description = Str(manifest, "description");
        foreach (var key in manifest.Select(kv => kv.Key).Where(k => k is not ("name" or "version" or "description" or "requires" or "schemas" or "theme")))
            warnings.Add($"package.json: '{key}' is not used.");

        var features = new List<string>();
        var needs = new Dictionary<string, PackageVersion>(StringComparer.Ordinal);
        if (manifest["requires"] is JsonObject requires)
        {
            // requires.packages: { "starter": "1.1.0" } means the site must already have starter 1.1.0 or newer, because this
            // package's schemas use its components (keys stay plain, so a package can't carry its own copy of another's schemas).
            if (requires["packages"] is JsonObject ps)
                foreach (var (dep, min) in ps)
                {
                    if (!NameRegex().IsMatch(dep)) problems.Add($"package.json: requires.packages names '{dep}', which is not a package name.");
                    else if (dep == name) problems.Add("package.json: a package can't require itself.");
                    else if (!PackageVersion.TryParse(min?.ToString(), out var minVersion))
                        problems.Add($"package.json: requires.packages.{dep} must be the lowest version that works, like \"1.1.0\".");
                    else needs[dep] = minVersion;
                }
            else if (requires["packages"] is not null) problems.Add("package.json: requires.packages must be an object of package name → lowest version, like { \"starter\": \"1.1.0\" }.");
            foreach (var key in requires.Select(kv => kv.Key).Where(k => k is not ("proofcms" or "features" or "packages")))
                warnings.Add($"package.json: requires.{key} is not used.");
            if (requires["proofcms"] is not null) warnings.Add("package.json: requires.proofcms isn't checked yet, because ProofCMS has no release numbers yet.");
            if (requires["features"] is JsonArray fs)
                foreach (var f in fs.Select(x => x?.ToString() ?? ""))
                {
                    features.Add(f);
                    if (!Features.Contains(f)) problems.Add($"package.json: the package needs the feature '{f}', which this ProofCMS doesn't have. It has: {string.Join(", ", Features)}.");
                }
        }
        else if (manifest["requires"] is not null) problems.Add("package.json: requires must be an object.");

        // schemas, in the order package.json lists them (components before the schemas that nest them).
        var listed = new List<string>();
        if (manifest["schemas"] is JsonArray schemaList) listed.AddRange(schemaList.Select(x => x?.ToString() ?? ""));
        else if (manifest["schemas"] is not null) problems.Add("package.json: schemas must be a list of schema keys.");
        foreach (var dupe in listed.GroupBy(k => k).Where(g => g.Count() > 1)) problems.Add($"package.json: schema '{dupe.Key}' is listed twice.");
        var schemas = new List<PackageSchema>();
        foreach (var key in listed.Distinct())
        {
            if (!SchemaKeyRegex().IsMatch(key)) { problems.Add($"package.json: schema key '{key}' is not valid. Use PascalCase letters and digits, e.g. BlogPost."); continue; }
            var path = $"schemas/{key}.json";
            if (!files.TryGetValue(path, out var text)) { problems.Add($"{path} is missing, though package.json lists {key}."); continue; }
            JsonObject? doc;
            try { doc = JsonNode.Parse(text) as JsonObject; }
            catch (JsonException e) { problems.Add($"{path} is not valid JSON: {e.Message}"); continue; }
            if (doc is null) { problems.Add($"{path} must be an object: {{ \"name\", \"kind\", \"schema\" }}."); continue; }
            var kind = Str(doc, "kind");
            if (kind is not ("page" or "content" or "component" or "media")) problems.Add($"{path}: kind must be page, content, component or media.");
            if (doc["schema"] is not JsonObject schema) { problems.Add($"{path}: schema must be the JSON Schema object."); continue; }
            schemas.Add(new PackageSchema(key, Str(doc, "name") ?? key, kind ?? "content", (JsonObject)schema.DeepClone()));
        }

        // prompts
        var prompts = new List<PackagePrompt>();
        foreach (var (path, text) in files.Where(f => f.Key.StartsWith("prompts/", StringComparison.Ordinal)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var m = PromptPathRegex().Match(path);
            if (!m.Success) { problems.Add($"{path}: prompts are prompts/{{key}}.md, with a key of lower-case letters, digits and hyphens."); continue; }
            if (ParsePrompt(m.Groups[1].Value, path, text, problems) is { } p) prompts.Add(p);
        }

        // theme layer
        Dictionary<string, string>? theme = null;
        var themeFiles = files.Where(f => f.Key.StartsWith("theme/", StringComparison.Ordinal)).ToList();
        if (themeFiles.Count > 0 && name is not null)
        {
            theme = themeFiles.ToDictionary(f => f.Key["theme/".Length..], f => f.Value, StringComparer.Ordinal);
            var extends = (manifest["theme"] as JsonObject)?["extends"]?.ToString();
            JsonObject themeJson;
            try { themeJson = theme.TryGetValue("theme.json", out var tj) ? JsonNode.Parse(tj) as JsonObject ?? new JsonObject() : new JsonObject(); }
            catch (JsonException e) { problems.Add($"theme/theme.json is not valid JSON: {e.Message}"); themeJson = new JsonObject(); }
            if (themeJson["name"]?.ToString() is { } tn && tn != name) warnings.Add($"theme/theme.json: the theme is named after the package ('{name}'), not '{tn}'.");
            themeJson["name"] = name;
            themeJson["description"] ??= description is null ? null : $"The {name} package's theme layer.";
            themeJson["extends"] ??= extends ?? ThemeDefault;
            theme["theme.json"] = themeJson.ToJsonString();
        }
        else if (manifest["theme"] is not null) warnings.Add("package.json: theme is set, but the package has no theme/ files.");

        foreach (var path in files.Keys.Order(StringComparer.Ordinal))
        {
            if (path is "package.json" or "README.md" || path.StartsWith("prompts/", StringComparison.Ordinal) || path.StartsWith("theme/", StringComparison.Ordinal)) continue;
            if (path.StartsWith("skills/", StringComparison.Ordinal)) { problems.Add($"{path}: packages can't add skills yet. Remove the skills/ folder for now."); continue; }
            if (path.StartsWith("schemas/", StringComparison.Ordinal))
            {
                if (!listed.Contains(Path.GetFileNameWithoutExtension(path)) || !path.EndsWith(".json", StringComparison.Ordinal))
                    problems.Add($"{path}: every schema file must be listed in package.json's schemas, in install order.");
                continue;
            }
            problems.Add($"{path}: not a package file. Use package.json, README.md, schemas/{{Key}}.json, prompts/{{key}}.md or theme/….");
        }

        if (problems.Count > 0) throw CmsException.Invalid($"The package{(name is null ? "" : $" '{name}'")} has problems, so nothing was installed.", "Fix the listed problems and try again.", problems);
        return new ContentPackage(name!, version, description, features, needs, schemas, prompts, theme, files, warnings);
    }

    private const string ThemeDefault = "default";

    /// <summary>prompts/{key}.md: optional front matter between --- lines (title, roles, starter, sort), then the prompt text.</summary>
    private static PackagePrompt? ParsePrompt(string key, string path, string text, List<string> problems)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var meta = new Dictionary<string, string>(StringComparer.Ordinal);
        var start = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            var end = Array.FindIndex(lines, 1, l => l.Trim() == "---");
            if (end < 0) { problems.Add($"{path}: the front matter has no closing ---."); return null; }
            for (var i = 1; i < end; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var colon = lines[i].IndexOf(':');
                if (colon <= 0) { problems.Add($"{path}: front matter line '{lines[i].Trim()}' is not 'name: value'."); continue; }
                meta[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim().Trim('"');
            }
            start = end + 1;
        }
        var body = string.Join('\n', lines.Skip(start)).Trim();
        if (body.Length is 0 or > 4000) { problems.Add($"{path}: the prompt text must be 1 to 4000 characters."); return null; }
        var roles = new List<Role>();
        if (meta.TryGetValue("roles", out var rolesText))
            foreach (var r in rolesText.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Enum.TryParse<Role>(r, true, out var role)) roles.Add(role);
                else problems.Add($"{path}: unknown role '{r}'. Use author, approver, developer or admin.");
        var starter = meta.TryGetValue("starter", out var st) && st.Equals("true", StringComparison.OrdinalIgnoreCase);
        var sort = 0;
        if (meta.TryGetValue("sort", out var sortText) && !int.TryParse(sortText, out sort)) problems.Add($"{path}: sort must be a whole number.");
        foreach (var k in meta.Keys.Where(k => k is not ("title" or "roles" or "starter" or "sort"))) problems.Add($"{path}: front matter '{k}' is not used.");
        return new PackagePrompt(key, meta.GetValueOrDefault("title") ?? key, body, roles.Distinct().ToArray(), starter, sort);
    }

    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    [GeneratedRegex("^[a-z][a-z0-9-]{1,39}$")] private static partial Regex NameRegex();
    [GeneratedRegex("^[A-Z][A-Za-z0-9]{1,63}$")] private static partial Regex SchemaKeyRegex();
    [GeneratedRegex("^prompts/([a-z0-9][a-z0-9-]{1,40})\\.md$")] private static partial Regex PromptPathRegex();
}

/// <summary>The first-party packages that ship with ProofCMS (the repo's packages/ folder, embedded in this assembly).</summary>
public static class PackageLibrary
{
    private const string Prefix = "packages/";
    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> All = new(Load);

    public static IReadOnlyList<string> Names => All.Value.Keys.Order(StringComparer.Ordinal).ToList();

    /// <summary>The package's files, or null when no built-in package has that name.</summary>
    public static IReadOnlyDictionary<string, string>? Files(string name) => All.Value.GetValueOrDefault(name);

    public static ContentPackage Get(string name) =>
        Files(name) is { } files ? PackageFormat.Parse(files)
        : throw CmsException.NotFound("Package", name, $"Built-in packages: {string.Join(", ", Names)}. Send files to install your own.");

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        var asm = typeof(PackageLibrary).Assembly;
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var resource in asm.GetManifestResourceNames())
        {
            var path = resource.Replace('\\', '/');
            if (!path.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            var rest = path[Prefix.Length..];
            var slash = rest.IndexOf('/');
            if (slash <= 0) continue;
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var package = rest[..slash];
            if (!result.TryGetValue(package, out var files)) result[package] = files = new Dictionary<string, string>(StringComparer.Ordinal);
            files[rest[(slash + 1)..]] = reader.ReadToEnd();
        }
        return result;
    }
}
