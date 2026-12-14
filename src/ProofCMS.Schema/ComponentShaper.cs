using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProofCMS.Schema;

/// <summary>
/// Shapes resolved content for delivery, using the schema it was validated against:
/// every nested component instance names itself in <c>_component</c>, link components (<c>"x-link": true</c>) get a ready-made
/// <c>href</c>, and fields whose <c>x-when</c> condition doesn't hold are left out. Run after references are resolved.
/// </summary>
public static class ComponentShaper
{
    public static JsonObject Shape(JsonObject data, JsonObject schema, string? skip = null)
    {
        var props = schema["properties"] as JsonObject;
        var result = new JsonObject();
        foreach (var (name, value) in data)
        {
            if (name == skip) { result[name] = value?.DeepClone(); continue; }
            if (props?[name] is not JsonObject ps)
            {
                result[name] = value?.DeepClone();
                continue;
            }
            if (!Components.IsActive(ps, data)) continue;
            result[name] = ShapeNode(value, ps);
        }
        if (schema["x-link"] is JsonValue xl && xl.GetValueKind() == JsonValueKind.True && result["href"] is null && LinkHref(result) is string href)
            result["href"] = href;
        return result;
    }

    private static JsonNode? ShapeNode(JsonNode? value, JsonObject s)
    {
        switch (value)
        {
            case JsonObject o when s[Components.Choices] is JsonObject choices:
                var name = o[Components.TypeProperty]?.ToString();
                if (name is null || choices[name] is not JsonObject chosen) return o.DeepClone();
                var shapedChoice = Shape(o, chosen, Components.TypeProperty);
                return shapedChoice;
            case JsonObject o when Components.KeysOf(s) is [var key]:
                var shaped = Shape(o, s, Components.TypeProperty);
                var named = new JsonObject { [Components.TypeProperty] = key };
                foreach (var (k, v) in shaped) if (k != Components.TypeProperty) named[k] = v?.DeepClone();
                return named;
            case JsonObject o when s["properties"] is JsonObject:
                return Shape(o, s);
            case JsonArray a when s["items"] is JsonObject items:
                return new JsonArray(a.Select(e => ShapeNode(e, items)).ToArray());
            default:
                return value?.DeepClone();
        }
    }

    /// <summary>
    /// Where a resolved link points: an internal page's URL (with #anchor), an external URL, mailto: for email, or an uploaded file.
    /// Null when the link is incomplete.
    /// </summary>
    public static string? LinkHref(JsonObject link)
    {
        static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
        var kind = Str(link["kind"]);
        switch (kind)
        {
            case "page":
                var url = Str(link["page"]?["url"]);
                if (url is null) return null;
                return Str(link["anchor"]) is { Length: > 0 } anchor ? $"{url}#{anchor}" : url;
            case "email":
                return Str(link["email"]) is { Length: > 0 } email ? "mailto:" + email : null;
            case "media":
                return Str(link["media"]?["url"]);
            default:
                return Str(link["url"]);
        }
    }
}
