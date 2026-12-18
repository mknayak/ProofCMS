using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Repository;
using ProofCMS.Schema;

namespace ProofCMS.Publishing;

/// <summary>
/// Resolves { "ref": "itm_..." } objects into embedded data. Live mode follows item.live_version_id
/// (floating by default, pinned_version freezes a version); preview mode follows the latest version,
/// so authors see drafts of shared items in context.
/// </summary>
public sealed class ReferenceResolver(IStoreSession session, bool preview, int maxDepth = 3)
{
    private readonly Dictionary<string, Item?> _items = new();
    private readonly Dictionary<string, ItemVersion?> _versions = new();
    private readonly Dictionary<string, string> _schemaKeys = new();

    /// <summary>Item ids touched while resolving the current page (its dependency set).</summary>
    public HashSet<string> Dependencies { get; } = new();
    /// <summary>Widely-shared items: block references to these become includes instead of embedded copies.</summary>
    public IReadOnlySet<string> WidelyShared { get; set; } = new HashSet<string>();
    /// <summary>Widely-shared items the current page includes (not dependencies: editing them doesn't rebuild the page).</summary>
    public HashSet<string> Includes { get; } = new();
    public List<string> Warnings { get; } = new();
    /// <summary>List keys (<see cref="PostLists"/>) the current page's list blocks depend on.</summary>
    public HashSet<string> ListKeys { get; } = new(StringComparer.Ordinal);

    private IReadOnlyList<(Item Item, ItemVersion Version)>? _livePages;

    /// <summary>The site's published pages with their live versions (loaded once). Lists show these only, in preview too.</summary>
    public async Task<IReadOnlyList<(Item Item, ItemVersion Version)>> LivePagesAsync(string siteId, CancellationToken ct)
    {
        if (_livePages is not null) return _livePages;
        var versions = await session.Versions.ListLiveAsync(siteId, ItemKind.Page, ct);
        var items = (await session.Items.GetManyAsync(versions.Select(v => v.ItemId).Distinct(), ct)).ToDictionary(i => i.Id);
        _livePages = versions
            .Where(v => items.TryGetValue(v.ItemId, out var i) && i.LiveVersionId == v.Id && i.ArchivedAt is null && i.Kind == ItemKind.Page)
            .Select(v => (items[v.ItemId], v)).ToList();
        return _livePages;
    }

    private readonly Dictionary<string, UsedSchema?> _schemaVersions = new();
    private readonly Dictionary<string, UsedSchema?> _components = new();

    /// <summary>A schema version published content follows.</summary>
    public sealed record UsedSchema(string Key, int Version, string Kind, JsonObject Json)
    {
        public string Ref => $"{Key}@{Version}";
    }

    /// <summary>Every schema version the content built so far follows, by "Key@version".</summary>
    public Dictionary<string, UsedSchema> UsedSchemas { get; } = new(StringComparer.Ordinal);

    /// <summary>The schema version an item version was saved against.</summary>
    public async Task<UsedSchema?> SchemaOfVersionAsync(string? schemaVersionId, CancellationToken ct)
    {
        if (schemaVersionId is null) return null;
        if (!_schemaVersions.TryGetValue(schemaVersionId, out var used))
        {
            var v = await session.Schemas.GetVersionAsync(schemaVersionId, ct);
            var sc = v is null ? null : await session.Schemas.GetAsync(v.SchemaId, ct);
            _schemaVersions[schemaVersionId] = used = v is null || sc is null ? null
                : new UsedSchema(sc.Key, v.VersionNo, sc.Kind.ToString().ToLowerInvariant(), Json.ParseObject(v.Json));
        }
        if (used is not null) UsedSchemas[used.Ref] = used;
        return used;
    }

