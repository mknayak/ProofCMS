using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services.Authoring;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// The one importer: writes an import package (docs/import-package) into a site as drafts. It knows nothing about any
// particular old site. Every item is checked against the site's installed schemas, zones and content rules; references
// between items (@key) are resolved in an order that puts what an item points at first; HTML and Markdown bodies become
// blocks; media files go into the media library. Everything happens in one store session, and the writes are kept only
// when nothing failed: a dry run, or a package with any problem, writes nothing.
// ------------------------------------------------------------------------------------------------------------------

public sealed partial class PackageImport(CmsContext ctx)
{
    public async Task<ImportReport> ExecuteAsync(CallerContext caller, string siteKey, ImportPackage package, bool dryRun, CancellationToken ct = default)
    {
        var report = new ImportReport
        {
            Action = "import", DryRun = dryRun, At = ctx.Clock.UtcNow, Source = package.Source,
            Name = string.IsNullOrWhiteSpace(package.Name) ? null : package.Name.Trim(),
        };
        report.Problems.AddRange(package.Problems);
        report.Notes.AddRange(package.ManifestNotes);
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, siteKey, Permission.EditContent, ct);
        report.Site = site.Key;
        if (package.Problems.Count > 0) return report;

        var batchId = Ids.New("imp");
        await new Run(ctx, s, caller, site, package, report, dryRun, batchId).ExecuteAsync(ct);
        if (dryRun || report.HasProblems) return report;

