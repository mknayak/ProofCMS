using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProofCMS.Core;

namespace ProofCMS.Schema;

/// <summary>A promoted component schema version that another schema can nest.</summary>
public sealed record NestableComponent(string Key, int Version, string Kind, JsonObject Json);

/// <summary>
/// Nested components. A property (or an array's <c>items</c>) written as <c>{ "x-component": "Link" }</c> holds an instance
/// of another component; <c>{ "x-component": ["EmailAction", "WebhookAction"] }</c> holds one of several, and its data names
/// the one chosen in <c>_component</c>.
/// <para>
/// When a schema is saved, every such node is resolved against the promoted version of the component it names and stored
/// flattened: <c>{ "x-component": { "key": "Link", "version": 2 }, "type": "object", "properties": … }</c> (several:
/// <c>"x-component": [{ key, version }, …]</c> plus <c>"x-choices": { key: schema }</c>). Validation and publishing never chase
/// references at runtime, and a parent keeps the exact version it was promoted with until it is re-resolved.
/// </para>
/// <para>
/// A component's root may say <c>"x-placement"</c>: <c>zone</c> (the default: placed on pages only), <c>nested</c> (only inside
/// other components, e.g. Link) or <c>both</c>.
/// </para>
/// </summary>
public static class Components
{
    public const string Key = "x-component";
    public const string Choices = "x-choices";
    /// <summary>Property published and stored on a nested instance to name its component (required where several are allowed).</summary>
    public const string TypeProperty = "_component";
    public const string Zone = "zone", Nested = "nested", Both = "both";
    public static readonly string[] Placements = [Zone, Nested, Both];
    /// <summary>Most levels of components inside components.</summary>
    public const int MaxDepth = 4;

    /// <summary>Keys a property node keeps as its own when it is resolved; everything else comes from the nested component.</summary>
    private static readonly HashSet<string> OwnKeys = new(StringComparer.Ordinal) { Key, "description", "title", "x-ui", "x-when" };

    /// <summary>Root keys of a component that describe the component itself, not the shape of its data.</summary>
    private static readonly HashSet<string> RootOnlyKeys = new(StringComparer.Ordinal)
        { "x-placement", "x-variants", "x-zones", "x-own", "x-extends", "x-form", "x-list", "description", "title", "$schema", "$id" };

    public static string PlacementOf(JsonObject root) => root["x-placement"]?.ToString() is string p && Placements.Contains(p) ? p : Zone;
    public static bool CanBePlaced(JsonObject root) => PlacementOf(root) != Nested;
    public static bool CanBeNested(JsonObject root) => PlacementOf(root) != Zone;