    /// <summary>A component's current promoted schema on the site (what inline blocks are validated against).</summary>
    public async Task<UsedSchema?> ComponentAsync(string siteId, string key, CancellationToken ct)
    {
        if (!_components.TryGetValue(key, out var used))
        {
            var sc = await session.Schemas.GetByKeyAsync(siteId, key, ct);
            var v = sc?.CurrentVersionId is null ? null : await session.Schemas.GetVersionAsync(sc.CurrentVersionId, ct);
            _components[key] = used = v is null ? null : new UsedSchema(sc!.Key, v.VersionNo, sc.Kind.ToString().ToLowerInvariant(), Json.ParseObject(v.Json));
        }
        if (used is not null) UsedSchemas[used.Ref] = used;
        return used;
    }

    public void ResetPage()
    {
        Dependencies.Clear();
        Includes.Clear();
        Warnings.Clear();
        ListKeys.Clear();
    }

    public async Task<Item?> ItemAsync(string id, CancellationToken ct)
    {
        if (!_items.TryGetValue(id, out var item)) _items[id] = item = await session.Items.GetAsync(id, ct);
        return item;
    }

    public async Task<ItemVersion?> VersionAsync(string id, CancellationToken ct)
    {
        if (!_versions.TryGetValue(id, out var v)) _versions[id] = v = await session.Versions.GetAsync(id, ct);
        return v;
    }

    public async Task<string> SchemaKeyAsync(string? schemaId, CancellationToken ct)
    {
        if (schemaId is null) return "";
        if (!_schemaKeys.TryGetValue(schemaId, out var key))
            _schemaKeys[schemaId] = key = (await session.Schemas.GetAsync(schemaId, ct))?.Key ?? "";
        return key;
    }

    /// <summary>Preloads items and versions in two queries, so large rebuilds avoid N+1 lookups.</summary>
    public async Task WarmAsync(IEnumerable<string> itemIds, CancellationToken ct)
    {
        var missing = itemIds.Where(i => !_items.ContainsKey(i)).Distinct().ToList();
        if (missing.Count == 0) return;
        foreach (var it in await session.Items.GetManyAsync(missing, ct)) _items[it.Id] = it;
        var vids = missing.Select(i => _items.GetValueOrDefault(i)).Where(i => i is not null)
            .Select(i => preview ? i!.LatestVersionId : i!.LiveVersionId).Where(v => v is not null && !_versions.ContainsKey(v)).Cast<string>().ToList();
        foreach (var v in await session.Versions.GetManyAsync(vids, ct)) _versions[v.Id] = v;
    }

    public async Task<JsonObject> ResolveObjectAsync(JsonObject source, int depth, HashSet<string> stack, CancellationToken ct, string? skip = null)
    {
        var result = new JsonObject();
        foreach (var (k, v) in source)
        {
            if (k == skip) continue;
            result[k] = await ResolveNodeAsync(v, depth, stack, ct);
        }
        return result;
    }

    private async Task<JsonNode?> ResolveNodeAsync(JsonNode? node, int depth, HashSet<string> stack, CancellationToken ct)
    {
        switch (node)
        {
            case JsonObject o when o["ref"] is JsonValue rv && rv.GetValueKind() == JsonValueKind.String:
                var resolved = await ResolveRefAsync(rv.GetValue<string>(), o["pinned_version"]?.ToString(), depth, stack, ct);
                // Local overrides on the reference (e.g. alt text for this use) win over the item's own fields.
                foreach (var (k, v) in o)
                    if (k is not ("ref" or "pinned_version")) resolved[k] = v?.DeepClone();
                return resolved;
            case JsonObject o:
                return await ResolveObjectAsync(o, depth, stack, ct);
            case JsonArray a:
                var arr = new JsonArray();
                foreach (var el in a) arr.Add(await ResolveNodeAsync(el, depth, stack, ct));
                return arr;
            default:
                return node?.DeepClone();
        }
    }