        report.BatchId = batchId;
        report.Committed = true;
        var now = ctx.Clock.UtcNow;
        await s.Imports.AddAsync(new ImportBatch
        {
            Id = batchId, SiteId = site.Id, Name = report.Name ?? batchId, Source = report.Source, Status = "imported", Report = report.ToJson(),
            CreatedBy = caller.UserId, Agent = caller.Agent, CreatedAt = now, UpdatedAt = now,
        }, ct);
        await Audit.WriteAsync(s, ctx, caller, "import_package", report.Summary(), site.Id, ct: ct);
        await s.CommitAsync(ct);
        return report;
    }

    /// <summary>Stands in for an item id while the item it names is still to be created; replaced before the import ends.</summary>
    internal const string PendingId = "pending-import";

    private sealed class Node(PackageItem item, ImportEntry entry)
    {
        public PackageItem Item { get; } = item;
        public ImportEntry Entry { get; } = entry;
        public string Key => Item.Key;
        public LoadedSchema? Schema { get; set; }
        public JsonObject Fields { get; set; } = new();
        public string Locale { get; set; } = "en";
        public string? Brief { get; set; }
        /// <summary>Keys this item points at with a reference, or sits under: they must exist first.</summary>
        public HashSet<string> Hard { get; } = new(StringComparer.Ordinal);
        /// <summary>Keys whose id this item holds as text ($id): better first, but a placeholder will do.</summary>
        public HashSet<string> Soft { get; } = new(StringComparer.Ordinal);
        public bool Failed => Entry.Outcome == "failed";
        public bool Kept => Entry.Outcome == "kept";
    }

    private sealed class Run(CmsContext ctx, IStoreSession s, CallerContext caller, Site site, ImportPackage package, ImportReport report, bool dryRun, string batchId)
    {
        private readonly ContentWriter _writer = new(ctx, s);
        private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Node> _pageAt = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Node> _mediaFile = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LoadedSchema?> _schemas = new(StringComparer.Ordinal);
        private readonly List<(ImportEntry Entry, ItemVersion Version)> _created = [];
        private readonly List<(Node Node, Item Item, ItemVersion Version)> _patches = [];
        private readonly List<ImportEntry> _order = [];
        private LoadedSchema? _parentSchema;

        private string Done => dryRun ? "would_create" : "created";

        public async Task ExecuteAsync(CancellationToken ct)
        {
            await RequirementsAsync(ct);
            foreach (var item in package.Items)
            {
                var entry = new ImportEntry
                {
                    Key = item.Key, Kind = item.Type, Schema = item.Schema, Title = item.Title ?? item.Slug ?? item.Key, Url = item.Url,
                    SourceId = Str(item.Source, "id"), SourceStatus = Str(item.Source, "status"),
                };
                entry.Notes.AddRange(item.Notes);
                report.Entries.Add(entry);
                var node = new Node(item, entry);
                _nodes[item.Key] = node;
                if (item.Type == "page") _pageAt[Paths.NormalizeUrl(item.Url!)] = node;
                if (item.FilePath is not null) _mediaFile[item.FilePath] = node;
            }
            foreach (var node in _nodes.Values) await PrepareAsync(node, ct);
            Propagate();

            foreach (var node in Order(_nodes.Values.Where(n => !n.Failed && !n.Kept).ToList()))
            {
                if (node.Failed) continue;
                await CreateAsync(node, ct);
            }
            foreach (var (node, item, version) in _patches)
            {
                if (node.Failed) continue;
                var problems = new List<string>();
                var fields = (JsonObject)(await ResolveAsync(node.Fields.DeepClone(), node, problems, deferOk: false, ct))!;
                if (problems.Count > 0) { Fail(node.Entry, problems.ToArray()); continue; }
                try { await _writer.SaveAsync(item, version, Parsed(fields), null, isNew: false, node.Schema!, ct); }
                catch (CmsException e) { Fail(node.Entry, [e.Message, .. e.Details.Take(8)]); }
            }
            foreach (var (entry, version) in _created) entry.ContentHash = version.ContentHash;
            await RedirectsAsync(ct);

            // The report lists items in the order they were made, which is the order submit and undo need.
            var rest = report.Entries.Where(e => !_order.Contains(e)).ToList();
            report.Entries.Clear();
            report.Entries.AddRange(_order);
            report.Entries.AddRange(rest);
        }

        // ---- what the site must have

        private async Task RequirementsAsync(CancellationToken ct)
        {
            if (package.RequiredPackages.Count > 0)
            {
                var installed = (await s.Packages.ListAsync(site.Id, ct)).ToDictionary(p => p.Name, p => p.Version, StringComparer.Ordinal);
                foreach (var (name, min) in package.RequiredPackages)
                {
                    if (!installed.TryGetValue(name, out var have))
                        report.Problems.Add($"The site needs the {name} package ({min} or later), and it isn't installed. A Developer installs it with manage_packages.");
                    else if (Older(have, min))
                        report.Problems.Add($"The site has the {name} package {have}; this package needs {min} or later. A Developer upgrades it with manage_packages.");
                }
            }
            foreach (var (key, fields) in package.RequiredFields)
            {
                var schema = await SchemaAsync(key, null, ct);
                if (schema is null) { report.Problems.Add($"The site has no {key} schema, which this package adds fields to."); continue; }
                var have = schema.Doc.PropertyNames.ToHashSet(StringComparer.Ordinal);
                var missing = fields.Where(f => !have.Contains(f)).ToList();
                if (missing.Count > 0)
                    report.Problems.Add($"The site's {key} has no {string.Join(", ", missing)} field{(missing.Count > 1 ? "s" : "")}. Add {(missing.Count > 1 ? "them" : "it")} to the schema (a Developer, with save_schema or the package's prompt), then import again.");
            }
            if (package.ParentSchema is { } parent)
            {
                _parentSchema = await SchemaAsync(parent, "page", ct);
                if (_parentSchema is null) report.Problems.Add($"defaults.parent_schema is {parent}, and the site has no active page schema with that key.");
            }
        }

        private static bool Older(string have, string min)
        {
            static int[] Parts(string v) => v.Split('.').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Concat([0, 0, 0]).Take(3).ToArray();
            var (a, b) = (Parts(have), Parts(min));
            for (var i = 0; i < 3; i++) if (a[i] != b[i]) return a[i] < b[i];
            return false;
        }

        private async Task<LoadedSchema?> SchemaAsync(string key, string? type, CancellationToken ct)
        {
            var cacheKey = $"{type}:{key}";
            if (_schemas.TryGetValue(cacheKey, out var known)) return known;
            SchemaKind[] kinds = type switch
            {
                "page" => [SchemaKind.Page],
                "content" => [SchemaKind.Content, SchemaKind.Component],
                "media" => [SchemaKind.Media],
                _ => [SchemaKind.Page, SchemaKind.Content, SchemaKind.Component, SchemaKind.Media],
            };
            LoadedSchema? schema;
            try { schema = await _writer.ActiveSchemaAsync(site.Id, key, ct, kinds); }
            catch (CmsException) { schema = null; }
            return _schemas[cacheKey] = schema;
        }

        // ---- checking and preparing one item

        private async Task PrepareAsync(Node node, CancellationToken ct)
        {
            var item = node.Item;
            var entry = node.Entry;
            node.Schema = await SchemaAsync(item.Schema, item.Type, ct);
            if (node.Schema is null)
            {
                Fail(entry, $"the site has no active {item.Type} schema {item.Schema}; install the package that has it, or use one of the site's schemas");
                return;
            }
            node.Locale = item.Locale ?? package.Locale ?? site.DefaultLocale;
            if (!site.Locales.Contains(node.Locale)) { Fail(entry, $"the site has no {node.Locale} locale (it has {string.Join(", ", site.Locales)})"); return; }

            // Already on the site: left as it is, so a run can be repeated.
            var path = item.Type == "page" ? Paths.UrlToTreePath(Paths.NormalizeUrl(item.Url!)) : DataPath(node);
            entry.Path = path;
            if (await s.Items.GetByPathAsync(site.Id, path, ct) is { } existing)
            {
                if (existing.ArchivedAt is not null) { Fail(entry, $"{path} belongs to an archived item, which still holds it"); return; }
                entry.Outcome = "kept";
                entry.ItemId = existing.Id;
                entry.Notes.Add(item.Type == "page" ? "a page already has this address; it was left as it is" : "an item is already at this path; it was left as it is");
                _ids[item.Key] = existing.Id;
                return;
            }

            if (item.Seo is not null)
                foreach (var (k, _) in item.Seo)
                    if (!SeoKey().IsMatch(k)) Fail(entry, $"seo.{k}: seo takes og:* tags and structured_data");
            if (item.Brief is not null)
            {
                try { node.Brief = Review.ContentBrief.Merge("{}", item.Brief).ToJson(); }
                catch (CmsException e) { Fail(entry, $"brief: {e.Message}"); }
            }

            var fields = (JsonObject)item.Fields.DeepClone();
            if (item.Type == "page")
            {
                if (Paths.ValidateUrl(Paths.NormalizeUrl(item.Url!)) is { Count: > 0 } bad) Fail(entry, $"url: {string.Join(" ", bad)}");
                if (fields["zones"] is JsonObject zones) fields["zones"] = Zones(node, zones);
                else if (fields["zones"] is not null) Fail(entry, "fields.zones must be an object of zone name → blocks, { html }, { markdown } or text");
                // The page above it, when it comes from the package, must exist first.
                var segments = Paths.NormalizeUrl(item.Url!).Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                for (var depth = 1; depth < segments.Length; depth++)
                    if (_pageAt.TryGetValue("/" + string.Join('/', segments.Take(depth)), out var parent)) node.Hard.Add(parent.Key);
            }
            else if (fields["zones"] is not null) Fail(entry, "only pages have zones");
            node.Fields = fields;
            Collect(fields, node);
        }

        /// <summary>The /data path of a content or media item: /data/{schema}/{slug}.</summary>
        private static string DataPath(Node node) => $"{Paths.DataRoot}/{Paths.Slugify(node.Item.Schema)}/{Slug(node)}";

        /// <summary>The slug of a content or media item: as given, or made from its title (or a media item's file name).</summary>
        private static string Slug(Node node) => node.Item.Slug ?? Paths.Slugify(Name(node));

        private static string Name(Node node) => node.Item.Title
            ?? (node.Item.FilePath is { } f ? System.IO.Path.GetFileNameWithoutExtension(f) : node.Item.Slug ?? node.Item.Key);

        /// <summary>Each zone as blocks: blocks as given, or HTML and Markdown converted. Block ids are made unique across the page.</summary>
        private JsonObject Zones(Node node, JsonObject zones)
        {
            var result = new JsonObject();
            foreach (var (name, value) in zones)
            {
                ConvertedBody? converted = null;
                switch (value)
                {
                    case JsonArray blocks:
                        var list = new JsonArray();
                        var n = 0;
                        foreach (var b in blocks)
                        {
                            n++;
                            if (b is JsonObject o && o["type"] is JsonValue) list.Add(o.DeepClone());
                            else Fail(node.Entry, $"zones.{name}[{n - 1}]: a block is an object with a type and inline fields (or a ref)");
                        }
                        result[name] = list;
                        continue;
                    case JsonObject o when o["html"] is JsonValue h && o.Count == 1:
                        converted = HtmlBlocks.Convert(h.ToString());
                        break;
                    case JsonObject o when o["markdown"] is JsonValue m && o.Count == 1:
                        converted = MarkdownHtml.ToBlocks(m.ToString());
                        break;
                    case JsonValue v when v.TryGetValue<string>(out var text):
                        converted = text.TrimStart().StartsWith('<') ? HtmlBlocks.Convert(text) : MarkdownHtml.ToBlocks(text);
                        break;
                    default:
                        Fail(node.Entry, $"zones.{name}: give a list of blocks, {{ \"html\": … }}, {{ \"markdown\": … }} or a string");
                        continue;
                }
                foreach (var note in converted.Notes)
                    if (!node.Entry.Notes.Contains($"{name}: {note}")) node.Entry.Notes.Add($"{name}: {note}");
                foreach (var (blockId, img) in converted.Images)
                {
                    var block = converted.Blocks.First(b => b["id"]?.ToString() == blockId);
                    var file = MediaPath(img.Src);
                    if (file is not null && _mediaFile.TryGetValue(file, out var media))
                    {
                        block["inline"]!.AsObject()["image"] = new JsonObject { ["ref"] = "@" + media.Key };
                        continue;
                    }
                    converted.Blocks.Remove(block);
                    node.Entry.Notes.Add($"{name}: an image ({img.Src}) was left out: it isn't a file in the package's media folder with a metadata file");
                }
                result[name] = new JsonArray(converted.Blocks.Select(b => (JsonNode)b).ToArray());
            }

            // Block ids: keep a given id where it is unique, number the rest b1, b2, … across all zones.
            var used = new HashSet<string>(StringComparer.Ordinal);
            var renumber = new List<JsonObject>();
            foreach (var (_, z) in result)
                foreach (var b in z!.AsArray().OfType<JsonObject>())
                {
                    var id = b["id"]?.ToString();
                    if (id is not null && BlockId().IsMatch(id) && used.Add(id)) continue;
                    renumber.Add(b);
                }
            var next = 1;
            foreach (var b in renumber)
            {
                while (used.Contains($"b{next}")) next++;
                b["id"] = $"b{next}";
                used.Add($"b{next}");
            }
            // Move "id" to the front of each block so stored blocks read the usual way.
            foreach (var (name, z) in result.ToList())
                result[name] = new JsonArray(z!.AsArray().OfType<JsonObject>().Select(b =>
                {
                    var o = new JsonObject { ["id"] = b["id"]!.DeepClone() };
                    foreach (var (k, v) in b) if (k != "id") o[k] = v?.DeepClone();
                    return (JsonNode)o;
                }).ToArray());
            return result;
        }

        /// <summary>A body's image source as a package path (media/…), or null when it points anywhere else.</summary>
        private static string? MediaPath(string src)
        {
            var t = Uri.UnescapeDataString(src.Trim());
            while (t.StartsWith("./", StringComparison.Ordinal)) t = t[2..];
            t = t.TrimStart('/');
            return t.StartsWith("media/", StringComparison.Ordinal) && !t.Contains("..", StringComparison.Ordinal) ? t : null;
        }

        /// <summary>Notes every @key the fields point at, and fails the item for a key the package doesn't have.</summary>
        private void Collect(JsonNode? n, Node node)
        {
            switch (n)
            {
                case JsonObject o:
                    if (o.Count == 1 && o["$id"] is JsonValue idv && idv.ToString() is { } idRef)
                    {
                        if (idRef.StartsWith('@')) Point(idRef[1..], node, soft: true);
                        return;
                    }
                    foreach (var (k, v) in o)
                    {
                        if (k == "ref" && v is JsonValue rv && rv.TryGetValue<string>(out var r) && r.StartsWith('@')) Point(r[1..], node, soft: false);
                        else Collect(v, node);
                    }
                    break;
                case JsonArray a:
                    foreach (var v in a) Collect(v, node);
                    break;
            }
        }

        private void Point(string key, Node node, bool soft)
        {
            if (key == node.Key) { Fail(node.Entry, $"@{key} points at the item itself"); return; }
            if (!_nodes.ContainsKey(key)) { Fail(node.Entry, $"@{key} isn't an item in the package"); return; }
            (soft ? node.Soft : node.Hard).Add(key);
        }

        /// <summary>An item that points at a failed item fails too, so the report says where each chain starts.</summary>
        private void Propagate()
        {
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var node in _nodes.Values.Where(n => !n.Failed && !n.Kept))
                    foreach (var k in node.Hard.Concat(node.Soft))
                        if (_nodes[k].Failed)
                        {
                            Fail(node.Entry, $"it points at @{k}, which has problems of its own (see that item)");
                            changed = true;
                            break;
                        }
            }
        }

        /// <summary>
        /// Creation order: an item after what it points at and its parent page. A loop is broken first at a $id (which takes a
        /// placeholder), then at a reference (left out and filled in once both items exist).
        /// </summary>
        private static List<Node> Order(List<Node> nodes)
        {
            var todo = nodes.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
            var placed = new HashSet<string>(StringComparer.Ordinal);
            var pending = new List<Node>(nodes);
            var result = new List<Node>();
            bool Clear(string k) => placed.Contains(k) || !todo.Contains(k);
            while (pending.Count > 0)
            {
                var next = pending.FirstOrDefault(n => n.Hard.All(Clear) && n.Soft.All(Clear))
                           ?? pending.FirstOrDefault(n => n.Hard.All(Clear))
                           ?? pending.OrderBy(n => n.Hard.Count(k => !Clear(k))).First();
                result.Add(next);
                placed.Add(next.Key);
                pending.Remove(next);
            }
            return result;
        }

        // ---- references

        /// <summary>
        /// Puts ids in place of @key, site paths and { "$id": … }. A reference to an item still to be created is left out (with
        /// <paramref name="deferOk"/>) and the item is filled in again at the end; any other reference that can't be found is a problem.
        /// </summary>
        private async Task<JsonNode?> ResolveAsync(JsonNode? n, Node owner, List<string> problems, bool deferOk, CancellationToken ct)
        {
            switch (n)
            {
                case JsonObject o when o.Count == 1 && o["$id"] is JsonValue idv:
                {
                    var (id, wait) = await RefAsync(idv.ToString(), problems, deferOk, ct);
                    if (wait) { Defer(owner); return JsonValue.Create(PendingId); }
                    return id is null ? Remove : JsonValue.Create(id);
                }
                case JsonObject o:
                {
                    var copy = new JsonObject();
                    foreach (var (k, v) in o)
                    {
                        if (k == "ref" && v is JsonValue rv && rv.TryGetValue<string>(out var r))
                        {
                            var (id, wait) = await RefAsync(r, problems, deferOk, ct);
                            if (wait) { Defer(owner); return Remove; }
                            if (id is null) return Remove;
                            copy[k] = id;
                            continue;
                        }
                        var t = await ResolveAsync(v, owner, problems, deferOk, ct);
                        if (!ReferenceEquals(t, Remove)) copy[k] = t;
                    }
                    return copy;
                }
                case JsonArray a:
                {
                    var copy = new JsonArray();
                    foreach (var v in a)
                    {
                        var t = await ResolveAsync(v, owner, problems, deferOk, ct);
                        if (!ReferenceEquals(t, Remove)) copy.Add(t);
                    }
                    return copy;
                }
                default:
                    return n?.DeepClone();
            }
        }

        private static readonly JsonNode Remove = JsonValue.Create("\u0000remove")!;

        private void Defer(Node owner)
        {
            if (!_deferred.Contains(owner)) _deferred.Add(owner);
        }

        private readonly List<Node> _deferred = [];

        private async Task<(string? Id, bool Wait)> RefAsync(string value, List<string> problems, bool deferOk, CancellationToken ct)
        {
            if (value.StartsWith('@'))
            {
                var key = value[1..];
                if (_ids.TryGetValue(key, out var id)) return (id, false);
                if (_nodes.TryGetValue(key, out var target) && !target.Failed && deferOk) return (null, true);
                problems.Add($"{value} couldn't be imported, so nothing can point at it");
                return (null, false);
            }
            if (value.StartsWith('/'))
            {
                var path = value.StartsWith(Paths.DataRoot + "/", StringComparison.Ordinal) || value.StartsWith(Paths.WebRoot + "/", StringComparison.Ordinal)
                    ? value : Paths.UrlToTreePath(Paths.NormalizeUrl(value));
                if (await s.Items.GetByPathAsync(site.Id, path, ct) is { ArchivedAt: null } found) return (found.Id, false);
                problems.Add($"{value} isn't on the site");
                return (null, false);
            }
            return (value, false);   // an item id (itm_…): the schema checks say if it exists
        }

        // ---- writes

        private async Task CreateAsync(Node node, CancellationToken ct)
        {
            var problems = new List<string>();
            _deferred.Clear();
            var fields = (JsonObject)(await ResolveAsync(node.Fields, node, problems, deferOk: true, ct))!;
            if (problems.Count > 0) { Fail(node.Entry, problems.ToArray()); return; }
            var deferred = _deferred.Contains(node);

            (Item Item, ItemVersion Version)? made = node.Item.Type switch
            {
                "page" => await CreatePageAsync(node, fields, ct),
                "media" => await CreateMediaAsync(node, fields, ct),
                _ => await CreateDataAsync(node.Schema!, Name(node), Slug(node), fields, node.Entry, node.Locale, ct),
            };
            if (made is not { } m) return;
            _ids[node.Key] = m.Item.Id;
            if (deferred) _patches.Add((node, m.Item, m.Version));
        }

        private async Task<(Item, ItemVersion)?> CreatePageAsync(Node node, JsonObject fields, CancellationToken ct)
        {
            var url = Paths.NormalizeUrl(node.Item.Url!);
            if (!await EnsureParentsAsync(url, node.Entry, ct)) return null;
            var seo = node.Item.Seo?.DeepClone() as JsonObject;
            return await CreatePageAsync(url, node.Item.Title!, node.Item.Description, node.Schema!, fields, seo, node.Brief, node.Locale, node.Entry, ct);
        }

        private async Task<(Item, ItemVersion)?> CreateMediaAsync(Node node, JsonObject fields, CancellationToken ct)
        {
            if (ctx.Media is null) { Fail(node.Entry, "this ProofCMS host has no media storage configured, so files can't be imported"); return null; }
            var bytes = package.File(node.Item.FilePath!)!;
            var fileName = System.IO.Path.GetFileName(node.Item.FilePath!);
            try
            {
                var file = await ctx.Media.SaveAsync(site.Key, fileName, bytes, dryRun, ct);
                if (fields["url"] is not null) node.Entry.Notes.Add("its url field was replaced by the stored file");
                fields["url"] = file.Ref;
                var props = node.Schema!.Doc.PropertyNames.ToHashSet(StringComparer.Ordinal);
                if (file.Width is int w && props.Contains("width") && fields["width"] is null) fields["width"] = w;
                if (file.Height is int h && props.Contains("height") && fields["height"] is null) fields["height"] = h;
            }
            catch (CmsException e) { Fail(node.Entry, $"{node.Item.FilePath}: {e.Message}"); return null; }
            return await CreateDataAsync(node.Schema!, Name(node), Slug(node), fields, node.Entry, node.Locale, ct);
        }

        /// <summary>Makes sure every page above the URL exists: from the site, from the package (made first), or added from defaults.parent_schema.</summary>
        private async Task<bool> EnsureParentsAsync(string url, ImportEntry entry, CancellationToken ct)
        {
            var segments = url.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var depth = 1; depth < segments.Length; depth++)
            {
                var parentUrl = "/" + string.Join('/', segments.Take(depth));
                var tree = Paths.UrlToTreePath(parentUrl);
                var item = await s.Items.GetByPathAsync(site.Id, tree, ct);
                if (item is { ArchivedAt: null })
                {
                    if (item.Kind is ItemKind.Page or ItemKind.Folder) continue;
                    Fail(entry, $"{parentUrl} is a {item.Kind.ToString().ToLowerInvariant()}, not a page");
                    return false;
                }
                if (item is not null) { Fail(entry, $"{parentUrl} belongs to an archived page, which still holds the address"); return false; }
                if (_pageAt.ContainsKey(parentUrl)) { Fail(entry, $"the page above it ({parentUrl}) couldn't be created"); return false; }
                if (_parentSchema is null)
                {
                    Fail(entry, $"the page above it ({parentUrl}) isn't on the site or in the package: add it to the package, or set defaults.parent_schema in import.json");
                    return false;
                }
                var title = Humanize(segments[depth - 1]);
                var parentEntry = new ImportEntry { Kind = "parent", Schema = _parentSchema.Schema.Key, Title = title, Url = parentUrl, Path = tree };
                parentEntry.Notes.Add($"added as a {_parentSchema.Schema.Key} (defaults.parent_schema) so the pages under it have a parent; it lists them");
                report.Entries.Add(parentEntry);
                var fields = new JsonObject();
                var zone = _parentSchema.Doc.Zones.Values.FirstOrDefault(z => z.Allow.Count == 0 || z.Allow.Contains("PostList"));
                if (zone is not null)
                    fields["zones"] = new JsonObject
                    {
                        [zone.Name] = new JsonArray(new JsonObject
                        {
                            ["id"] = "b1", ["type"] = "PostList", ["inline"] = new JsonObject { ["source"] = "children", ["order"] = "order_asc", ["limit"] = 50 },
                        }),
                    };
                if (await CreatePageAsync(parentUrl, title, null, _parentSchema, fields, null, null, site.DefaultLocale, parentEntry, ct) is null)
                {
                    Fail(entry, $"the page above it ({parentUrl}) couldn't be added");
                    return false;
                }
            }
            return true;
        }

        private async Task<(Item, ItemVersion)?> CreatePageAsync(string url, string title, string? description, LoadedSchema schema, JsonObject fields,
            JsonObject? seo, string? brief, string locale, ImportEntry entry, CancellationToken ct)
        {
            var tree = Paths.UrlToTreePath(url);
            var parent = await s.Items.GetByPathAsync(site.Id, Paths.Parent(tree), ct);
            if (parent is null || parent.ArchivedAt is not null || parent.Kind is not (ItemKind.Folder or ItemKind.Page))
            {
                Fail(entry, $"the page above it ({Paths.TreePathToUrl(Paths.Parent(tree)) ?? Paths.Parent(tree)}) doesn't exist");
                return null;
            }
            if (!await UrlRules.IsFreeAsync(s, site, url, ct)) { Fail(entry, $"{url} is already taken on the site (a redirect or another route uses it)"); return null; }
            var now = ctx.Clock.UtcNow;
            var item = new Item
            {
                SiteId = site.Id, Kind = ItemKind.Page, SchemaId = schema.Schema.Id, ParentId = parent.Id, Slug = Paths.LastSegment(tree),
                Path = tree, Name = title.Trim(), CreatedBy = caller.UserId, CreatedAt = now,
            };
            if (schema.Doc.Zones.Count > 0 && fields["zones"] is null) fields["zones"] = new JsonObject();
            fields = Parsed(fields);
            var errors = await _writer.ValidateAsync(item, schema, fields, ct);
            if (errors.Count > 0) { Fail(entry, errors.Take(12).Select(e => e.ToString()).ToArray()); return null; }

            await s.Items.AddAsync(item, ct);
            var version = new ItemVersion
            {
                ItemId = item.Id, SiteId = site.Id, VersionNo = 1, Locale = locale, CreatedBy = caller.UserId, Brief = brief ?? "{}",
            };
            var meta = new PageMeta { Url = url, Title = title.Trim(), Description = description?.Trim(), Seo = seo };
            var diff = await _writer.SaveAsync(item, version, fields, meta, isNew: true, schema, ct);
            await s.Routes.UpsertAsync(new Route { SiteId = site.Id, Locale = locale, Path = url, ItemId = item.Id, Kind = RouteKind.Canonical, StatusCode = 200 }, ct);
            await Audit.WriteAsync(s, ctx, caller, "import", $"Imported draft page {url} \"{item.Name}\" ({schema.Schema.Key}), batch {batchId}.",
                site.Id, item.Id, version.Id, diff, ct: ct);
            Created(entry, item, version);
            return (item, version);
        }

        private async Task<(Item, ItemVersion)?> CreateDataAsync(LoadedSchema schema, string name, string slug, JsonObject fields,
            ImportEntry entry, string locale, CancellationToken ct)
        {
            if (!Paths.IsValidSlug(slug)) slug = Paths.Slugify(slug);
            var folderPath = $"{Paths.DataRoot}/{Paths.Slugify(schema.Schema.Key)}";
            var path = $"{folderPath}/{slug}";
            for (var n = 2; await s.Items.GetByPathAsync(site.Id, path, ct) is not null && n < 100; n++) path = $"{folderPath}/{slug}-{n}";
            entry.Path = path;
            fields = Parsed(fields);
            var item = new Item
            {
                SiteId = site.Id, Kind = schema.Schema.Kind == SchemaKind.Media ? ItemKind.Media : ItemKind.Content, SchemaId = schema.Schema.Id,
                Slug = Paths.LastSegment(path), Path = path, Name = name.Trim(), CreatedBy = caller.UserId, CreatedAt = ctx.Clock.UtcNow,
            };
            var errors = await _writer.ValidateAsync(item, schema, fields, ct);
            if (errors.Count > 0) { Fail(entry, errors.Take(12).Select(e => e.ToString()).ToArray()); return null; }

            var folder = await s.Items.GetByPathAsync(site.Id, folderPath, ct);
            if (folder is null)
            {
                var dataRoot = await s.Items.GetByPathAsync(site.Id, Paths.DataRoot, ct)
                    ?? throw CmsException.Invalid($"Site {site.Key} has no /data root.", "Ask an Admin to repair the site.");
                folder = new Item
                {
                    SiteId = site.Id, Kind = ItemKind.Folder, ParentId = dataRoot.Id, Slug = Paths.Slugify(schema.Schema.Key), Path = folderPath,
                    Name = schema.Schema.Name, CreatedBy = caller.UserId, CreatedAt = ctx.Clock.UtcNow,
                };
                await s.Items.AddAsync(folder, ct);
            }
            item.ParentId = folder.Id;
            await s.Items.AddAsync(item, ct);
            var version = new ItemVersion { ItemId = item.Id, SiteId = site.Id, VersionNo = 1, Locale = locale, CreatedBy = caller.UserId };
            var diff = await _writer.SaveAsync(item, version, fields, null, isNew: true, schema, ct);
            await Audit.WriteAsync(s, ctx, caller, "import", $"Imported draft {schema.Schema.Key} \"{item.Name}\" at {path}, batch {batchId}.",
                site.Id, item.Id, version.Id, diff, ct: ct);
            Created(entry, item, version);
            return (item, version);
        }

        // ---- redirects

        private async Task RedirectsAsync(CancellationToken ct)
        {
            if (package.Redirects.Count == 0) return;
            var settings = Json.ParseObject(site.Settings);
            var merged = settings["redirects"]?.DeepClone() as JsonObject ?? new JsonObject();
            var existing = SiteRedirects.Parse(merged).Entries.ToDictionary(e => e.From, StringComparer.Ordinal);
            var added = 0;
            foreach (var (from, to, status) in package.Redirects)
            {
                var key = Paths.NormalizeUrl(from);
                if (_pageAt.ContainsKey(key)) { report.Problems.Add($"Redirect from {from}: a page in the package has that address."); continue; }
                if (existing.TryGetValue(key, out var have))
                {
                    if (have.To != to || have.Status != status) report.Notes.Add($"The site already redirects {from} to {have.To}; that was kept, not {to}.");
                    continue;
                }
                merged[from] = status == 301 ? JsonValue.Create(to) : new JsonObject { ["to"] = to, ["status"] = status };
                added++;
            }
            var (_, problems) = SiteRedirects.Parse(merged);
            if (problems.Count > 0) { report.Problems.AddRange(problems.Select(p => $"Redirects: {p}")); return; }
            if (added == 0) return;
            if (!caller.Has(site.Id, Permission.ManageSites))
            {
                report.Notes.Add($"{added} redirect{(added > 1 ? "s" : "")} from import.json weren't added: the site's redirect list needs a site Admin. " +
                                 "An Admin can import the package again (everything else is kept) or add them with manage_site.");
                return;
            }
            if (dryRun) { report.Notes.Add($"{added} redirect{(added > 1 ? "s" : "")} would be added to the site's list; they go live with the next publish."); return; }
            try { ctx.RequireStepUp(caller, "add redirects to the site"); }
            catch (CmsException e)
            {
                report.Notes.Add($"{added} redirect{(added > 1 ? "s" : "")} weren't added: {e.Message} Then import the package again; everything else is kept.");
                return;
            }
            settings["redirects"] = merged;
            site.Settings = settings.ToJsonString();
            await s.Sites.UpdateAsync(site, ct);
            report.Notes.Add($"{added} redirect{(added > 1 ? "s" : "")} added to the site's list; they go live with the next publish.");
        }

        // ---- report

        private void Created(ImportEntry entry, Item item, ItemVersion version)
        {
            entry.ItemId = item.Id;
            entry.Path = item.Path;
            entry.Outcome = Done;
            _created.Add((entry, version));
            _order.Add(entry);
        }

        private static void Fail(ImportEntry entry, params string[] why)
        {
            entry.Outcome = "failed";
            foreach (var w in why) if (!entry.Notes.Contains(w)) entry.Notes.Add(w);
        }

        private static string? Str(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;

        /// <summary>The validator reads values as a client would send them, so built objects go through JSON text once.</summary>
        private static JsonObject Parsed(JsonObject fields) => JsonNode.Parse(fields.ToJsonString())!.AsObject();

        private static string Humanize(string slug)
        {
            var words = slug.Replace('-', ' ').Trim();
            return words.Length == 0 ? slug : char.ToUpper(words[0], CultureInfo.InvariantCulture) + words[1..];
        }
    }

    [GeneratedRegex(@"^(og:[a-z_:]+|structured_data)$")] private static partial Regex SeoKey();
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}$")] private static partial Regex BlockId();
}
