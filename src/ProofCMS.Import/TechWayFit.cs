using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProofCMS.Services.Import;

namespace ProofCMS.Import;

// ------------------------------------------------------------------------------------------------------------------
// TechWayFit CMS, as its MCP server returns it, saved as files:
//
//   groups/<series>/_group.meta.json     get_blog_group without htmlContent (id, name, link, description, blogs[] with sortOrder)
//   groups/<series>/_group.html          the group's htmlContent, if any
//   groups/<series>/<post>.meta.json     get_blog without htmlContent (id, title, link, status, sortOrder, tags, SEO fields…)
//   groups/<series>/<post>.html          the post's htmlContent, byte for byte
//   quizzes/<quiz>.json                  get_quiz (id, name, link, blogGroupId, description, questionsJson)
//
// `export` writes this layout from the live MCP endpoint. A folder with website/groups/ (the twf-cms-content snapshot) also
// reads, without quizzes and series order.
// ------------------------------------------------------------------------------------------------------------------

public static partial class TechWayFitFolder
{
    public const string UngroupedId = "UNGROUPED";

    public static ImportBundle Read(string root)
    {
        var full = Path.GetFullPath(root);
        var groupsDir = new[] { Path.Combine(full, "groups"), Path.Combine(full, "website", "groups") }.FirstOrDefault(Directory.Exists)
            ?? throw new DirectoryNotFoundException($"No groups folder in {full}. Point --from at the folder `export` wrote.");
        var notes = new List<string>();
        var series = new List<ImportSeries>();
        var posts = new List<ImportPost>();
        var seriesKeys = new HashSet<string>(StringComparer.Ordinal);
        var sawOrder = false;

        foreach (var dir in Directory.GetDirectories(groupsDir).OrderBy(d => d, StringComparer.Ordinal))
        {
            var metaPath = Path.Combine(dir, "_group.meta.json");
            var group = File.Exists(metaPath) ? Obj(File.ReadAllText(metaPath)) : new JsonObject();
            var folderName = Path.GetFileName(dir);
            var id = Str(group["id"]) ?? folderName;
            var link = Str(group["link"]) ?? "/blogs/" + folderName;
            var name = Str(group["name"]) ?? folderName;
            var groupHtmlPath = Path.Combine(dir, "_group.html");
            var intro = File.Exists(groupHtmlPath) ? File.ReadAllText(groupHtmlPath) : Str(group["htmlContent"]);
            var isSeries = !string.Equals(id, UngroupedId, StringComparison.OrdinalIgnoreCase) && !folderName.Equals("ungrouped", StringComparison.OrdinalIgnoreCase);
            if (group["isActive"] is JsonValue active && active.TryGetValue<bool>(out var isActive) && !isActive)
            {
                notes.Add($"Series \"{name}\" is switched off in TechWayFit CMS; its posts come in as ordinary drafts without a series page.");
                isSeries = false;
            }
            series.Add(new ImportSeries(id, name, link, Str(group["description"]), string.IsNullOrWhiteSpace(intro) ? null : intro, isSeries));
            seriesKeys.Add(id);

            // Series order: each post's sortOrder, or the group's blogs list.
            var groupOrder = new Dictionary<string, double>(StringComparer.Ordinal);
            if (group["blogs"] is JsonArray blogs)
                foreach (var b in blogs.OfType<JsonObject>())
                    if (Str(b["id"]) is { } bid && Num(b["sortOrder"]) is { } so) groupOrder[bid] = so;

            foreach (var file in Directory.GetFiles(dir, "*.meta.json").Where(f => !Path.GetFileName(f).StartsWith('_')).OrderBy(f => f, StringComparer.Ordinal))
            {
                var meta = Obj(File.ReadAllText(file));
                var htmlPath = file[..^".meta.json".Length] + ".html";
                var title = Str(meta["title"]) ?? Path.GetFileName(htmlPath);
                if (!File.Exists(htmlPath)) { notes.Add($"\"{title}\" has no .html file next to its .meta.json, so it was left out."); continue; }
                if (meta["isActive"] is JsonValue av && av.TryGetValue<bool>(out var postActive) && !postActive)
                {
                    notes.Add($"\"{title}\" is switched off in TechWayFit CMS, so it was left out.");
                    continue;
                }
                var postId = Str(meta["id"]) ?? Path.GetFileNameWithoutExtension(htmlPath);
                var sort = Num(meta["sortOrder"]) ?? (groupOrder.TryGetValue(postId, out var g) ? g : null);
                if (sort is not null) sawOrder = true;
                var groupId = Str(meta["blogGroupId"]) ?? id;
                posts.Add(new ImportPost(
                    SourceId: postId,
                    Url: Str(meta["link"]) ?? $"{link.TrimEnd('/')}/{Path.GetFileNameWithoutExtension(htmlPath)}",
                    Title: title,
                    Summary: Clean(Str(meta["shortDescription"])),
                    Html: File.ReadAllText(htmlPath),
                    Author: Clean(Str(meta["author"])),
                    Category: Clean(Str(meta["category"])),
                    Tags: Tags(meta["tags"]),
                    ReadingMinutes: Minutes(Str(meta["readingTime"])),
                    SeriesKey: groupId,
                    SortOrder: sort,
                    SeoTitle: Clean(Str(meta["metaTitle"])),
                    SeoDescription: Clean(Str(meta["metaDescription"])),
                    OgImage: Clean(Str(meta["ogImage"])),
                    CanonicalUrl: Clean(Str(meta["canonicalUrl"])),
                    NoIndex: meta["noIndex"] is JsonValue ni && ni.TryGetValue<bool>(out var noIndex) && noIndex,
                    FocusKeyword: Clean(Str(meta["focusKeyword"])),
                    SourceStatus: Str(meta["status"])));
            }
        }
        if (posts.Count > 0 && !sawOrder)
            notes.Add("The export has no series order (sortOrder), so posts are numbered by title within each series. Run `export` again for the real order.");

        var quizzes = new List<ImportQuiz>();
        var quizDir = Path.Combine(full, "quizzes");
        if (Directory.Exists(quizDir))
        {
            foreach (var file in Directory.GetFiles(quizDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var q = Obj(File.ReadAllText(file));
                var name = Str(q["name"]) ?? Path.GetFileNameWithoutExtension(file);
                if (q["isActive"] is JsonValue av && av.TryGetValue<bool>(out var quizActive) && !quizActive)
                {
                    notes.Add($"Quiz \"{name}\" is switched off in TechWayFit CMS, so it was left out.");
                    continue;
                }
                var link = Str(q["link"]);
                if (link is null) { notes.Add($"Quiz \"{name}\" has no link, so it was left out."); continue; }
                var groupId = Str(q["blogGroupId"]);
                quizzes.Add(new ImportQuiz(Str(q["id"]) ?? name, link, name, Clean(Str(q["description"])),
                    groupId is not null && seriesKeys.Contains(groupId) ? groupId : null, Questions(q["questionsJson"] ?? q["questions"], name, notes), Str(q["status"])));
            }
        }
        else notes.Add("The export has no quizzes folder, so no quizzes were brought in. Run `export` to include them.");

        return new ImportBundle(series, posts, quizzes, $"TechWayFit CMS export at {full}") { ReaderNotes = notes };
    }

    private static List<ImportQuestion> Questions(JsonNode? node, string quiz, List<string> notes)
    {
        var array = node switch
        {
            JsonArray a => a,
            JsonValue v when v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) => ParseArray(s, quiz, notes),
            _ => null,
        };
        var list = new List<ImportQuestion>();
        foreach (var q in array?.OfType<JsonObject>() ?? [])
        {
            var options = (q["options"] as JsonArray)?.Select(o => Str(o) ?? "").ToList() ?? [];
            var correct = (int?)Num(q["correctIndex"] ?? q["correct_index"] ?? q["answerIndex"]) ?? -1;
            list.Add(new ImportQuestion(Str(q["question"]) ?? "", options, correct, Str(q["explanation"])));
        }
        return list;
    }