    /// <summary>Resolves one reference to an object: pages become links, everything else embeds its fields.</summary>
    public async Task<JsonObject> ResolveRefAsync(string itemId, string? pinnedVersionId, int depth, HashSet<string> stack, CancellationToken ct)
    {
        var item = await ItemAsync(itemId, ct);
        var versionId = pinnedVersionId ?? (item is null ? null : preview ? item.LatestVersionId : item.LiveVersionId);
        if (item is null || item.ArchivedAt is not null || versionId is null)
        {
            Warnings.Add($"Reference to {itemId} could not be resolved (not published).");
            return new JsonObject { ["id"] = itemId, ["missing"] = true };
        }
        Dependencies.Add(itemId);
        var version = await VersionAsync(versionId, ct);
        if (version is null) return new JsonObject { ["id"] = itemId, ["missing"] = true };

        if (item.Kind == ItemKind.Page)
        {
            var meta = PageMeta.Parse(version.Meta);
            return new JsonObject { ["id"] = itemId, ["url"] = Paths.TreePathToUrl(item.Path), ["title"] = meta.Title ?? item.Name };
        }

        var result = new JsonObject { ["id"] = itemId, ["type"] = await SchemaKeyAsync(item.SchemaId, ct) };
        if (depth >= maxDepth || stack.Contains(itemId))
        {
            result["truncated"] = true;
            return result;
        }
        stack.Add(itemId);
        var data = await ResolveObjectAsync(Json.ParseObject(version.Fields), depth + 1, stack, ct);
        stack.Remove(itemId);
        foreach (var (k, v) in data) result[k] = v?.DeepClone();
        return result;
    }
}

/// <summary>Builds channel-neutral published JSON for pages and shared items.</summary>
public static class PageBuilder
{
    public static async Task<PublishedPage> BuildPageAsync(
        Site site, Item item, ItemVersion version, ReferenceResolver resolver, CancellationToken ct)
    {
        var fields = Json.ParseObject(version.Fields);
        var meta = PageMeta.Parse(version.Meta);
        var stack = new HashSet<string> { item.Id };

        var zones = new Dictionary<string, List<PublishedBlock>>();
        if (fields["zones"] is JsonObject zoneObj)
            foreach (var (zone, node) in zoneObj)
            {
                var list = new List<PublishedBlock>();
                if (node is JsonArray blocks)
                    foreach (var b in blocks.OfType<JsonObject>())
                    {
                        var id = b["id"]?.ToString() ?? "";
                        var type = b["type"]?.ToString() ?? "";
                        var variant = b["variant"]?.ToString();
                        var component = await resolver.ComponentAsync(site.Id, type, ct);
                        if (b["inline"] is JsonObject inline)
                        {
                            var data = await resolver.ResolveObjectAsync(inline, 1, stack, ct);
                            var shapedData = component is null ? data : ComponentShaper.Shape(data, component.Json);
                            // A list block's items come from the query at publish, never from what was saved.
                            if (PostLists.IsList(component?.Json))
                                shapedData["items"] = await PostLists.ItemsAsync(site, item, shapedData, resolver, resolver.ListKeys, ct);
                            list.Add(new PublishedBlock
                            {
                                Id = id, Type = type, Source = "inline", Variant = variant, Schema = component?.Ref,
                                Data = shapedData,
                            });
                        }
                        else if (b["ref"]?.ToString() is string includeId && b["pinned_version"] is null && resolver.WidelyShared.Contains(includeId))
                        {
                            var shared = await resolver.ItemAsync(includeId, ct);
                            if (shared is null || shared.ArchivedAt is not null || shared.LiveVersionId is null) continue;
                            resolver.Includes.Add(includeId);
                            list.Add(new PublishedBlock { Id = id, Type = type, Source = "shared", ItemId = includeId, Include = includeId, Variant = variant, Schema = component?.Ref });
                        }
                        else if (b["ref"]?.ToString() is string refId)
                        {
                            var resolved = await resolver.ResolveRefAsync(refId, b["pinned_version"]?.ToString(), 1, stack, ct);
                            if (resolved["missing"] is not null) continue; // never ship a block that points at nothing
                            resolved.Remove("id");
                            resolved.Remove("type");
                            // A shared item follows the schema version it was saved against.
                            var sharedSchema = await SharedSchemaAsync(resolver, refId, b["pinned_version"]?.ToString(), ct) ?? component;
                            if (sharedSchema is not null) resolved = ComponentShaper.Shape(resolved, sharedSchema.Json);
                            list.Add(new PublishedBlock { Id = id, Type = type, Source = "shared", ItemId = refId, Data = resolved, Variant = variant, Schema = sharedSchema?.Ref });
                        }
                    }
                zones[zone] = list;
            }

        var pageSchema = await resolver.SchemaOfVersionAsync(version.SchemaVersionId, ct);
        var pageFields = await resolver.ResolveObjectAsync(fields, 1, stack, ct, skip: "zones");
        var schemaKey = await resolver.SchemaKeyAsync(item.SchemaId, ct);
        var sequence = await PostLists.SequenceAsync(site, item, version, schemaKey, pageSchema?.Json, resolver, ct);
        return new PublishedPage
        {
            Site = site.Key,
            Url = Paths.TreePathToUrl(item.Path) ?? "/",
            Locale = version.Locale,
            ItemId = item.Id,
            VersionId = version.Id,
            Schema = schemaKey,
            SchemaVersion = pageSchema?.Version,
            Meta = new PublishedMeta { Title = meta.Title ?? item.Name, Description = meta.Description, Seo = meta.Seo?.DeepClone() as JsonObject },
            Fields = pageSchema is null ? pageFields : ComponentShaper.Shape(pageFields, pageSchema.Json),
            Zones = zones,
            Sequence = sequence,
        };
    }

