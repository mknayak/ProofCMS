using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProofCMS.Core;

namespace ProofCMS.Services.Import;

/// <summary>What happened to one thing the import brought in (or would have, on a dry run).</summary>
public sealed class ImportEntry
{
    /// <summary>post, quiz, series, index, author or image.</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    public string? Path { get; set; }
    public string? ItemId { get; set; }
    /// <summary>created, would_create, kept (already in ProofCMS, left as it was), skipped (a problem; see notes), removed, would_remove.</summary>
    public string Outcome { get; set; } = "";
    public string? SourceId { get; set; }
    /// <summary>Its status in the old CMS (Published, Draft), so you know what to submit first.</summary>
    public string? SourceStatus { get; set; }
    /// <summary>The content hash right after the import. Undo leaves an item alone once someone has changed it.</summary>
    public string? ContentHash { get; set; }
    public List<string> Notes { get; set; } = [];
}

/// <summary>
/// The result of an import, undo or dry run. Saved as JSON it is also the undo list: it names every item the import created.
/// </summary>
public sealed class ImportReport
{
    public string BatchId { get; set; } = "";
    public string Site { get; set; } = "";
    /// <summary>import, submit or undo.</summary>
    public string Action { get; set; } = "import";
    public bool DryRun { get; set; }
    public DateTimeOffset At { get; set; }
    public string? Source { get; set; }
    public List<ImportEntry> Entries { get; set; } = [];
    public List<string> Notes { get; set; } = [];

    [JsonIgnore]
    public bool HasProblems => Entries.Any(e => e.Outcome == "skipped");

    public int Count(string outcome, string? kind = null) => Entries.Count(e => e.Outcome == outcome && (kind is null || e.Kind == kind));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ImportReport FromJson(string json) =>
        JsonSerializer.Deserialize<ImportReport>(json, JsonOptions) ?? throw CmsException.Invalid("The report file is empty or not an import report.");

    /// <summary>The report for people: totals first, then what needs a look, then every page with its old status.</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        var title = Action switch { "undo" => "Undo of an import", "submit" => "Submitting an import", _ => "TechWayFit import" };
        sb.AppendLine($"# {title}{(DryRun ? " (dry run: nothing was written)" : "")}");
        sb.AppendLine();
        sb.AppendLine($"Site **{Site}**, batch `{BatchId}`, {At:yyyy-MM-dd HH:mm} UTC{(Source is null ? "" : $", from {Source}")}.");
        sb.AppendLine();

        string[] kinds = ["post", "quiz", "series", "index", "author", "image"];
        string[] outcomes = Action switch
        {
            "undo" => ["removed", "would_remove", "kept", "skipped"],
            "submit" => ["published", "submitted", "kept", "skipped"],
            _ => ["created", "would_create", "kept", "skipped"],
        };
        sb.AppendLine("| | " + string.Join(" | ", outcomes.Select(Label)) + " |");
        sb.AppendLine("| --- |" + string.Concat(outcomes.Select(_ => " ---: |")));
        foreach (var k in kinds)
        {
            if (!Entries.Any(e => e.Kind == k)) continue;
            sb.AppendLine($"| {Plural(k)} | " + string.Join(" | ", outcomes.Select(o => Count(o, k).ToString(System.Globalization.CultureInfo.InvariantCulture))) + " |");
        }
        sb.AppendLine();

        if (Notes.Count > 0)
        {
            sb.AppendLine("## Notes");
            sb.AppendLine();
            foreach (var n in Notes) sb.AppendLine($"- {n}");
            sb.AppendLine();
        }

        var problems = Entries.Where(e => e.Outcome == "skipped").ToList();
        if (problems.Count > 0)
        {
            sb.AppendLine(Action == "submit" ? "## Not submitted" : "## Not brought in (fix and run again)");
            sb.AppendLine();
            foreach (var e in problems) sb.AppendLine($"- **{e.Kind} {e.Url ?? e.Title}**: {string.Join("; ", e.Notes)}");
            sb.AppendLine();
        }

        var changed = Entries.Where(e => e.Outcome != "skipped" && e.Notes.Count > 0).ToList();
        if (changed.Count > 0)
        {
            sb.AppendLine("## Brought in with changes to check");
            sb.AppendLine();
            foreach (var e in changed) sb.AppendLine($"- **{e.Url ?? e.Path ?? e.Title}**: {string.Join("; ", e.Notes)}");
            sb.AppendLine();
        }

        var pages = Entries.Where(e => e.Kind is "post" or "quiz" or "index").ToList();
        if (pages.Count > 0)
        {
            sb.AppendLine("## Pages");
            sb.AppendLine();
            sb.AppendLine("| Page | Type | Result | Old status |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var e in pages)
                sb.AppendLine($"| {Cell(e.Url ?? e.Title)} | {e.Kind} | {Label(e.Outcome)} | {e.SourceStatus ?? ""} |");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private string Label(string outcome) => outcome switch
    {
        "created" => "Created",
        "would_create" => "Would create",
        "kept" => "Already there",
        "skipped" => Action == "submit" ? "Not submitted" : "Not brought in",
        "removed" => "Removed",
        "would_remove" => "Would remove",
        "published" => "Published",
        "submitted" => "Submitted",
        _ => outcome,
    };

    private static string Plural(string kind) => kind switch
    {
        "series" => "Series",
        "index" => "Index pages",
        _ => char.ToUpperInvariant(kind[0]) + kind[1..] + "s",
    };

    private static string Cell(string s) => s.Replace("|", "\\|");
}
