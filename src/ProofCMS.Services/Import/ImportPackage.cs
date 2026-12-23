using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// Reads an import package (docs/import-package): import.json, items/**.json and media files with their metadata JSON beside
// them, from a folder, a .zip or a set of files. Checks the shape of every file the way import-package.schema.json does and
// lists each problem with the file it is in. The site-specific checks (schemas, fields, URLs, references) come later, in
// PackageImport, against a real site.
// ------------------------------------------------------------------------------------------------------------------

/// <summary>One page, content item or media item from a package.</summary>
public sealed class PackageItem
{
    public string Key { get; init; } = "";
    /// <summary>page, content or media.</summary>
    public string Type { get; init; } = "";
    public string Schema { get; init; } = "";
    public string? Url { get; init; }
    public string? Title { get; init; }
    public string? Slug { get; init; }
    public string? Description { get; init; }
    public JsonObject? Seo { get; init; }
    public JsonObject? Brief { get; init; }
    public JsonObject Fields { get; init; } = new();
    public string? Locale { get; init; }
    /// <summary>Media only: the file's path in the package (media/…), resolved from the metadata's folder and its file name.</summary>
    public string? FilePath { get; init; }
    public JsonObject? Source { get; init; }
    public List<string> Notes { get; init; } = [];
    /// <summary>The package file the item came from, for messages.</summary>
    public string Origin { get; init; } = "";
}

public sealed partial class ImportPackage
{
    public const string Format = "proofcms-import/1";
    public const int MaxItems = 2000;
    public const long MaxBytes = 500L * 1024 * 1024;
    private const int MaxFiles = 20_000;

    private readonly Dictionary<string, byte[]> _files;

    private ImportPackage(Dictionary<string, byte[]> files) => _files = files;

    /// <summary>The manifest's name.</summary>
    public string Name { get; private set; } = "";
    /// <summary>The manifest's source, as one line for reports ("TechWayFit CMS, https://techwayfit.com").</summary>
    public string? Source { get; private set; }
    public JsonObject Manifest { get; private set; } = new();
    public List<PackageItem> Items { get; } = [];
    /// <summary>Problems with the package itself. An import with any of them writes nothing.</summary>
    public List<string> Problems { get; } = [];