    private static async Task<ReferenceResolver.UsedSchema?> SharedSchemaAsync(ReferenceResolver resolver, string itemId, string? pinnedVersionId, CancellationToken ct)
    {
        var shared = await resolver.ItemAsync(itemId, ct);
        var vid = pinnedVersionId ?? shared?.LiveVersionId;
        var v = vid is null ? null : await resolver.VersionAsync(vid, ct);
        return await resolver.SchemaOfVersionAsync(v?.SchemaVersionId, ct);
    }

    public static async Task<PublishedItem> BuildItemAsync(Site site, Item item, ItemVersion version, ReferenceResolver resolver, CancellationToken ct)
    {
        var schema = await resolver.SchemaOfVersionAsync(version.SchemaVersionId, ct);
        var data = await resolver.ResolveObjectAsync(Json.ParseObject(version.Fields), 1, [item.Id], ct);
        return new()
        {
            Site = site.Key,
            ItemId = item.Id,
            VersionId = version.Id,
            Locale = version.Locale,
            Schema = await resolver.SchemaKeyAsync(item.SchemaId, ct),
            SchemaVersion = schema?.Version,
            Data = schema is null ? data : ComponentShaper.Shape(data, schema.Json),
        };
    }

    /// <summary>The published copy of a schema version: internal keys (x-own, x-search) left out.</summary>
    public static PublishedSchema PublishSchema(Site site, ReferenceResolver.UsedSchema used)
    {
        var json = used.Json.DeepClone().AsObject();
        Strip(json);
        return new PublishedSchema { Site = site.Key, Key = used.Key, Version = used.Version, Kind = used.Kind, Schema = json };

        static void Strip(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    o.Remove("x-own");
                    o.Remove("x-search");
                    foreach (var (_, v) in o) Strip(v);
                    break;
                case JsonArray a:
                    foreach (var e in a) Strip(e);
                    break;
            }
        }
    }

    /// <summary>Serialises with stable key order so identical content always hashes the same.</summary>
    public static (byte[] Bytes, string Hash) Serialize<T>(T value)
    {
        var node = JsonSerializer.SerializeToNode(value, Json.Options);
        var canonical = Json.Canonical(node);
        return (System.Text.Encoding.UTF8.GetBytes(canonical), Json.Hash(canonical));
    }
}