    /// <summary>The component keys a node names, resolved or not; empty when it is not a nested component.</summary>
    public static IReadOnlyList<string> KeysOf(JsonObject node) => node[Key] switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => [v.GetValue<string>()],
        JsonObject o when o["key"]?.ToString() is string k => [k],
        JsonArray a => a.Select(e => e switch
        {
            JsonValue sv when sv.GetValueKind() == JsonValueKind.String => sv.GetValue<string>(),
            JsonObject eo => eo["key"]?.ToString(),
            _ => null,
        }).OfType<string>().ToList(),
        _ => [],
    };

    /// <summary>True when the node holds one of several components (its data carries <c>_component</c>).</summary>
    public static bool IsChoice(JsonObject node) => node[Key] is JsonArray;

    /// <summary>Every (key, pinned version) a schema nests, at any depth; version 0 when not yet resolved.</summary>
    public static List<(string Key, int Version)> Pins(JsonNode? root)
    {
        var list = new List<(string, int)>();
        Walk(root, list);
        return list;

        static void Walk(JsonNode? node, List<(string, int)> list)
        {
            switch (node)
            {
                case JsonObject o:
                    switch (o[Key])
                    {
                        case JsonValue v when v.GetValueKind() == JsonValueKind.String: list.Add((v.GetValue<string>(), 0)); break;
                        case JsonObject p when p["key"]?.ToString() is string k: list.Add((k, p["version"]?.GetValue<int>() ?? 0)); break;
                        case JsonArray a:
                            foreach (var e in a)
                                if (e is JsonValue ev && ev.GetValueKind() == JsonValueKind.String) list.Add((ev.GetValue<string>(), 0));
                                else if (e is JsonObject eo && eo["key"]?.ToString() is string ek) list.Add((ek, eo["version"]?.GetValue<int>() ?? 0));
                            break;
                    }
                    foreach (var (k, v) in o)
                        if (k is not "x-own") Walk(v, list);
                    break;
                case JsonArray arr:
                    foreach (var e in arr) Walk(e, list);
                    break;
            }
        }
    }

    /// <summary>
    /// Resolves every nested-component node of <paramref name="root"/> in place, pinning the version <paramref name="lookup"/> returns.
    /// Already-resolved nodes are resolved again (so this also refreshes a parent after its component changed).
    /// Problems (unknown component, cycle, wrong placement) are added to <paramref name="problems"/>.
    /// </summary>
    public static void Resolve(JsonObject root, string selfKey, Func<string, NestableComponent?> lookup, List<string> problems)
    {
        ResolveIn("$", root, selfKey, lookup, problems, isRoot: true);
    }

    private static void ResolveIn(string path, JsonObject node, string selfKey, Func<string, NestableComponent?> lookup, List<string> problems, bool isRoot)
    {
        if (!isRoot && node[Key] is not null)
        {
            ResolveNode(path, node, selfKey, lookup, problems);
            return;
        }
        if (node["properties"] is JsonObject props)
            foreach (var (name, child) in props.ToList())
                if (child is JsonObject co) ResolveIn($"{path}.{name}", co, selfKey, lookup, problems, false);
        if (node["items"] is JsonObject items) ResolveIn($"{path}[]", items, selfKey, lookup, problems, false);
    }

    private static void ResolveNode(string path, JsonObject node, string selfKey, Func<string, NestableComponent?> lookup, List<string> problems)
    {
        var keys = KeysOf(node);
        if (keys.Count == 0) { problems.Add($"{path}.x-component: name a component, e.g. \"Link\", or a list of them."); return; }
        var resolved = new List<NestableComponent>();
        foreach (var key in keys)
        {
            if (key == selfKey) { problems.Add($"{path}: a component can't contain itself ({key})."); continue; }
            var c = lookup(key);
            if (c is null) { problems.Add($"{path}.x-component: there is no promoted component '{key}'. Save and promote it first."); continue; }
            if (c.Kind != "component") { problems.Add($"{path}.x-component: '{key}' is a {c.Kind} schema; only components can be nested."); continue; }
            if (!CanBeNested(c.Json))
            {
                problems.Add($"{path}.x-component: '{key}' is placed on pages only. Set \"x-placement\": \"both\" (or \"nested\") on {key} to use it inside other components.");
                continue;
            }
            if (Pins(c.Json).Any(p => p.Key == selfKey)) { problems.Add($"{path}: {key} already contains {selfKey}, so {selfKey} can't contain {key} (a cycle)."); continue; }
            if (NestingDepth(c.Json) + 1 > MaxDepth) { problems.Add($"{path}: {key} nests components {MaxDepth} deep already; the limit is {MaxDepth} levels."); continue; }
            resolved.Add(c);
        }
        if (resolved.Count != keys.Count) return;

        // Keep the node's own keys (label, help, condition); everything else comes from the component.
        foreach (var k in node.Select(p => p.Key).Where(k => !OwnKeys.Contains(k)).ToList()) node.Remove(k);
        node["type"] = "object";
        if (keys.Count == 1 && node[Key] is not JsonArray)
        {
            var c = resolved[0];
            node[Key] = Pin(c);
            foreach (var (k, v) in Shape(c.Json)) node[k] = v?.DeepClone();
        }
        else
        {
            if (keys.Distinct().Count() != keys.Count) problems.Add($"{path}.x-component: a component is listed twice.");
            node[Key] = new JsonArray(resolved.Select(c => (JsonNode)Pin(c)).ToArray());
            var choices = new JsonObject();
            foreach (var c in resolved) choices[c.Key] = Shape(c.Json);
            node[Choices] = choices;
        }
    }

    private static JsonObject Pin(NestableComponent c) => new() { ["key"] = c.Key, ["version"] = c.Version };

    /// <summary>The data-shape part of a component root (properties, required, conditions, markers).</summary>
    private static JsonObject Shape(JsonObject componentRoot)
    {
        var o = new JsonObject();
        foreach (var (k, v) in componentRoot)
            if (!RootOnlyKeys.Contains(k)) o[k] = v?.DeepClone();
        return o;
    }

    /// <summary>How many levels of nested components a schema holds.</summary>
    public static int NestingDepth(JsonNode? node) => node switch
    {
        JsonObject o => Math.Max(o[Key] is null ? 0 : 1, 0) + o.Where(p => p.Key != "x-own").Select(p => NestingDepth(p.Value)).DefaultIfEmpty(0).Max(),
        JsonArray a => a.Select(NestingDepth).DefaultIfEmpty(0).Max(),
        _ => 0,
    };

    // ---- Conditional fields (x-when, x-required-when)

    /// <summary>True when every entry of a condition (<c>{ "kind": "page" }</c>, a value or a list of values) matches the data.</summary>
    public static bool Matches(JsonObject condition, JsonObject data)
    {
        foreach (var (field, expected) in condition)
        {
            var actual = data[field];
            var ok = expected switch
            {
                JsonArray any => any.Any(e => JsonNode.DeepEquals(e, actual)),
                _ => JsonNode.DeepEquals(expected, actual),
            };
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>True unless the property has an <c>x-when</c> condition that the data doesn't meet.</summary>
    public static bool IsActive(JsonObject propertySchema, JsonObject data) =>
        propertySchema["x-when"] is not JsonObject when || Matches(when, data);

    public static string Describe(JsonObject condition) =>
        string.Join(" and ", condition.Select(c => c.Value is JsonArray a
            ? $"{c.Key} is one of {string.Join(", ", a.Select(v => v?.ToString()))}"
            : $"{c.Key} is {c.Value}"));

    // ---- Lint

    private static readonly HashSet<string> UiKeys = new(StringComparer.Ordinal) { "label", "placeholder", "widget", "group", "order", "help" };

    /// <summary>Structural checks for the component keywords on one schema node.</summary>
    internal static void Lint(string path, JsonObject node, JsonObject? siblings, List<string> problems)
    {
        if (node[Key] is JsonNode xc)
        {
            var ok = xc switch
            {
                JsonValue v => v.GetValueKind() == JsonValueKind.String && IsKey(v.GetValue<string>()),
                JsonObject o => o["key"]?.ToString() is string k && IsKey(k) && o["version"] is JsonValue,
                JsonArray a => a.Count > 0 && a.All(e => e is JsonValue ev ? ev.GetValueKind() == JsonValueKind.String && IsKey(ev.GetValue<string>())
                                                         : e is JsonObject eo && eo["key"]?.ToString() is string ek && IsKey(ek)),
                _ => false,
            };
            if (!ok) problems.Add($"{path}.x-component: must name a component key, e.g. \"Link\", or a non-empty list, e.g. [\"EmailAction\", \"WebhookAction\"].");
        }
        if (node["x-when"] is JsonNode xw)
        {
            if (xw is not JsonObject cond || cond.Count == 0) problems.Add($"{path}.x-when: must be an object of sibling field → value, e.g. {{ \"kind\": \"page\" }}.");
            else if (siblings is not null)
                foreach (var (f, _) in cond)
                    if (!siblings.ContainsKey(f)) problems.Add($"{path}.x-when: '{f}' is not a sibling field.");
        }
        if (node["x-ui"] is JsonNode xu)
        {
            if (xu is not JsonObject ui) problems.Add($"{path}.x-ui: must be an object of editor hints ({string.Join(", ", UiKeys)}).");
            else foreach (var (k, _) in ui)
                    if (!UiKeys.Contains(k)) problems.Add($"{path}.x-ui.{k}: not an editor hint; use {string.Join(", ", UiKeys)}.");
        }
        if (node["x-required-when"] is JsonNode xr)
        {
            var props = node["properties"] as JsonObject;
            if (xr is not JsonObject rw) problems.Add($"{path}.x-required-when: must be an object of field → condition, e.g. {{ \"page\": {{ \"kind\": \"page\" }} }}.");
            else foreach (var (f, c) in rw)
                {
                    if (props is null || !props.ContainsKey(f)) problems.Add($"{path}.x-required-when.{f}: not a declared property.");
                    if (c is not JsonObject co || co.Count == 0) problems.Add($"{path}.x-required-when.{f}: must be a condition object, e.g. {{ \"kind\": \"page\" }}.");
                    else if (props is not null)
                        foreach (var (s, _) in co)
                            if (!props.ContainsKey(s)) problems.Add($"{path}.x-required-when.{f}: '{s}' is not a declared property.");
                }
        }
        if (node[Choices] is JsonNode ch && ch is not JsonObject) problems.Add($"{path}.x-choices: must be an object of component key → schema.");
    }

    internal static void LintRoot(JsonObject root, List<string> problems)
    {
        if (root["x-placement"] is JsonNode p && (p.GetValueKind() != JsonValueKind.String || !Placements.Contains(p.GetValue<string>())))
            problems.Add($"$.x-placement: must be one of {string.Join(", ", Placements)}.");
        if (root["properties"] is JsonObject props && props.ContainsKey(TypeProperty))
            problems.Add($"$.properties.{TypeProperty}: '{TypeProperty}' is reserved for naming nested components; rename the property.");
    }

    private static bool IsKey(string s) => Regex.IsMatch(s, "^[A-Z][A-Za-z0-9]{1,63}$");
}