    private static JsonArray? ParseArray(string json, string quiz, List<string> notes)
    {
        try { return JsonNode.Parse(json) as JsonArray; }
        catch (JsonException) { notes.Add($"Quiz \"{quiz}\" has questions that aren't valid JSON."); return null; }
    }

    private static List<string> Tags(JsonNode? node)
    {
        if (node is JsonArray a) return a.Select(t => Str(t)).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!.Trim()).ToList();
        var s = Str(node);
        if (string.IsNullOrWhiteSpace(s)) return [];
        if (s.TrimStart().StartsWith('['))
        {
            try { return Tags(JsonNode.Parse(s)); }
            catch (JsonException) { /* fall through to a comma list */ }
        }
        return s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>"6 min" → 6.</summary>
    public static int? Minutes(string? text) =>
        text is not null && LeadingNumber().Match(text) is { Success: true } m && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static JsonObject Obj(string json) => JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Expected a JSON object.");

    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n is JsonValue v2 ? v2.ToString() : null;

    private static double? Num(JsonNode? n) =>
        n is JsonValue v && (v.TryGetValue<double>(out var d) || (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d))) ? d : null;

    [GeneratedRegex(@"\d+")]
    private static partial Regex LeadingNumber();
}

/// <summary>Pulls everything from TechWayFit CMS's MCP server into the folder layout above. It only reads.</summary>
public sealed class TechWayFitExport(McpHttpClient client)
{
    public async Task<string> WriteAsync(string outDir, TextWriter log, CancellationToken ct)
    {
        await client.InitializeAsync(ct);
        var groupsDir = Path.Combine(outDir, "groups");
        var quizDir = Path.Combine(outDir, "quizzes");
        Directory.CreateDirectory(groupsDir);
        Directory.CreateDirectory(quizDir);

        var groups = Items(await client.CallAsync("search_blog_groups", new JsonObject { ["limit"] = 50 }, ct));
        var exported = new HashSet<string>(StringComparer.Ordinal);
        var posts = 0;
        foreach (var g in groups)
        {
            if (TechWayFitFolder.Str(g["id"]) is not { } id) continue;
            var group = await client.CallAsync("get_blog_group", new JsonObject { ["id"] = id }, ct);
            var slug = Slug(TechWayFitFolder.Str(group["link"]) ?? id);
            var dir = Path.Combine(groupsDir, slug);
            Directory.CreateDirectory(dir);
            var html = TechWayFitFolder.Str(group["htmlContent"]);
            group.Remove("htmlContent");
            await File.WriteAllTextAsync(Path.Combine(dir, "_group.meta.json"), group.ToJsonString(Pretty), ct);
            if (!string.IsNullOrWhiteSpace(html)) await File.WriteAllTextAsync(Path.Combine(dir, "_group.html"), html, ct);
            log.WriteLine($"{TechWayFitFolder.Str(group["name"])}: {(group["blogs"] as JsonArray)?.Count ?? 0} posts");

            foreach (var b in (group["blogs"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                if (TechWayFitFolder.Str(b["id"]) is not { } blogId || !exported.Add(blogId)) continue;
                await WritePostAsync(dir, blogId, ct);
                posts++;
            }
        }

        // Posts no group listed (search_blogs returns at most 50, so this is a safety net, not the main path).
        var missed = Items(await client.CallAsync("search_blogs", new JsonObject { ["limit"] = 50 }, ct))
            .Where(b => TechWayFitFolder.Str(b["id"]) is { } bid && !exported.Contains(bid)).ToList();
        foreach (var b in missed)
        {
            var blogId = TechWayFitFolder.Str(b["id"])!;
            var dir = Path.Combine(groupsDir, "ungrouped");
            Directory.CreateDirectory(dir);
            await WritePostAsync(dir, blogId, ct);
            exported.Add(blogId);
            posts++;
        }

        var quizzes = Items(await client.CallAsync("search_quizzes", new JsonObject { ["limit"] = 50 }, ct));
        foreach (var q in quizzes)
        {
            if (TechWayFitFolder.Str(q["id"]) is not { } qid) continue;
            var quiz = await client.CallAsync("get_quiz", new JsonObject { ["id"] = qid }, ct);
            var link = TechWayFitFolder.Str(quiz["link"]) ?? qid;
            var segments = link.Trim('/').Split('/');
            var file = segments.Length >= 2 ? $"{Slug(segments[^2])}-{Slug(segments[^1])}" : Slug(link);
            await File.WriteAllTextAsync(Path.Combine(quizDir, $"{file}.json"), quiz.ToJsonString(Pretty), ct);
        }
        var capped = quizzes.Count >= 50 ? " The quiz list stops at 50: check TechWayFit CMS for more." : "";
        return $"Exported {groups.Count} groups, {posts} posts and {quizzes.Count} quizzes to {Path.GetFullPath(outDir)}.{capped}";
    }

    private async Task WritePostAsync(string dir, string id, CancellationToken ct)
    {
        var blog = await client.CallAsync("get_blog", new JsonObject { ["id"] = id }, ct);
        var html = TechWayFitFolder.Str(blog["htmlContent"]) ?? "";
        blog.Remove("htmlContent");
        var slug = Slug(TechWayFitFolder.Str(blog["link"]) ?? id);
        await File.WriteAllTextAsync(Path.Combine(dir, $"{slug}.meta.json"), blog.ToJsonString(Pretty), ct);
        await File.WriteAllTextAsync(Path.Combine(dir, $"{slug}.html"), html, ct);
    }

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static List<JsonObject> Items(JsonObject result) => (result["items"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    /// <summary>The last segment of a link, safe as a file name.</summary>
    private static string Slug(string link)
    {
        var last = link.TrimEnd('/').Split('/').LastOrDefault(s => s.Length > 0) ?? "item";
        var safe = new string(last.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        return safe.Length == 0 ? "item" : safe;
    }
}
