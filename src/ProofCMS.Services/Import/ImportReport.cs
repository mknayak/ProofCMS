using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProofCMS.Core;

namespace ProofCMS.Services.Import;

/// <summary>What happened to one item of a package (or would have, on a dry run).</summary>
public sealed class ImportEntry
{
    /// <summary>The item's key in the package; null for a parent page the importer added.</summary>
    public string? Key { get; set; }
    /// <summary>page, content, media, or parent (a page the importer added above others, from defaults.parent_schema).</summary>
    public string Kind { get; set; } = "";
    public string? Schema { get; set; }
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    public string? Path { get; set; }
    public string? ItemId { get; set; }
    /// <summary>
    /// import: created, would_create, kept (already on the site, left as it was), failed (see notes).
    /// submit: published, submitted, kept, failed. undo: removed, would_remove, kept.
    /// </summary>
    public string Outcome { get; set; } = "";
    public string? SourceId { get; set; }
    /// <summary>Its status in the old site (Published, Draft), so you know what to submit.</summary>
    public string? SourceStatus { get; set; }
    /// <summary>The content hash right after the import. Undo leaves an item alone once someone has changed it.</summary>
    public string? ContentHash { get; set; }
    public List<string> Notes { get; set; } = [];
}

/// <summary>
/// The result of an import, submit or undo, or of a dry run of one. The import's report is stored with its batch: it names every
/// item the import created, so submit and undo work from it.
/// </summary>
public sealed class ImportReport
{
    public string BatchId { get; set; } = "";
    public string Site { get; set; } = "";
    /// <summary>The package's name (import.json).</summary>
    public string? Name { get; set; }
    /// <summary>import, submit or undo.</summary>
    public string Action { get; set; } = "import";
    public bool DryRun { get; set; }
    /// <summary>True when the run's writes were kept. An import with any problem keeps none of them.</summary>
    public bool Committed { get; set; }
    public DateTimeOffset At { get; set; }
    public string? Source { get; set; }
    /// <summary>Problems with the package as a whole (its files, its manifest, what the site is missing).</summary>
    public List<string> Problems { get; set; } = [];
    public List<ImportEntry> Entries { get; set; } = [];
    public List<string> Notes { get; set; } = [];

    [JsonIgnore]
    public bool HasProblems => Problems.Count > 0 || Entries.Any(e => e.Outcome == "failed");

    public int Count(string outcome, string? kind = null) => Entries.Count(e => e.Outcome == outcome && (kind is null || e.Kind == kind));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ImportReport FromJson(string json) =>
        JsonSerializer.Deserialize<ImportReport>(json, JsonOptions) ?? throw CmsException.Invalid("The report is empty or not an import report.");

    /// <summary>One line for a tool result or a list: what happened, in numbers.</summary>
    public string Summary()
    {
        var name = Name is null ? "" : $" \"{Name}\"";
        static string N(int n, string what) => $"{n.ToString(CultureInfo.InvariantCulture)} {what}";
        return Action switch
        {
            "undo" => DryRun
                ? $"Undo of import {BatchId} checked: {N(Count("would_remove"), "items")} would be removed, {N(Count("kept"), "kept")}. Nothing was changed."
                : $"Undid import {BatchId}: {N(Count("removed"), "items")} removed, {N(Count("kept"), "kept")}.",
            "submit" => $"Submitted import {BatchId}: {N(Count("published"), "published")}, {N(Count("submitted"), "sent for approval")}, " +
                        $"{N(Count("kept"), "left as they were")}, {N(Count("failed"), "not submitted")}.",
            _ when HasProblems => $"Import{name} has {N(Problems.Count + Count("failed"), "problems")} to fix" +
                                  $"{(DryRun ? "" : ", so nothing was imported")}. {N(Count("would_create"), "items")} passed the checks.",
            _ when DryRun => $"Import{name} checked: {N(Count("would_create"), "items")} would be created as drafts, {N(Count("kept"), "already on the site")}. Nothing was written.",
            _ => $"Imported{name} as batch {BatchId}: {N(Count("created"), "drafts")} created, {N(Count("kept"), "already on the site")}. Nothing is published yet.",
        };
    }

