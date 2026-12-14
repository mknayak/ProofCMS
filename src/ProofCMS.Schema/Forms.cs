using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProofCMS.Schema;

/// <summary>One field of a form, read from a Form block's <c>fields</c> list.</summary>
public sealed record FormField(string Name, string Label, string Type, bool Required, string? Placeholder, string? Help,
    IReadOnlyList<string> Options, int? MaxLength, string? Value)
{
    /// <summary>Longest accepted answer: the field's max_length, else 5000 for a textarea and 500 for anything else.</summary>
    public int Limit => MaxLength ?? (Type == "textarea" ? 5000 : 500);
}

/// <summary>
/// Generic forms. A component whose schema says <c>"x-form": true</c> holds a form definition:
/// title, intro, a list of fields, submit_label and success_message. The built-in renderer turns it into an HTML form
/// that posts to ProofCMS (/forms/...), which checks each answer against the published definition and stores it.
/// </summary>
public static partial class Forms
{
    public const string ComponentKey = "Form";
    /// <summary>Hidden spam trap. People never see or fill it; bots usually do.</summary>
    public const string HoneypotName = "_hp";

    public static readonly IReadOnlyList<string> FieldTypes =
        ["text", "email", "tel", "url", "textarea", "select", "radio", "checkbox", "date", "number", "hidden"];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal) { HoneypotName, "submit", "action", "method" };

    /// <summary>True when the component schema declares a form (<c>"x-form": true</c>).</summary>
    public static bool IsForm(SchemaDocument schema) =>
        schema.Root["x-form"] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>The starter Form component schema (also what bootstrap seeds).</summary>
    public const string StarterSchema = """
        { "type": "object", "required": ["fields"], "x-form": true,
          "description": "A form visitors fill in on the published site. Submissions are stored in ProofCMS and sent to webhooks (form.submitted).",
          "properties": {
            "title": { "type": "string", "maxLength": 120, "x-search": "title" },
            "intro": { "type": "string", "maxLength": 1000, "x-search": "body" },
            "fields": { "type": "array", "minItems": 1, "maxItems": 30,
              "items": { "type": "object", "required": ["name", "label", "type"],
                "properties": {
                  "name": { "type": "string", "pattern": "^[a-z][a-z0-9_]{0,39}$", "description": "Key the answer is stored under: lower-case letters, digits, underscore" },
                  "label": { "type": "string", "maxLength": 120, "x-search": "body" },
                  "type": { "type": "string", "enum": ["text", "email", "tel", "url", "textarea", "select", "radio", "checkbox", "date", "number", "hidden"] },
                  "required": { "type": "boolean" },
                  "placeholder": { "type": "string", "maxLength": 120 },
                  "help": { "type": "string", "maxLength": 300, "description": "Hint shown under the field" },
                  "options": { "type": "array", "maxItems": 50, "items": { "type": "string", "maxLength": 120 }, "description": "Choices for select and radio" },
                  "max_length": { "type": "integer", "minimum": 1, "maximum": 5000, "description": "Longest answer for text-like fields" },
                  "value": { "type": "string", "maxLength": 200, "description": "Fixed value of a hidden field, e.g. the campaign" } } } },
            "submit_label": { "type": "string", "maxLength": 40 },
            "success_message": { "type": "string", "maxLength": 300, "description": "Shown after a successful submission" } } }
        """;

    /// <summary>Reads the fields of a form definition. Entries that aren't objects or have no name are skipped.</summary>
    public static IReadOnlyList<FormField> Fields(JsonObject data) =>
        (data["fields"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(f => new FormField(
                S(f, "name") ?? "", S(f, "label") ?? S(f, "name") ?? "", S(f, "type") ?? "text",
                f["required"] is JsonValue r && r.GetValueKind() == JsonValueKind.True,
                S(f, "placeholder"), S(f, "help"),
                (f["options"] as JsonArray ?? []).Select(o => o is JsonValue ov && ov.GetValueKind() == JsonValueKind.String ? ov.GetValue<string>() : null).OfType<string>().ToList(),
                f["max_length"] is JsonValue ml && ml.TryGetValue<int>(out var m) ? m : null,
                S(f, "value")))
            .Where(f => f.Name.Length > 0)
            .ToList();

    /// <summary>Checks a form definition beyond its JSON Schema: unique names, choices for select and radio, sensible limits.</summary>
    public static List<ValidationError> Check(JsonObject data, string path = "$")
    {
        var errors = new List<ValidationError>();
        if (data["fields"] is not JsonArray list) return errors; // the schema reports a missing list
        var names = new HashSet<string>(StringComparer.Ordinal);
        var visible = 0;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is not JsonObject f) continue;
            var p = $"{path}.fields[{i}]";
            var name = S(f, "name");
            var type = S(f, "type") ?? "text";
            if (name is not null)
            {
                if (ReservedNames.Contains(name)) errors.Add(new($"{p}.name", $"'{name}' is reserved; pick another name."));
                else if (!names.Add(name)) errors.Add(new($"{p}.name", $"'{name}' is used by another field; field names must be unique."));
            }
            var options = (f["options"] as JsonArray ?? []).Select(o => o?.ToString() ?? "").ToList();
            if (type is "select" or "radio")
            {
                if (options.Count == 0) errors.Add(new($"{p}.options", $"a {type} field needs at least one option."));
                else if (options.Distinct(StringComparer.Ordinal).Count() != options.Count) errors.Add(new($"{p}.options", "options must be unique."));
                else if (options.Any(string.IsNullOrWhiteSpace)) errors.Add(new($"{p}.options", "options can't be empty."));
            }
            else if (options.Count > 0) errors.Add(new($"{p}.options", $"only select and radio fields take options; remove them from this {type} field."));
            if (f["max_length"] is not null && type is not ("text" or "textarea" or "email" or "tel" or "url"))
                errors.Add(new($"{p}.max_length", $"only text-like fields take max_length; remove it from this {type} field."));
            if (type == "hidden")
            {
                if (S(f, "value") is null) errors.Add(new($"{p}.value", "a hidden field needs a fixed value."));
                if (f["required"] is JsonValue hr && hr.GetValueKind() == JsonValueKind.True) errors.Add(new($"{p}.required", "a hidden field can't be required."));
            }
            else
            {
                visible++;
                if (S(f, "value") is not null) errors.Add(new($"{p}.value", "only hidden fields take a fixed value."));
            }
        }
        if (list.Count > 0 && visible == 0) errors.Add(new($"{path}.fields", "a form needs at least one field visitors can fill in."));
        return errors;
    }

    /// <summary>
    /// Checks a visitor's answers against the published form. Returns the clean answers (only declared fields,
    /// trimmed, typed) or the problems, each naming the field's label. Hidden fields always take their fixed value.
    /// </summary>
    public static (JsonObject? Answers, List<string> Problems) Accept(IReadOnlyList<FormField> fields, IReadOnlyDictionary<string, string> input)
    {
        var answers = new JsonObject();
        var problems = new List<string>();
        foreach (var f in fields)
        {
            if (f.Type == "hidden")
            {
                if (f.Value is not null) answers[f.Name] = f.Value;
                continue;
            }
            input.TryGetValue(f.Name, out var raw);
            var v = (raw ?? "").Trim();
            if (f.Type == "checkbox")
            {
                var on = v.Length > 0 && v is not ("false" or "off" or "0");
                if (f.Required && !on) problems.Add($"{f.Label}: please tick this box.");
                answers[f.Name] = on;
                continue;
            }
            if (v.Length == 0)
            {
                if (f.Required) problems.Add($"{f.Label}: this field is required.");
                continue;
            }
            if (v.Length > f.Limit) { problems.Add($"{f.Label}: at most {f.Limit} characters."); continue; }
            if (f.Type != "textarea" && v.Contains('\n')) { problems.Add($"{f.Label}: must be one line."); continue; }
            switch (f.Type)
            {
                case "email" when !EmailRegex().IsMatch(v):
                    problems.Add($"{f.Label}: enter a valid email address."); continue;
                case "url" when !(Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"):
                    problems.Add($"{f.Label}: enter a web address starting with https://."); continue;
                case "tel" when !TelRegex().IsMatch(v):
                    problems.Add($"{f.Label}: enter a valid phone number."); continue;
                case "date" when !DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _):
                    problems.Add($"{f.Label}: enter a date as YYYY-MM-DD."); continue;
                case "number":
                    if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
                    { problems.Add($"{f.Label}: enter a number."); continue; }
                    answers[f.Name] = n;
                    continue;
                case "select" or "radio" when !f.Options.Contains(v, StringComparer.Ordinal):
                    problems.Add($"{f.Label}: pick one of the listed options."); continue;
            }
            answers[f.Name] = v;
        }
        return problems.Count > 0 ? (null, problems) : (answers, problems);
    }

    private static string? S(JsonObject o, string k) =>
        o[k] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() is { Length: > 0 } s ? s : null;

    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]+\.[^@\s]{2,}$")] private static partial Regex EmailRegex();
    [GeneratedRegex(@"^\+?[0-9 ()./-]{5,30}$")] private static partial Regex TelRegex();
}
