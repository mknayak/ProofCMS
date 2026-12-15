using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fluid.Values;

namespace ProofCMS.Publishing.Themes;

/// <summary>Published JSON as Liquid values. Objects stay wrapped, so filters can still reach the original JSON.</summary>
internal static class TemplateValues
{
    public static FluidValue From(JsonNode? node) => node switch
    {
        null => NilValue.Instance,
        JsonObject o => DictionaryValue.Create(new JsonObjectIndexable(o)),
        JsonArray a => ArrayValue.Create(a.Select(From).ToList()),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => StringValue.Create(v.GetValue<string>()),
            JsonValueKind.True => BooleanValue.True,
            JsonValueKind.False => BooleanValue.False,
            JsonValueKind.Number => v.TryGetValue<decimal>(out var d) ? NumberValue.Create(d)
                : decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? NumberValue.Create(d)
                : StringValue.Create(v.ToJsonString()),
            _ => NilValue.Instance,
        },
        _ => NilValue.Instance,
    };

    /// <summary>The JSON object behind a value, if it came from published data.</summary>
    public static JsonObject? Json(FluidValue value) => value is DictionaryValue d && d.ToObjectValue(null!) is JsonObjectIndexable j ? j.Node : null;

    /// <summary>A string the template prints without escaping: markup that ProofCMS built and already made safe.</summary>
    public static FluidValue Raw(string? html) => html is null ? NilValue.Instance : StringValue.Create(html, false);

    public static FluidValue Text(string? text) => text is null ? NilValue.Instance : StringValue.Create(text);

    public static FluidValue Object(IReadOnlyDictionary<string, FluidValue> values) => DictionaryValue.Create(new MapIndexable(values));

    public static FluidValue List(IEnumerable<FluidValue> values) => ArrayValue.Create(values.ToList());
}

internal sealed class JsonObjectIndexable(JsonObject node) : IFluidIndexable
{
    public JsonObject Node { get; } = node;
    public int Count => Node.Count;
    public IEnumerable<string> Keys => Node.Select(p => p.Key);

    public bool TryGetValue(string name, out FluidValue value)
    {
        if (Node.TryGetPropertyValue(name, out var n)) { value = TemplateValues.From(n); return true; }
        value = NilValue.Instance;
        return false;
    }
}

internal sealed class MapIndexable(IReadOnlyDictionary<string, FluidValue> values) : IFluidIndexable
{
    public int Count => values.Count;
    public IEnumerable<string> Keys => values.Keys;

    public bool TryGetValue(string name, out FluidValue value)
    {
        if (values.TryGetValue(name, out var v)) { value = v; return true; }
        value = NilValue.Instance;
        return false;
    }
}

/// <summary>Values read when the template asks for them, such as whether a form has been rendered yet.</summary>
internal sealed class LiveIndexable(IReadOnlyDictionary<string, Func<FluidValue>> values) : IFluidIndexable
{
    public int Count => values.Count;
    public IEnumerable<string> Keys => values.Keys;

    public bool TryGetValue(string name, out FluidValue value)
    {
        if (values.TryGetValue(name, out var f)) { value = f(); return true; }
        value = NilValue.Instance;
        return false;
    }
}