    /// <summary>The report for people: totals first, then what needs a look, then every page.</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        var title = Action switch { "undo" => "Undo of an import", "submit" => "Submitting an import", _ => "Import" };
        sb.AppendLine($"# {title}{(Name is null ? "" : $": {Name}")}{(DryRun ? " (dry run: nothing was written)" : "")}");
        sb.AppendLine();
        sb.AppendLine($"Site **{Site}**{(BatchId.Length > 0 ? $", batch `{BatchId}`" : "")}, {At:yyyy-MM-dd HH:mm} UTC{(Source is null ? "" : $", from {Source}")}.");
        sb.AppendLine();
        sb.AppendLine(Summary());
        sb.AppendLine();

        string[] outcomes = Action switch
        {
            "undo" => ["removed", "would_remove", "kept"],
            "submit" => ["published", "submitted", "kept", "failed"],
            _ => ["created", "would_create", "kept", "failed"],
        };
        string Group(ImportEntry e) => e.Kind == "parent" ? "Parent pages added" : e.Schema ?? e.Kind;
        var groups = Entries.Select(Group).Distinct().ToList();
        if (groups.Count > 0)
        {
            sb.AppendLine("| | " + string.Join(" | ", outcomes.Select(Label)) + " |");
            sb.AppendLine("| --- |" + string.Concat(outcomes.Select(_ => " ---: |")));
            foreach (var g in groups)
            {
                var rows = Entries.Where(e => Group(e) == g).ToList();
                sb.AppendLine($"| {g} | " + string.Join(" | ", outcomes.Select(o => rows.Count(e => e.Outcome == o).ToString(CultureInfo.InvariantCulture))) + " |");
            }
            sb.AppendLine();
        }

        if (Problems.Count > 0)
        {
            sb.AppendLine("## Problems with the package");
            sb.AppendLine();
            foreach (var p in Problems) sb.AppendLine($"- {p}");
            sb.AppendLine();
        }
        var failed = Entries.Where(e => e.Outcome == "failed").ToList();
        if (failed.Count > 0)
        {
            sb.AppendLine(Action == "submit" ? "## Not submitted" : "## Items to fix");
            sb.AppendLine();
            foreach (var e in failed) sb.AppendLine($"- **{e.Key ?? e.Url ?? e.Title}**: {string.Join("; ", e.Notes)}");
            sb.AppendLine();
        }
        if (Notes.Count > 0)
        {
            sb.AppendLine("## Notes");
            sb.AppendLine();
            foreach (var n in Notes) sb.AppendLine($"- {n}");
            sb.AppendLine();
        }
        var noted = Entries.Where(e => e.Outcome != "failed" && e.Notes.Count > 0).ToList();
        if (noted.Count > 0)
        {
            sb.AppendLine("## Notes on items");
            sb.AppendLine();
            foreach (var e in noted) sb.AppendLine($"- **{e.Key ?? e.Url ?? e.Path ?? e.Title}**: {string.Join("; ", e.Notes)}");
            sb.AppendLine();
        }
        var pages = Entries.Where(e => e.Url is not null).ToList();
        if (pages.Count > 0)
        {
            sb.AppendLine("## Pages");
            sb.AppendLine();
            sb.AppendLine("| Page | Type | Result | Old status |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var e in pages) sb.AppendLine($"| {Cell(e.Url!)} | {e.Schema ?? e.Kind} | {Label(e.Outcome)} | {e.SourceStatus ?? ""} |");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private string Label(string outcome) => outcome switch
    {
        "created" => "Created",
        "would_create" => "Would create",
        "kept" => Action == "import" ? "Already there" : "Left as it was",
        "failed" => Action == "submit" ? "Not submitted" : "To fix",
        "removed" => "Removed",
        "would_remove" => "Would remove",
        "published" => "Published",
        "submitted" => "Sent for approval",
        _ => outcome,
    };

    private static string Cell(string s) => s.Replace("|", "\\|");
}
