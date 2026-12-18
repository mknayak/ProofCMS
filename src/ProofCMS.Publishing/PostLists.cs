using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;

namespace ProofCMS.Publishing;

/// <summary>
/// List blocks: a component whose schema says <c>"x-list": true</c> (the starter package's PostList) shows other pages.
/// Authors set a query; at publish the compiler runs it against published pages only and puts the results in the block's
/// data as <c>items</c>, which the theme draws. Drafts never appear, in preview either.
/// <para>Query fields on the block:</para>
/// <list type="bullet">
/// <item><c>source</c>: <c>latest</c> (every page of the schema), <c>series</c>, <c>tag</c>, <c>category</c> (pages whose
/// <c>series</c>, <c>tags</c> or <c>category</c> field holds <c>match</c>), or <c>children</c> (pages directly under the page
/// at the URL in <c>match</c>, else under the page holding the list).</item>
/// <item><c>schema</c>: which page schema to list (required unless the source is children).</item>
/// <item><c>match</c>: the tag, category or series to match: plain text, an item id, or a page URL when the field refers to a page.</item>
/// <item><c>order</c>: <c>published_desc</c> (the default), <c>order_asc</c> (the page's <c>order</c> field), <c>title_asc</c>.</item>
/// <item><c>limit</c>: 1 to 50, default 10.</item>
/// <item><c>show</c>: which of title, summary, image and date each item carries (default title, summary, date). Every item has its url.</item>
/// </list>
/// An item's date is the page's own <c>date</c> field when it has one, else when its live version was published.
/// Its summary is the page's description, else its <c>summary</c> field; its image is its <c>image</c> field.
/// </summary>
public static class PostLists
{
    public const string Marker = "x-list";
    public static readonly string[] Sources = ["latest", "series", "tag", "category", "children"];
    public static readonly string[] Orders = ["published_desc", "order_asc", "title_asc"];
    public static readonly string[] ShowFields = ["title", "summary", "image", "date"];
    public const int DefaultLimit = 10, MaxLimit = 50;

    /// <summary>True when a component schema declares a list block.</summary>
    public static bool IsList(JsonObject? schema) =>
        schema?[Marker] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>The page field a source matches against.</summary>
    public static string? FieldOf(string source) => source switch
    {
        "series" => "series",
        "tag" => "tags",
        "category" => "category",
        _ => null,
    };

    /// <summary>Manifest key: lists of every page of a schema.</summary>
    public static string SchemaKey(string schemaKey) => "schema:" + schemaKey;
    /// <summary>Manifest key: lists of the pages under a tree path.</summary>
    public static string ChildrenKey(string parentTreePath) => "children:" + parentTreePath;

    /// <summary>The list keys a page touches: its schema and its parent, so lists that could show it are rebuilt with it.</summary>
    public static IEnumerable<string> KeysOfPage(string schemaKey, string treePath)
    {
        if (schemaKey.Length > 0) yield return SchemaKey(schemaKey);
        yield return ChildrenKey(ParentOf(treePath));
    }

    /// <summary>Tree path a page's children hang under: the page's own path, except the home page, whose children are top-level pages.</summary>
    internal static string ChildrenOf(string treePath) => treePath == $"{Paths.WebRoot}/{Paths.HomeSlug}" ? Paths.WebRoot : treePath;

    private static string ParentOf(string treePath) => Paths.Parent(treePath);

