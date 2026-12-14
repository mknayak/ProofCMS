using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProofCMS.Contracts;

/// <summary>One field of published content, described by its schema.</summary>
/// <param name="Name">Property name in the data.</param>
/// <param name="Type">string, number, integer, boolean, array, object, ref, or a component key such as Link.</param>
/// <param name="Label">x-ui.label, else the name in sentence case.</param>
/// <param name="Value">The value itself; for a nested component or an object, its fields (a list of TypedField).</param>
public sealed record TypedField(string Name, string Type, string Label, object? Value, string? Format = null);

/// <summary>
/// Published data is plain JSON. A generic renderer that wants each field's type and label combines a block's
/// <c>data</c> with its schema ({site}/schemas/{key}@{version}.json) through this helper, so nothing extra is published.
/// </summary>
public static class TypedView
{
    /// <summary>Fields of <paramref name="data"/> in schema order, then any the schema doesn't know.</summary>
    public static IReadOnlyList<TypedField> Describe(JsonObject data, JsonObject schema)
    {
        var props = schema["properties"] as JsonObject ?? new JsonObject();
        var list = new List<TypedField>();
        foreach (var (name, ps) in props)
            if (data.TryGetPropertyValue(name, out var value) && value is not null)
                list.Add(Field(name, ps as JsonObject ?? new JsonObject(), value));
        foreach (var (name, value) in data)
            if (!props.ContainsKey(name) && name != "_component" && value is not null)
                list.Add(new TypedField(name, KindOf(value), Label(name, null), Plain(value)));
        return list;
    }

    private static TypedField Field(string name, JsonObject s, JsonNode value)
    {
        var label = Label(name, s);
        if (s["x-choices"] is JsonObject choices && value is JsonObject co && co["_component"]?.ToString() is string chosen && choices[chosen] is JsonObject cs)
            return new TypedField(name, chosen, label, Describe(co, cs));
        if (ComponentKey(s) is string key && value is JsonObject o)
            return new TypedField(name, key, label, Describe(o, s));
        if (s["x-ref"] is not null)
            return new TypedField(name, "ref", label, Plain(value));
        var type = s["type"]?.ToString() ?? KindOf(value);
        if (type == "array" && value is JsonArray a && s["items"] is JsonObject items)
            return new TypedField(name, "array", label, a.Select((e, i) => e is null ? null : Field(i.ToString(), items, e)).ToList());
        if (type == "object" && value is JsonObject obj && s["properties"] is JsonObject)
            return new TypedField(name, "object", label, Describe(obj, s));
        var format = type == "string" ? s["x-format"]?.ToString() ?? (s["format"]?.ToString() == "uri" ? "link" : s["format"]?.ToString()) : null;
        return new TypedField(name, type, label, Plain(value), format);
    }

    private static string? ComponentKey(JsonObject s) => s["x-component"] switch
    {
        JsonObject o => o["key"]?.ToString(),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => null,
    };

    private static string Label(string name, JsonObject? s)
    {
        if (s?["x-ui"]?["label"]?.ToString() is { Length: > 0 } l) return l;
        var words = name.Replace('_', ' ').Replace('-', ' ').Trim();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private static string KindOf(JsonNode value) => value.GetValueKind() switch
    {
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Array => "array",
        _ => "object",
    };

    // Arms are cast to object: string, double and bool convert to JsonNode implicitly, which would otherwise become the result type.
    private static object? Plain(JsonNode value) => value switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => (object)v.GetValue<string>(),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => (object)v.GetValue<double>(),
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => (object)v.GetValue<bool>(),
        _ => value.DeepClone(),
    };
}
