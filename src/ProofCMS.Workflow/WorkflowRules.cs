using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProofCMS.Workflow;

/// <summary>How a class of content goes live once it passes its checks.</summary>
public enum PublishPath
{
    /// <summary>One or more people approve it (two-person approval for policy and legal pages, for example).</summary>
    People,
    /// <summary>The AI Agent publishes it when every AI score meets the class's bar; anything else goes to a person.</summary>
    Auto,
}

/// <summary>What happens when a check fails or a score is under the bar.</summary>
public enum OnFail
{
    /// <summary>A person looks at it (the default: AI can only add review, never remove it).</summary>
    Person,
    /// <summary>It goes back to the author with the reasons, as agent review did before workflow classes.</summary>
    Return,
}

/// <summary>
/// What puts content in a class. Only facts an Admin or the content's structure decides count: the page type (schema key),
/// the section (URL prefix) and the page's <c>tags</c> field. Never an AI judgement, so content can't route itself out of review.
/// A class matches when any one of its criteria does.
/// </summary>
public sealed record WorkflowMatch(IReadOnlyList<string> Schemas, IReadOnlyList<string> Paths, IReadOnlyList<string> Tags)
{
    public static readonly WorkflowMatch None = new([], [], []);
    public bool IsEmpty => Schemas.Count == 0 && Paths.Count == 0 && Tags.Count == 0;

    /// <summary>The first criterion that matches, described for the review record, or null.</summary>
    public string? Explain(WorkflowSubject s)
    {
        if (s.SchemaKey is { } key && Schemas.FirstOrDefault(x => x.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } schema)
            return $"page type {schema}";
        if (s.Url is { } url)
            foreach (var p in Paths)
            {
                var prefix = "/" + p.Trim('/');
                if (prefix == "/") return "section /";
                if (url.Equals(prefix, StringComparison.OrdinalIgnoreCase) || url.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                    return $"section {prefix}";
            }
        if (Tags.FirstOrDefault(t => s.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)) is { } tag)
            return $"tag {tag}";
        return null;
    }
}

/// <summary>
/// One class of content and its review path. <see cref="Bar"/> replaces the site's intent, brand and policy thresholds for
/// this class (never below the deployment's minimum); null keeps the site's thresholds.
/// </summary>
public sealed record WorkflowClass(
    string Id,
    string Name,
    WorkflowMatch Match,
    bool AiReview = true,
    PublishPath Publish = PublishPath.People,
    int? Bar = null,
    int Approvals = 1,
    OnFail OnFail = OnFail.Person)
{
    /// <summary>How strict the path is: any path with people beats auto publish, more people beat fewer, a higher bar beats a lower one.</summary>
    public int Strictness => (Publish == PublishPath.People ? 1_000 + Approvals * 100 : 0) + (Bar ?? 0);

    public string Describe() => Publish == PublishPath.People
        ? $"{Approvals} {(Approvals == 1 ? "person approves" : "people approve")}{(AiReview ? " after AI review" : "")}"
        : $"publishes on its own when every AI score is {(Bar is int b ? $"{b} or more" : "at the site's thresholds")}, otherwise {(OnFail == OnFail.Return ? "goes back to the author" : "goes to a person")}";

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["id"] = Id,
            ["name"] = Name,
            ["match"] = new JsonObject
            {
                ["schemas"] = WorkflowRules.Array(Match.Schemas),
                ["paths"] = WorkflowRules.Array(Match.Paths),
                ["tags"] = WorkflowRules.Array(Match.Tags),
            },
            ["ai_review"] = AiReview,
            ["publish"] = Publish == PublishPath.People ? "people" : "auto",
            ["approvals"] = Approvals,
            ["on_fail"] = OnFail == OnFail.Person ? "person" : "return",
        };
        if (Bar is int bar) o["bar"] = bar;
        return o;
    }
}

/// <summary>What classification looks at: the page type, its address and its tags.</summary>
public sealed record WorkflowSubject(string? SchemaKey, string? Url, IReadOnlyList<string> Tags)
{
    /// <summary>Reads the <c>tags</c> field of an item's data (a list of strings, or one string).</summary>
    public static IReadOnlyList<string> TagsOf(JsonObject? fields) => fields?["tags"] switch
    {
        JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null)
            .Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList(),
        JsonValue v when v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) => [s.Trim()],
        _ => [],
    };
}