    private static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>Runs a list block's query and returns its items. Adds the keys the list depends on to <paramref name="keys"/>.</summary>
    public static async Task<JsonArray> ItemsAsync(Site site, Item holder, JsonObject data, ReferenceResolver resolver, ISet<string> keys, CancellationToken ct)
    {
        var source = Str(data["source"]) is string src && Sources.Contains(src) ? src : "latest";
        var schema = Str(data["schema"]);
        var match = Str(data["match"])?.Trim();
        var order = Str(data["order"]) is string o && Orders.Contains(o) ? o : "published_desc";
        var limit = data["limit"] is JsonValue lv && lv.TryGetValue<double>(out var l) ? (int)Math.Clamp(l, 1, MaxLimit) : DefaultLimit;
        var show = data["show"] is JsonArray sa
            ? sa.Select(Str).OfType<string>().Where(ShowFields.Contains).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(["title", "summary", "date"], StringComparer.Ordinal);

        string? parentTree = null;
        if (source == "children")
        {
            parentTree = ChildrenOf(string.IsNullOrEmpty(match) ? holder.Path : Paths.UrlToTreePath(match));
            keys.Add(ChildrenKey(parentTree));
        }
        else if (string.IsNullOrEmpty(schema))
        {
            resolver.Warnings.Add($"List block on {holder.Path} names no page schema, so it lists nothing.");
            return [];
        }
        if (!string.IsNullOrEmpty(schema)) keys.Add(SchemaKey(schema));
        if (FieldOf(source) is not null && string.IsNullOrEmpty(match))
        {
            resolver.Warnings.Add($"List block on {holder.Path} lists by {source} but has no match, so it lists nothing.");
            return [];
        }

        var candidates = new List<Candidate>();
        foreach (var (item, version) in await resolver.LivePagesAsync(site.Id, ct))
        {
            if (item.Id == holder.Id) continue;
            if (parentTree is not null && Paths.Parent(item.Path) != parentTree) continue;
            if (!string.IsNullOrEmpty(schema) && await resolver.SchemaKeyAsync(item.SchemaId, ct) != schema) continue;
            var fields = Json.ParseObject(version.Fields);
            if (FieldOf(source) is string field && !await MatchesAsync(fields[field], match!, resolver, ct)) continue;
            candidates.Add(new Candidate(item, version, fields, PageMeta.Parse(version.Meta)));
        }

        IEnumerable<Candidate> sorted = order switch
        {
            "title_asc" => candidates.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Item.Path, StringComparer.Ordinal),
            "order_asc" => candidates.OrderBy(c => c.Order).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Item.Path, StringComparer.Ordinal),
            _ => candidates.OrderByDescending(c => c.Date).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Item.Path, StringComparer.Ordinal),
        };

        var items = new JsonArray();
        foreach (var c in sorted.Take(limit))
        {
            var entry = new JsonObject { ["url"] = Paths.TreePathToUrl(c.Item.Path) ?? "/" };
            if (show.Contains("title")) entry["title"] = c.Title;
            if (show.Contains("summary") && c.Summary is string summary) entry["summary"] = summary;
            if (show.Contains("date")) entry["date"] = c.DateText;
            if (show.Contains("image") && c.Fields["image"] is JsonNode image)
            {
                var resolved = await resolver.ResolveObjectAsync(new JsonObject { ["image"] = image.DeepClone() }, 1, [holder.Id], ct);
                if (resolved["image"] is JsonObject img && img["missing"] is null) entry["image"] = img.DeepClone();
            }
            items.Add(entry);
        }
        return items;
    }

    // ---- Sequences: "x-sequence": "series" on a page schema puts pages that share a series in order, with previous and next links.

    public const string SequenceMarker = "x-sequence";

    /// <summary>The field a page schema sequences its pages by, or null.</summary>
    public static string? SequenceField(JsonObject? pageSchema) =>
        pageSchema?[SequenceMarker] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() is { Length: > 0 } f ? f : null;

    /// <summary>The value pages share in a sequence: a referenced item's id, or the text in lower case. Null when unset.</summary>
    public static string? SequenceValue(JsonNode? value) => value switch
    {
        JsonObject o when Str(o["ref"]) is string refId => refId,
        JsonValue v when Str(v) is string s && s.Trim().Length > 0 => s.Trim().ToLowerInvariant(),
        _ => null,
    };

    /// <summary>Manifest key: pages in one sequence (schema, field and shared value).</summary>
    public static string SequenceKey(string schemaKey, string field, string value) => $"seq:{schemaKey}:{field}:{value}";

    /// <summary>The sequence keys of a page's own fields, so the pages either side of it are rebuilt with it.</summary>
    public static IEnumerable<string> SequenceKeysOf(string schemaKey, JsonObject? pageSchema, JsonObject fields)
    {
        if (SequenceField(pageSchema) is string field && SequenceValue(fields[field]) is string value) yield return SequenceKey(schemaKey, field, value);
    }

    /// <summary>
    /// The page's place among the published pages of its schema that share its sequence field's value, ordered by their
    /// <c>order</c> field, then title. The page itself counts even when only its draft is being previewed.
    /// </summary>
    public static async Task<PublishedSequence?> SequenceAsync(Site site, Item page, ItemVersion version, string schemaKey, JsonObject? pageSchema,
        ReferenceResolver resolver, CancellationToken ct)
    {
        if (SequenceField(pageSchema) is not string field) return null;
        var own = Json.ParseObject(version.Fields);
        if (SequenceValue(own[field]) is not string value) return null;
        resolver.ListKeys.Add(SequenceKey(schemaKey, field, value));

        var members = new List<Candidate> { new(page, version, own, PageMeta.Parse(version.Meta)) };
        foreach (var (item, live) in await resolver.LivePagesAsync(site.Id, ct))
        {
            if (item.Id == page.Id || await resolver.SchemaKeyAsync(item.SchemaId, ct) != schemaKey) continue;
            var fields = Json.ParseObject(live.Fields);
            if (SequenceValue(fields[field]) == value) members.Add(new Candidate(item, live, fields, PageMeta.Parse(live.Meta)));
        }
        var ordered = members.OrderBy(c => c.Order).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Item.Path, StringComparer.Ordinal).ToList();
        var at = ordered.FindIndex(c => c.Item.Id == page.Id);
        static PublishedPageLink? Link(Candidate? c) => c is null ? null : new PublishedPageLink { Url = Paths.TreePathToUrl(c.Item.Path) ?? "/", Title = c.Title };
        return new PublishedSequence
        {
            Field = field, Position = at + 1, Count = ordered.Count,
            Previous = Link(at > 0 ? ordered[at - 1] : null),
            Next = Link(at < ordered.Count - 1 ? ordered[at + 1] : null),
        };
    }

    /// <summary>
    /// True when a page field holds the match: equal text (ignoring case), an item id, or a reference to the page at that URL.
    /// Lists (e.g. tags) match when any entry does.
    /// </summary>
    private static async Task<bool> MatchesAsync(JsonNode? value, string match, ReferenceResolver resolver, CancellationToken ct)
    {
        switch (value)
        {
            case JsonArray a:
                foreach (var e in a) if (await MatchesAsync(e, match, resolver, ct)) return true;
                return false;
            case JsonValue v when Str(v) is string s:
                return string.Equals(s.Trim(), match, StringComparison.OrdinalIgnoreCase);
            case JsonObject o when Str(o["ref"]) is string refId:
                if (refId == match) return true;
                if (!match.StartsWith('/')) return false;
                var target = await resolver.ItemAsync(refId, ct);
                return target is not null && Paths.TreePathToUrl(target.Path) == Paths.NormalizeUrl(match);
            default:
                return false;
        }
    }

    private sealed record Candidate(Item Item, ItemVersion Version, JsonObject Fields, PageMeta Meta)
    {
        public string Title => Meta.Title ?? Item.Name;
        public string? Summary => !string.IsNullOrWhiteSpace(Meta.Description) ? Meta.Description : Str(Fields["summary"]);
        public string DateText => Str(Fields["date"]) is string d && TryDate(d, out _) ? d : Version.UpdatedAt.ToString("O", CultureInfo.InvariantCulture);
        public DateTimeOffset Date => TryDate(DateText, out var d) ? d : DateTimeOffset.MinValue;
        public double Order => Fields["order"] is JsonValue v && v.TryGetValue<double>(out var n) ? n : double.MaxValue;

        private static bool TryDate(string s, out DateTimeOffset d) =>
            DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d);
    }
}