    public IReadOnlyDictionary<string, string> RequiredPackages { get; private set; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, IReadOnlyList<string>> RequiredFields { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();
    public string? ParentSchema { get; private set; }
    public string? Locale { get; private set; }
    public List<(string From, string To, int Status)> Redirects { get; } = [];
    public List<string> ManifestNotes { get; } = [];

    /// <summary>A file's bytes by its path in the package (forward slashes, no leading slash), or null.</summary>
    public byte[]? File(string path) => _files.GetValueOrDefault(Normalize(path) ?? "");

    public bool HasFile(string path) => Normalize(path) is { } p && _files.ContainsKey(p);

    // ---- reading

    public static ImportPackage FromFolder(string folder)
    {
        var root = System.IO.Path.GetFullPath(folder);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"No folder at {folder}.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Split('/').Any(p => p.StartsWith('.'))) continue;   // .git, .DS_Store and the like
            var bytes = System.IO.File.ReadAllBytes(path);
            total += bytes.Length;
            if (total > MaxBytes || files.Count >= MaxFiles) return TooBig();
            files[rel] = bytes;
        }
        return Read(files);
    }

    public static ImportPackage FromZip(byte[] zip)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;
                var rel = entry.FullName.Replace('\\', '/');
                if (rel.Split('/').Any(p => p.StartsWith('.')) || rel.StartsWith("__MACOSX/", StringComparison.Ordinal)) continue;
                if (files.Count >= MaxFiles || entry.Length > MaxBytes - total) return TooBig();
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                // Read no more than the entry says it holds, so a crafted archive can't expand past the limit.
                var chunk = new byte[81920];
                int n;
                while ((n = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    buffer.Write(chunk, 0, n);
                    if (buffer.Length > entry.Length || total + buffer.Length > MaxBytes) return TooBig();
                }
                total += buffer.Length;
                files[rel] = buffer.ToArray();
            }
        }
        catch (InvalidDataException e)
        {
            var bad = new ImportPackage(new Dictionary<string, byte[]>());
            bad.Problems.Add($"The file isn't a readable .zip ({e.Message}).");
            return bad;
        }
        return Read(files);
    }

    /// <summary>Reads a package from its files, path → bytes. A single top folder holding import.json is taken as the root.</summary>
    public static ImportPackage Read(IReadOnlyDictionary<string, byte[]> input)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var bad = new List<string>();
        foreach (var (path, bytes) in input)
        {
            if (Normalize(path) is { } p) files[p] = bytes;
            else bad.Add(path);
        }
        if (!files.ContainsKey("import.json"))
        {
            var tops = files.Keys.Select(k => k.Split('/')[0]).Distinct().ToList();
            if (tops.Count == 1 && files.ContainsKey(tops[0] + "/import.json"))
                files = files.ToDictionary(f => f.Key[(tops[0].Length + 1)..], f => f.Value, StringComparer.Ordinal);
        }
        var package = new ImportPackage(files);
        foreach (var b in bad) package.Problems.Add($"{b}: a file path must stay inside the package (no .., no drive or leading slash).");
        package.Parse();
        return package;
    }

    private static ImportPackage TooBig()
    {
        var p = new ImportPackage(new Dictionary<string, byte[]>());
        p.Problems.Add($"The package is larger than {MaxBytes / 1024 / 1024} MB or holds more than {MaxFiles:N0} files. Split it into several packages.");
        return p;
    }

    /// <summary>A safe relative path with forward slashes, or null when it would leave the package.</summary>
    private static string? Normalize(string path)
    {
        var p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        if (p.Length == 0 || p.StartsWith('/') || p.Contains(':')) return null;
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(s => s is "." or "..")) return null;
        return string.Join('/', parts);
    }

    // ---- checking

    private void Parse()
    {
        if (Problems.Count > 0 && _files.Count == 0) return;
        if (!_files.TryGetValue("import.json", out var manifestBytes))
        {
            Problems.Add("import.json is missing: a package needs its manifest at the top (see docs/import-package).");
            return;
        }
        if (JsonFile("import.json", manifestBytes) is not { } manifest) return;
        Manifest = manifest;
        CheckManifest(manifest);

        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in _files.Keys.Order(StringComparer.Ordinal))
        {
            var isItem = path.StartsWith("items/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            var isMedia = path.StartsWith("media/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                          && (_files.ContainsKey(path[..^5]) || !IsDataFile(path));
            if (!isItem && !isMedia) continue;
            if (JsonFile(path, _files[path]) is not { } json) continue;
            if (ReadItem(path, json, isMedia) is not { } item) continue;
            if (keys.TryGetValue(item.Key, out var first)) { Problems.Add($"{path}: key \"{item.Key}\" is also used by {first}; every key must be unique."); continue; }
            keys[item.Key] = path;
            Items.Add(item);
        }
        foreach (var path in _files.Keys.Where(p => p.StartsWith("media/", StringComparison.Ordinal) && IsDataFile(p) && !_files.ContainsKey(p + ".json")))
            Problems.Add($"{path} has no metadata file beside it ({System.IO.Path.GetFileName(path)}.json).");
        if (Items.Count == 0 && Problems.Count == 0) Problems.Add("The package has no items: put one JSON file per page or item under items/.");
        if (Items.Count > MaxItems) Problems.Add($"The package has {Items.Count:N0} items; one package takes up to {MaxItems:N0}. Split it.");
    }

    /// <summary>A file in media/ that isn't itself a metadata file: anything not ending in .json, or x.json beside nothing.</summary>
    private bool IsDataFile(string path) => !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || _files.ContainsKey(path + ".json");

    private JsonObject? JsonFile(string path, byte[] bytes)
    {
        try
        {
            var node = JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'),
                documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (node is JsonObject o) return o;
            Problems.Add($"{path}: must hold one JSON object.");
        }
        catch (JsonException e) { Problems.Add($"{path}: not valid JSON ({e.Message})"); }
        return null;
    }

    private void CheckManifest(JsonObject m)
    {
        Unknown("import.json", m, "format", "name", "source", "requires", "defaults", "redirects", "notes");
        var format = Str(m, "format");
        if (format != Format)
            Problems.Add(format is null ? $"import.json: \"format\" is missing; write \"{Format}\"."
                : $"import.json: format \"{format}\" isn't one this ProofCMS reads; it reads \"{Format}\".");
        Name = Str(m, "name") ?? "";
        if (Name.Trim().Length is 0 or > 120) Problems.Add("import.json: \"name\" must be 1 to 120 characters.");
        if (m["source"] is JsonObject src)
        {
            Unknown("import.json source", src, "id", "name", "url", "status", "exported_at");
            Source = string.Join(", ", new[] { Str(src, "name"), Str(src, "url") }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (Source.Length == 0) Source = null;
        }
        else if (m["source"] is not null) Problems.Add("import.json: \"source\" must be an object.");

        if (m["requires"] is JsonObject req)
        {
            Unknown("import.json requires", req, "packages", "fields");
            if (req["packages"] is JsonObject pk)
            {
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (name, v) in pk)
                {
                    var version = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;
                    if (version is null || !VersionPattern().IsMatch(version)) Problems.Add($"import.json: requires.packages.{name} must be a version like \"1.0.0\".");
                    else d[name] = version;
                }
                RequiredPackages = d;
            }
            if (req["fields"] is JsonObject fs)
            {
                var d = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                foreach (var (schema, v) in fs)
                {
                    if (v is JsonArray a && a.All(x => x is JsonValue xv && xv.TryGetValue<string>(out _))) d[schema] = a.Select(x => x!.GetValue<string>()).ToList();
                    else Problems.Add($"import.json: requires.fields.{schema} must be a list of field names.");
                }
                RequiredFields = d;
            }
        }
        if (m["defaults"] is JsonObject def)
        {
            Unknown("import.json defaults", def, "parent_schema", "locale");
            ParentSchema = Str(def, "parent_schema");
            if (ParentSchema is not null && !SchemaKeyPattern().IsMatch(ParentSchema)) Problems.Add($"import.json: defaults.parent_schema \"{ParentSchema}\" isn't a schema key (like BlogIndex).");
            Locale = Str(def, "locale");
            if (Locale is not null && !LocalePattern().IsMatch(Locale)) Problems.Add($"import.json: defaults.locale \"{Locale}\" isn't a locale (like en or en-GB).");
        }
        if (m["redirects"] is JsonArray redirects)
        {
            var n = 0;
            foreach (var r in redirects)
            {
                n++;
                if (r is not JsonObject o || Str(o, "from") is not { } from || Str(o, "to") is not { } to)
                { Problems.Add($"import.json: redirect {n} needs \"from\" and \"to\"."); continue; }
                Unknown($"import.json redirect {n}", o, "from", "to", "status");
                var status = o["status"] is JsonValue sv && sv.TryGetValue<int>(out var code) ? code : 301;
                Redirects.Add((from, to, status));
            }
        }
        else if (m["redirects"] is not null) Problems.Add("import.json: \"redirects\" must be a list of { from, to, status }.");
        if (m["notes"] is JsonArray notes) ManifestNotes.AddRange(notes.OfType<JsonValue>().Select(v => v.ToString()));
    }

    private PackageItem? ReadItem(string path, JsonObject o, bool isMedia)
    {
        var before = Problems.Count;
        Unknown(path, o, "key", "type", "schema", "url", "title", "slug", "description", "locale", "seo", "brief", "fields", "file", "source", "notes");
        var key = Str(o, "key");
        var type = Str(o, "type");
        var schema = Str(o, "schema");
        if (key is null || !KeyPattern().IsMatch(key)) Problems.Add($"{path}: \"key\" must be 1 to 200 letters, digits or / _ . - (like post/llms-explained).");
        if (type is not ("page" or "content" or "media")) Problems.Add($"{path}: \"type\" must be page, content or media.");
        if (schema is null || !SchemaKeyPattern().IsMatch(schema)) Problems.Add($"{path}: \"schema\" must be a schema key on the site (like BlogPost).");
        if (o["fields"] is not JsonObject fields) { Problems.Add($"{path}: \"fields\" must be an object (it may be empty)."); fields = new JsonObject(); }

        var url = Str(o, "url");
        var title = Str(o, "title");
        var slug = Str(o, "slug");
        string? file = null;
        if (type == "page")
        {
            if (url is null) Problems.Add($"{path}: a page needs \"url\".");
            else if (!UrlPattern().IsMatch(url)) Problems.Add($"{path}: url \"{url}\" must be lower case with - between words, starting with /, at most 7 levels.");
            if (string.IsNullOrWhiteSpace(title)) Problems.Add($"{path}: a page needs \"title\".");
            if (slug is not null) Problems.Add($"{path}: a page takes its address from url; leave out \"slug\".");
            if (o["file"] is not null) Problems.Add($"{path}: only media items have \"file\".");
            if (isMedia) Problems.Add($"{path}: a file in media/ must describe a media item.");
        }
        else if (type is "content" or "media")
        {
            if (url is not null) Problems.Add($"{path}: only pages have \"url\"; {type} items live under /data and take a \"slug\".");
            if (slug is not null && !SlugPattern().IsMatch(slug)) Problems.Add($"{path}: slug \"{slug}\" must be lower case with - between words.");
            if (string.IsNullOrWhiteSpace(title) && slug is null) Problems.Add($"{path}: give a \"title\" (its name) or a \"slug\".");
            if (type == "media")
            {
                var name = Str(o, "file");
                if (name is null) Problems.Add($"{path}: a media item needs \"file\": the file's name in the same folder.");
                else if (name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0) Problems.Add($"{path}: \"file\" must be a file name in the same folder, not a path or address.");
                else
                {
                    var folder = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
                    file = folder.Length == 0 ? name : $"{folder}/{name}";
                    if (!_files.ContainsKey(file)) Problems.Add($"{path}: the file {file} isn't in the package.");
                }
            }
            else if (o["file"] is not null) Problems.Add($"{path}: only media items have \"file\".");
        }
        if (o["seo"] is { } seo and not JsonObject) Problems.Add($"{path}: \"seo\" must be an object.");
        if (o["brief"] is { } brief and not JsonObject) Problems.Add($"{path}: \"brief\" must be an object.");
        if (o["source"] is { } source and not JsonObject) Problems.Add($"{path}: \"source\" must be an object.");
        var locale = Str(o, "locale");
        if (locale is not null && !LocalePattern().IsMatch(locale)) Problems.Add($"{path}: locale \"{locale}\" isn't a locale (like en or en-GB).");
        if (Str(o, "description") is { Length: > 300 }) Problems.Add($"{path}: \"description\" is longer than 300 characters.");
        if (title is { Length: > 300 }) Problems.Add($"{path}: \"title\" is longer than 300 characters.");
        if (Problems.Count > before) return null;

        return new PackageItem
        {
            Key = key!, Type = type!, Schema = schema!, Url = url, Title = title?.Trim(), Slug = slug, Description = Str(o, "description")?.Trim(),
            Seo = o["seo"]?.DeepClone() as JsonObject, Brief = o["brief"]?.DeepClone() as JsonObject, Fields = (JsonObject)fields.DeepClone(),
            Locale = locale, FilePath = file, Source = o["source"]?.DeepClone() as JsonObject,
            Notes = o["notes"] is JsonArray n ? n.OfType<JsonValue>().Select(v => v.ToString()).ToList() : [], Origin = path,
        };
    }

    private void Unknown(string where, JsonObject o, params string[] known)
    {
        foreach (var (k, _) in o)
            if (!known.Contains(k)) Problems.Add($"{where}: unknown key \"{k}\" (it takes {string.Join(", ", known)}).");
    }

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9/_.-]{0,199}$")] private static partial Regex KeyPattern();
    [GeneratedRegex(@"^[A-Z][A-Za-z0-9]{1,63}$")] private static partial Regex SchemaKeyPattern();
    [GeneratedRegex(@"^/([a-z0-9]+(-[a-z0-9]+)*(/[a-z0-9]+(-[a-z0-9]+)*){0,6})?$")] private static partial Regex UrlPattern();
    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*$")] private static partial Regex SlugPattern();
    [GeneratedRegex(@"^\d+\.\d+\.\d+$")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"^[a-z]{2}(-[A-Z]{2})?$")] private static partial Regex LocalePattern();
}