/// <summary>The class a version was put in, and why.</summary>
public sealed record WorkflowRoute(WorkflowClass Class, string MatchedBy, bool FromLive)
{
    public JsonObject ToJson() => new()
    {
        ["class"] = Class.Id,
        ["name"] = Class.Name,
        ["matched_by"] = MatchedBy,
        ["from_live"] = FromLive,
        ["ai_review"] = Class.AiReview,
        ["publish"] = Class.Publish == PublishPath.People ? "people" : "auto",
        ["bar"] = Class.Bar,
        ["approvals"] = Class.Approvals,
        ["path"] = Class.Describe(),
    };
}

/// <summary>
/// A site's workflow: classes checked in order (the first match wins), and the path for everything else.
/// Read from <c>site.settings.review.workflow</c>, which the versioned review rules write:
/// <code>
/// "workflow": {
///   "classes": [
///     { "id": "policy-legal", "name": "Policy and legal", "match": { "paths": ["/legal"], "tags": ["policy"] }, "publish": "people", "approvals": 2 },
///     { "id": "blog", "name": "Blog posts", "match": { "schemas": ["BlogPost"] }, "publish": "auto", "bar": 70 },
///     { "id": "marketing", "name": "Marketing pages", "match": { "paths": ["/products"] }, "publish": "auto", "bar": 80 }
///   ],
///   "otherwise": { "publish": "people", "approvals": 1 }
/// }
/// </code>
/// </summary>
public sealed record WorkflowRules(IReadOnlyList<WorkflowClass> Classes, WorkflowClass Otherwise)
{
    public const int MaxClasses = 20;
    public const int MaxApprovals = 3;
    public const string OtherwiseId = "otherwise";
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.Compiled);

    public static WorkflowClass DefaultOtherwise => new(OtherwiseId, "Everything else", WorkflowMatch.None);

    /// <summary>
    /// The class for a version. When the live version would land in a stricter class (say the draft dropped a "policy" tag or
    /// moved out of /legal), the stricter one applies: an edit can't move content onto an easier path.
    /// </summary>
    public WorkflowRoute Classify(WorkflowSubject draft, WorkflowSubject? live = null)
    {
        var d = Find(draft);
        if (live is null) return d;
        var l = Find(live);
        return l.Class.Strictness > d.Class.Strictness ? l with { FromLive = true } : d;
    }

    private WorkflowRoute Find(WorkflowSubject s)
    {
        foreach (var c in Classes)
            if (c.Match.Explain(s) is { } why) return new(c, why, false);
        return new(Otherwise, "no class matched", false);
    }

    public JsonObject ToJson()
    {
        var other = new JsonObject
        {
            ["ai_review"] = Otherwise.AiReview,
            ["publish"] = Otherwise.Publish == PublishPath.People ? "people" : "auto",
            ["approvals"] = Otherwise.Approvals,
            ["on_fail"] = Otherwise.OnFail == OnFail.Person ? "person" : "return",
        };
        if (Otherwise.Bar is int bar) other["bar"] = bar;
        return new JsonObject
        {
            ["classes"] = new JsonArray(Classes.Select(c => (JsonNode)c.ToJson()).ToArray()),
            ["otherwise"] = other,
        };
    }

    /// <summary>
    /// Reads the workflow leniently (site settings may predate a rule): unusable classes are skipped, bars are raised to the
    /// deployment's minimum, approvals kept to 1–3, and a class can only publish on its own when AI review is on for it.
    /// Returns null when the settings have no workflow, so sites without one keep the review they had.
    /// </summary>
    public static WorkflowRules? Parse(JsonNode? node, ReviewGuardrails? guardrails = null)
    {
        if (node is not JsonObject o) return null;
        var g = guardrails ?? new ReviewGuardrails();
        var classes = new List<WorkflowClass>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in (o["classes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = c["id"]?.ToString()?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(id) || id == OtherwiseId || !seen.Add(id)) continue;
            var m = c["match"] as JsonObject;
            var match = new WorkflowMatch(Strings(m?["schemas"]), Strings(m?["paths"]), Strings(m?["tags"]));
            if (match.IsEmpty) continue;
            classes.Add(ReadPath(c, id, c["name"]?.ToString() is { Length: > 0 } n ? n.Trim() : id, match, g));
            if (classes.Count == MaxClasses) break;
        }
        var otherwise = o["otherwise"] is JsonObject ow
            ? ReadPath(ow, OtherwiseId, "Everything else", WorkflowMatch.None, g)
            : DefaultOtherwise;
        return new WorkflowRules(classes, otherwise);
    }

    private static WorkflowClass ReadPath(JsonObject c, string id, string name, WorkflowMatch match, ReviewGuardrails g)
    {
        var ai = Bool(c["ai_review"]) ?? true;
        var publish = string.Equals(c["publish"]?.ToString(), "auto", StringComparison.OrdinalIgnoreCase) && ai ? PublishPath.Auto : PublishPath.People;
        int? bar = Int(c["bar"]) is int b ? Math.Clamp(Math.Max(b, g.MinThreshold), 0, 100) : null;
        var approvals = Math.Clamp(Int(c["approvals"]) ?? 1, 1, MaxApprovals);
        var onFail = string.Equals(c["on_fail"]?.ToString(), "return", StringComparison.OrdinalIgnoreCase) ? OnFail.Return : OnFail.Person;
        return new WorkflowClass(id, name, match, ai, publish, bar, approvals, onFail);
    }

    /// <summary>Strict checks for a proposed rules version, so an Admin sees every problem before a dry run.</summary>
    public static IReadOnlyList<string> Validate(JsonNode? node, ReviewGuardrails? guardrails = null)
    {
        var errors = new List<string>();
        if (node is null) return errors;
        if (node is not JsonObject o) { errors.Add("workflow must be an object with classes and otherwise."); return errors; }
        var g = guardrails ?? new ReviewGuardrails();
        var classes = o["classes"] as JsonArray;
        if (o["classes"] is not null && classes is null) errors.Add("workflow.classes must be a list.");
        if (classes is { Count: > MaxClasses }) errors.Add($"workflow has {classes.Count} classes; the most is {MaxClasses}.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var n in classes ?? [])
        {
            i++;
            var at = $"workflow.classes[{i - 1}]";
            if (n is not JsonObject c) { errors.Add($"{at} must be an object."); continue; }
            var id = c["id"]?.ToString()?.Trim() ?? "";
            if (!IdPattern.IsMatch(id)) errors.Add($"{at}.id \"{id}\" must be lower case letters, digits and hyphens (up to 40), such as policy-legal.");
            else if (id == OtherwiseId) errors.Add($"{at}.id can't be \"{OtherwiseId}\"; set that path under workflow.otherwise.");
            else if (!seen.Add(id)) errors.Add($"{at}.id \"{id}\" is used twice.");
            var m = c["match"] as JsonObject;
            if (m?.Select(p => p.Key).Except(["schemas", "paths", "tags"]).FirstOrDefault() is { } extra)
                errors.Add($"{at}.match.{extra} isn't a criterion. Classes match on schemas, paths or tags only, never on an AI judgement.");
            else if (m is null || new WorkflowMatch(Strings(m["schemas"]), Strings(m["paths"]), Strings(m["tags"])).IsEmpty)
                errors.Add($"{at}.match needs at least one of schemas (page types), paths (sections such as /legal) or tags.");
            PathErrors(c, at, g, errors);
        }
        if (o["otherwise"] is JsonObject ow) PathErrors(ow, "workflow.otherwise", g, errors);
        else if (o["otherwise"] is not null) errors.Add("workflow.otherwise must be an object, such as { \"publish\": \"people\", \"approvals\": 1 }.");
        return errors;
    }

    private static void PathErrors(JsonObject c, string at, ReviewGuardrails g, List<string> errors)
    {
        var publish = c["publish"]?.ToString();
        if (publish is not null && publish is not ("people" or "auto")) errors.Add($"{at}.publish must be \"people\" or \"auto\".");
        if (publish == "auto" && Bool(c["ai_review"]) == false)
            errors.Add($"{at} publishes on its own but has AI review off. Auto publish needs AI scores; turn ai_review on or set publish to \"people\".");
        if (c["bar"] is not null && (Int(c["bar"]) is not int bar || bar < g.MinThreshold || bar > 100))
            errors.Add($"{at}.bar must be a whole number from {g.MinThreshold} to 100.");
        if (c["approvals"] is not null && (Int(c["approvals"]) is not int a || a < 1 || a > MaxApprovals))
            errors.Add($"{at}.approvals must be 1 to {MaxApprovals}.");
        if (c["on_fail"]?.ToString() is { } f && f is not ("person" or "return"))
            errors.Add($"{at}.on_fail must be \"person\" or \"return\".");
    }

    internal static JsonArray Array(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
    private static bool? Bool(JsonNode? n) { try { return n?.GetValue<bool>(); } catch { return bool.TryParse(n?.ToString(), out var b) ? b : null; } }
    private static int? Int(JsonNode? n) => int.TryParse(n?.ToString(), out var i) ? i : null;
    private static IReadOnlyList<string> Strings(JsonNode? n) =>
        n is JsonArray a ? a.Select(x => x?.ToString()?.Trim()).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : [];
}
