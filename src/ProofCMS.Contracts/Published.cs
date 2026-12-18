using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProofCMS.Contracts;

// Published, channel-neutral JSON. Shipped as a NuGet package so channels can deserialise it.
// Everything in here is stable contract: add fields, never rename or remove.

/// <summary>A published page: {site}/objects/{hash}.</summary>
public sealed record PublishedPage
{
    [JsonPropertyName("contract")] public string Contract { get; init; } = "proofcms.page/1";
    [JsonPropertyName("site")] public required string Site { get; init; }
    [JsonPropertyName("url")] public required string Url { get; init; }
    [JsonPropertyName("locale")] public required string Locale { get; init; }
    [JsonPropertyName("item_id")] public required string ItemId { get; init; }
    [JsonPropertyName("version_id")] public required string VersionId { get; init; }
    [JsonPropertyName("schema")] public required string Schema { get; init; }
    /// <summary>The page schema's version this content was published with: read {site}/schemas/{schema}@{schema_version}.json.</summary>
    [JsonPropertyName("schema_version"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? SchemaVersion { get; init; }
    [JsonPropertyName("meta")] public required PublishedMeta Meta { get; init; }
    /// <summary>Non-zone page fields with references resolved.</summary>
    [JsonPropertyName("fields")] public JsonObject Fields { get; init; } = new();
    [JsonPropertyName("zones")] public Dictionary<string, List<PublishedBlock>> Zones { get; init; } = new();
    /// <summary>
    /// Set when the page schema has <c>"x-sequence": "{field}"</c> and the page's field holds a value: where the page stands among the
    /// published pages of its schema that share that value (a series of posts, the lessons of a course), and its neighbours.
    /// </summary>
    [JsonPropertyName("sequence"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PublishedSequence? Sequence { get; init; }
}

/// <summary>A page's place in its sequence: 1-based position, how many pages the sequence has, and the pages either side.</summary>
public sealed record PublishedSequence
{
    [JsonPropertyName("field")] public required string Field { get; init; }
    [JsonPropertyName("position")] public required int Position { get; init; }
    [JsonPropertyName("count")] public required int Count { get; init; }
    [JsonPropertyName("previous"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PublishedPageLink? Previous { get; init; }
    [JsonPropertyName("next"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PublishedPageLink? Next { get; init; }
}

public sealed record PublishedPageLink
{
    [JsonPropertyName("url")] public required string Url { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
}

public sealed record PublishedMeta
{
    [JsonPropertyName("title")] public string? Title { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("seo")] public JsonObject? Seo { get; init; }
}

public sealed record PublishedBlock
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    /// <summary>Component key, e.g. Carousel. Channels pick a renderer by this.</summary>
    [JsonPropertyName("type")] public required string Type { get; init; }
    /// <summary>The component schema version the data follows, e.g. "Hero@3": read {site}/schemas/Hero@3.json.</summary>
    [JsonPropertyName("schema"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Schema { get; init; }
    /// <summary>"inline" or "shared".</summary>
    [JsonPropertyName("source")] public required string Source { get; init; }
    /// <summary>For shared blocks: the item that holds the data.</summary>
    [JsonPropertyName("item_id")] public string? ItemId { get; init; }
    /// <summary>
    /// Set for widely-shared items (used by many pages): the data is not embedded; read the item object
    /// through manifest.items[include] instead. Lets one edit update hundreds of pages without rebuilding them.
    /// </summary>
    [JsonPropertyName("include")] public string? Include { get; init; }
    /// <summary>The look the author picked from the component's x-variants (null = default). Channels map it to their own styling.</summary>
    [JsonPropertyName("variant"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Variant { get; init; }
    [JsonPropertyName("data")] public JsonObject Data { get; init; } = new();
}

/// <summary>A published shared item: {site}/objects/{hash}, also addressable by item id.</summary>
public sealed record PublishedItem
{
    [JsonPropertyName("contract")] public string Contract { get; init; } = "proofcms.item/1";
    [JsonPropertyName("site")] public required string Site { get; init; }
    [JsonPropertyName("item_id")] public required string ItemId { get; init; }
    [JsonPropertyName("version_id")] public required string VersionId { get; init; }
    [JsonPropertyName("schema")] public required string Schema { get; init; }
    [JsonPropertyName("schema_version"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? SchemaVersion { get; init; }
    [JsonPropertyName("locale")] public required string Locale { get; init; }
    [JsonPropertyName("data")] public JsonObject Data { get; init; } = new();
}

/// <summary>
/// {site}/schemas/{key}@{version}.json: the schema a piece of published content follows. Immutable, so it can be cached forever.
/// Nested components are inlined (with "x-component": { key, version }); labels and help text are in x-ui and description.
/// </summary>
public sealed record PublishedSchema
{
    [JsonPropertyName("contract")] public string Contract { get; init; } = "proofcms.schema/1";
    [JsonPropertyName("site")] public required string Site { get; init; }
    [JsonPropertyName("key")] public required string Key { get; init; }
    [JsonPropertyName("version")] public required int Version { get; init; }
    /// <summary>page, content, component or media.</summary>
    [JsonPropertyName("kind")] public required string Kind { get; init; }
    [JsonPropertyName("schema")] public JsonObject Schema { get; init; } = new();
}

/// <summary>{site}/manifests/{snapshot}: URL and item id to content hash, per locale.</summary>
public sealed record Manifest
{
    [JsonPropertyName("contract")] public string Contract { get; init; } = "proofcms.manifest/1";
    [JsonPropertyName("site")] public required string Site { get; init; }
    [JsonPropertyName("snapshot")] public required string Snapshot { get; init; }
    [JsonPropertyName("created_at")] public DateTimeOffset CreatedAt { get; init; }
    /// <summary>locale → url → entry.</summary>
    [JsonPropertyName("routes")] public Dictionary<string, Dictionary<string, ManifestEntry>> Routes { get; init; } = new();
    /// <summary>item id → object hash, for shared items.</summary>
    [JsonPropertyName("items")] public Dictionary<string, string> Items { get; init; } = new();
    [JsonPropertyName("redirects")] public List<Redirect> Redirects { get; init; } = new();
    /// <summary>Schema key → versions published content follows; each is at {site}/schemas/{key}@{version}.json.</summary>
    [JsonPropertyName("schemas")] public Dictionary<string, int[]> Schemas { get; init; } = new();
    /// <summary>Which item ids each page embeds; lets the compiler rebuild only affected pages.</summary>
    [JsonPropertyName("deps")] public Dictionary<string, string[]> Dependencies { get; init; } = new();
    /// <summary>Pages holding list blocks → what their lists show ("schema:Key", "children:/web/path"); publishing a matching page rebuilds them.</summary>
    [JsonPropertyName("lists")] public Dictionary<string, string[]> Lists { get; init; } = new();
}

public sealed record ManifestEntry(
    [property: JsonPropertyName("hash")] string Hash,
    [property: JsonPropertyName("item_id")] string ItemId,
    [property: JsonPropertyName("version_id")] string VersionId,
    [property: JsonPropertyName("title")] string? Title);

public sealed record Redirect(
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("status")] int Status);

/// <summary>{site}/live: pointer to the live manifest.</summary>
public sealed record LivePointer(
    [property: JsonPropertyName("snapshot")] string Snapshot,
    [property: JsonPropertyName("manifest")] string ManifestKey,
    [property: JsonPropertyName("switched_at")] DateTimeOffset SwitchedAt);
