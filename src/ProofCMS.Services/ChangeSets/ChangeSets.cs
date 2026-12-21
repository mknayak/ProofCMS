using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Publishing;
using ProofCMS.Repository;
using ProofCMS.Services.Review;
using ProofCMS.Workflow;
using static ProofCMS.Services.Events;

namespace ProofCMS.Services.ChangeSets;

// ------------------------------------------------------------------------------------------------------------------
// "Change something everywhere": find a name, price or link in every page and shared item, change the places the author
// keeps, and send them for approval as one change set. A person approves or sends back the whole set (no AI publishing on
// its own), and it publishes in one job, so visitors never see half of it. No AI here: the change is the exact text given.
// ------------------------------------------------------------------------------------------------------------------

/// <summary>One place the text was found. Status: ready, draft (unsent edits would go with it) or in_review (can't change now).</summary>
public sealed record ChangePlace(string ItemId, string Path, string Name, string Kind, string? Url, string Where, string Before, string After, int Count,
    string Status, string? Note);

public sealed record FindResult(string Site, string Find, string Replace, int Places, IReadOnlyList<ChangePlace> Found, string Summary);

public sealed record ChangeSetView(string Id, string Site, string Title, string Find, string Replace, string? Note, string Status, string CreatedBy,
    string? CreatedByName, string? Agent, DateTimeOffset CreatedAt, IReadOnlyList<JsonObject> Changes, IReadOnlyList<JsonObject> LeftOut,
    IReadOnlyList<ChangeSetItem> Items, string? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionNote, string? PublishJobId, string Why);

public sealed record ChangeSetItem(string ItemId, string Path, string Name, string VersionId, int VersionNo, string State, int Approvals, int RequiredApprovals);

public static class ChangeText
{
    /// <summary>Keys whose values are ids, types or references, never words a reader sees.</summary>
    private static readonly HashSet<string> Skip = ["id", "type", "variant", "ref", "item", "item_id", "itemId", "schema", "$ref", "block_id", "media", "src", "href"];

    public static int Count(string text, string find, string replace, StringComparison cmp)
    {
        var n = 0;
        for (var i = text.IndexOf(find, cmp); i >= 0; i = text.IndexOf(find, i + find.Length, cmp))
            if (!AlreadyDone(text, i, find, replace, cmp)) n++;
        return n;
    }

    /// <summary>Where the new text starts with the old one ("AI for .NET" to "AI for .NET Developers"), places already changed stay as they are.</summary>
    private static bool AlreadyDone(string text, int at, string find, string replace, StringComparison cmp)
    {
        var lead = replace.IndexOf(find, cmp);
        if (lead < 0) return false;
        var start = at - lead;
        return start >= 0 && start + replace.Length <= text.Length && string.Compare(text, start, replace, 0, replace.Length, cmp) == 0;
    }

    public static string Apply(string text, string find, string replace, StringComparison cmp)
    {
        var sb = new StringBuilder();
        var last = 0;
        for (var i = text.IndexOf(find, cmp); i >= 0; i = text.IndexOf(find, i + find.Length, cmp))
        {
            if (AlreadyDone(text, i, find, replace, cmp)) continue;
            sb.Append(text, last, i - last).Append(replace);
            last = i + find.Length;
        }
        return sb.Append(text, last, text.Length - last).ToString();
    }

    /// <summary>Every readable string in the fields, with a path a person can follow ("main › block 2 › heading").</summary>
    public static IEnumerable<(string Where, JsonValue Value, string Text)> Strings(JsonNode? node, string where = "")
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o.ToList())
                {
                    if (Skip.Contains(k)) continue;
                    var label = k is "zones" or "data" or "inline" ? where : Join(where, k.Replace('_', ' '));
                    foreach (var x in Strings(v, label)) yield return x;
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    foreach (var x in Strings(a[i], Join(where, $"{(where.Length == 0 ? "item" : "block")} {i + 1}"))) yield return x;
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                yield return (where.Length == 0 ? "text" : where, v, s);
                break;
        }
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : $"{a} › {b}";

    public static string Snippet(string text, string find, StringComparison cmp, int around = 50)
    {
        var i = text.IndexOf(find, cmp);
        if (i < 0) return text.Length > 2 * around ? text[..(2 * around)] + "…" : text;
        var start = Math.Max(0, i - around);
        var end = Math.Min(text.Length, i + find.Length + around);
        return (start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "");
    }

    public static void ReplaceAll(JsonNode? node, string find, string replace, StringComparison cmp)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o.ToList())
                {
                    if (Skip.Contains(k)) continue;
                    if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) { if (Count(s, find, replace, cmp) > 0) o[k] = Apply(s, find, replace, cmp); }
                    else ReplaceAll(v, find, replace, cmp);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue jv && jv.TryGetValue<string>(out var s)) { if (Count(s, find, replace, cmp) > 0) a[i] = Apply(s, find, replace, cmp); }
                    else ReplaceAll(a[i], find, replace, cmp);
                }
                break;
        }
    }
}

/// <summary>find_everywhere: every page and shared item on a site where the text appears, with the change each would get.</summary>
public sealed class FindEverywhere(CmsContext ctx)
{
    public const int MaxPlaces = 500;

    public async Task<FindResult> ExecuteAsync(CallerContext caller, string site, string find, string replace, bool matchCase = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(find) || find.Trim().Length < 2) throw CmsException.Invalid("Say what to look for: at least two characters.");
        if (replace is null) throw CmsException.Invalid("Say what it should become.");
        if (find == replace) throw CmsException.Invalid("The new text is the same as the old.");
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.EditContent, ct);
        var places = await PlacesAsync(s, caller, st, find, replace, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase, ct);
        var ready = places.Count(p => p.Status != "in_review");
        var summary = places.Count == 0 ? $"\"{find}\" isn't on any page or shared item on {st.Key}."
            : $"Found \"{find}\" in {places.Count} place{(places.Count == 1 ? "" : "s")} on {st.Key}" +
              (ready < places.Count ? $"; {places.Count - ready} can't change now because {(places.Count - ready == 1 ? "it is" : "they are")} waiting for approval." : ".");
        return new FindResult(st.Key, find, replace, places.Count, places, summary);
    }

    internal static async Task<List<ChangePlace>> PlacesAsync(IStoreSession s, CallerContext caller, Site st, string find, string replace, StringComparison cmp,
        CancellationToken ct, IReadOnlySet<string>? only = null)
    {
        var places = new List<ChangePlace>();
        foreach (var item in (await s.Items.ListDescendantsAsync(st.Id, "", ct)).OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            if (item.Kind == ItemKind.Folder || item.ArchivedAt is not null || item.LatestVersionId is null) continue;
            if (only is not null && !only.Contains(item.Id)) continue;
            var v = await s.Versions.GetAsync(item.LatestVersionId, ct);
            if (v is null) continue;
            var hits = new List<(string Where, string Text)>();
            foreach (var (where, _, text) in ChangeText.Strings(Json.ParseObject(v.Fields)))
                if (ChangeText.Count(text, find, replace, cmp) > 0) hits.Add((where, text));
            var meta = PageMeta.Parse(v.Meta);
            if (meta.Title is { } t && ChangeText.Count(t, find, replace, cmp) > 0) hits.Add(("page title", t));
            if (meta.Description is { } d && ChangeText.Count(d, find, replace, cmp) > 0) hits.Add(("search description", d));
            foreach (var (where, _, text) in ChangeText.Strings(meta.Seo, "search"))
                if (ChangeText.Count(text, find, replace, cmp) > 0) hits.Add((where, text));
            if (hits.Count == 0) continue;
            var (status, note) = v.State switch
            {
                VersionState.PendingApproval or VersionState.InReview or VersionState.Approved => ("in_review", "Waiting for approval, so it can't change now."),
                VersionState.Draft when item.LiveVersionId is not null => ("draft", $"Has unsent edits{(v.CreatedBy == caller.UserId ? " of yours" : "")}; they would go with the change set."),
                _ => ("ready", (string?)null),
            };
            var first = hits[0];
            places.Add(new ChangePlace(item.Id, item.Path, item.Name, Shape.Enum(item.Kind), Paths.TreePathToUrl(item.Path) ?? meta.Url,
                string.Join("; ", hits.Select(h => h.Where).Distinct().Take(4)), ChangeText.Snippet(first.Text, find, cmp),
                ChangeText.Snippet(ChangeText.Apply(first.Text, find, replace, cmp), replace, cmp), hits.Sum(h => ChangeText.Count(h.Text, find, replace, cmp)), status, note));
            if (places.Count >= MaxPlaces) break;
        }
        return places;
    }
}

public sealed record ChangeSetInput(string Site, string Find, string Replace, IReadOnlyList<string> Items, string? Title = null, string? Note = null,
    IReadOnlyDictionary<string, string>? LeftOut = null, bool MatchCase = true);

/// <summary>create_change_set: changes the text in the items kept, and sends them for approval as one set, straight to a person.</summary>
public sealed class CreateChangeSet(CmsContext ctx)
{
    public async Task<WriteResult<ChangeSetView>> ExecuteAsync(CallerContext caller, ChangeSetInput input, WriteOptions opts, CancellationToken ct = default)
    {
        var (result, live) = await CreateAsync(caller, input, opts, ct);
        if (live is null) return result;
        // Lite: write the site now the store session is closed, as publish does, and record the job on the set.
        var job = await ctx.Publisher.PublishAsync(new PublishRequest(live.SiteId, live.ItemIds, false, caller.UserId) { VersionIds = live.VersionIds }, ct);
        await Proof.ProofRecorder.RecordJobAsync(ctx, job, ct: ct);
        await using var s = await ctx.Store.OpenAsync(ct);
        var set = (await s.ChangeSets.GetAsync(live.Id, ct))!;
        set.PublishJobId = job.Id;
        await s.ChangeSets.UpdateAsync(set, ct);
        await s.CommitAsync(ct);
        var st = (await s.Sites.GetAsync(set.SiteId, ct))!;
        var summary = result.Summary + (job.Status == PublishJobStatus.Succeeded ? "" : $" Writing the site failed: {job.Error}. Run publish again to retry.");
        return new WriteResult<ChangeSetView>(summary, false, await ChangeSetViews.ShapeAsync(ctx, s, set, st, ct));
    }

    private async Task<(WriteResult<ChangeSetView>, ContentChangeSet?)> CreateAsync(CallerContext caller, ChangeSetInput input, WriteOptions opts, CancellationToken ct)
    {
        if (input.Items.Count == 0) throw CmsException.Invalid("Keep at least one place.", "find_everywhere lists them.");
        var cmp = input.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, input.Site, Permission.SubmitForApproval, ct);
        caller.Require(st.Id, Permission.EditContent);
        var wanted = input.Items.ToHashSet();
        var places = await FindEverywhere.PlacesAsync(s, caller, st, input.Find, input.Replace, cmp, ct, wanted);
        var missing = wanted.Except(places.Select(p => p.ItemId)).ToList();
        if (missing.Count > 0)
            throw CmsException.Conflict($"{missing.Count} of the places no longer has \"{input.Find}\".", "Run find_everywhere again and pick from what it finds.");
        if (places.FirstOrDefault(p => p.Status == "in_review") is { } busy)
            throw CmsException.Conflict($"{busy.Path} is waiting for approval, so it can't go in a change set now.", "Leave it out, or wait until it's decided.");

        var writer = new ContentWriter(ctx, s);
        var changes = new JsonArray();
        var versions = new List<(Item Item, ItemVersion Version)>();
        foreach (var p in places)
        {
            var item = await s.Items.GetAsync(p.ItemId, ct) ?? throw CmsException.NotFound("Item", p.ItemId);
            var r = await writer.EditAsync(caller, item, "change_set", (fields, meta) =>
            {
                ChangeText.ReplaceAll(fields, input.Find, input.Replace, cmp);
                var seo = meta.Seo?.DeepClone() as JsonObject;
                ChangeText.ReplaceAll(seo, input.Find, input.Replace, cmp);
                string? Fix(string? t) => t is null || ChangeText.Count(t, input.Find, input.Replace, cmp) == 0 ? t : ChangeText.Apply(t, input.Find, input.Replace, cmp);
                var title = Fix(meta.Title);
                if (item.Kind == ItemKind.Page && title is not null && title != meta.Title) item.Name = title;
                return (fields, meta with { Title = title, Description = Fix(meta.Description), Seo = seo }, $"Changed \"{input.Find}\" to \"{input.Replace}\" on {item.Path} (change set).");
            }, opts, ct, commit: false);
            var version = await s.Versions.GetAsync(r.Data.Id, ct) ?? throw CmsException.NotFound("Version", r.Data.Id);
            versions.Add((item, version));
            changes.Add(new JsonObject
            {
                ["item_id"] = item.Id, ["path"] = item.Path, ["name"] = item.Name, ["url"] = p.Url, ["where"] = p.Where, ["before"] = p.Before, ["after"] = p.After,
                ["count"] = p.Count, ["note"] = p.Note,
            });
        }

        // Each draft passes the same gate as a submission, then goes straight to a person: a set is never published by AI on its own.
        var set = new ContentChangeSet
        {
            SiteId = st.Id, Title = string.IsNullOrWhiteSpace(input.Title) ? $"Change \"{input.Find}\" to \"{input.Replace}\"" : input.Title.Trim(),
            Find = input.Find, Replace = input.Replace, Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim(),
            ItemIds = versions.Select(v => v.Item.Id).ToArray(), VersionIds = versions.Select(v => v.Version.Id).ToArray(),
            Changes = changes.ToJsonString(), CreatedBy = caller.UserId, Agent = caller.Agent, CreatedAt = ctx.Clock.UtcNow,
            LeftOut = new JsonArray((input.LeftOut ?? new Dictionary<string, string>()).Select(kv => (JsonNode)new JsonObject { ["item_id"] = kv.Key, ["why"] = kv.Value }).ToArray()).ToJsonString(),
        };
        // Lite: no approval step, so the set goes live now, in one publish.
        var lite = Editions.Of(st.Settings) == Edition.Lite;
        foreach (var (item, version) in versions)
        {
            var findings = await DraftChecks.RunAsync(ctx, s, caller, item, version, strict: false, ct);
            var errors = findings.Where(f => f.Severity == Severity.Error && f.Check is "schema" or "seo").ToList();
            if (errors.Count > 0)
                throw CmsException.Invalid($"{item.Path}: {errors.Count} problem(s) must be fixed before the set can go.", "Leave that place out, or fix it first.",
                    errors.Select(e => $"{e.Path}: {e.Message}").ToList());
            var evt = VersionWorkflow.Apply(version, lite ? WorkflowAction.PublishOnSubmit : WorkflowAction.Submit, caller.UserId, caller.Agent, $"Change set: {set.Title}", ctx.Clock.UtcNow).By(caller);
            version.SubmittedBy = caller.UserId;
            version.SubmitNote = $"Change set: {set.Title}";
            if (lite) version.ApprovedBy = caller.UserId;
            await s.Versions.UpdateAsync(version, ct);
            await s.Versions.AddEventAsync(evt, ct);
            if (lite) await PublishFlow.MakeLiveAsync(ctx, s, caller, item, version, WorkflowAction.Publish, $"Change set: {set.Title} (Lite edition)", ct);
            await DraftChecks.RecordAsync(ctx, s, version, "submit", findings, ct);
            await s.Outbox.EnqueueAsync(OutboxKinds.VersionStateChanged, JsonSerializer.Serialize(new { version_id = version.Id, item_id = item.Id, site_id = item.SiteId }), ct);
            await Webhooks.WebhookQueue.EnqueueAsync(s, ctx.Clock, item.SiteId, WebhookEvents.VersionSubmitted, VersionEvent(item, version), ct);
        }
        if (lite)
        {
            set.Status = ChangeSetStatus.Published;
            set.DecidedBy = caller.UserId;
            set.DecidedAt = ctx.Clock.UtcNow;
        }
        await s.ChangeSets.AddAsync(set, ct);
        var summary = lite
            ? $"Published \"{set.Title}\" as one change set: {versions.Count} item{(versions.Count == 1 ? "" : "s")} (Lite edition: no approval step)."
            : $"Sent \"{set.Title}\" for approval as one change set: {versions.Count} item{(versions.Count == 1 ? "" : "s")}. A person approves or sends back the whole set, and it publishes in one go.";
        await Audit.WriteAsync(s, ctx, caller, "create_change_set", summary, st.Id, ct: ct);
        var view = new WriteResult<ChangeSetView>(summary, opts.DryRun, await ChangeSetViews.ShapeAsync(ctx, s, set, st, ct));
        if (opts.DryRun) return (view, null);
        await s.CommitAsync(ct);
        return (view, lite ? set : null);
    }
}

internal static class ChangeSetViews
{
    public static async Task<ChangeSetView> ShapeAsync(CmsContext ctx, IStoreSession s, ContentChangeSet set, Site st, CancellationToken ct)
    {
        var items = new List<ChangeSetItem>();
        var shared = 0;
        foreach (var vid in set.VersionIds)
        {
            var v = await s.Versions.GetAsync(vid, ct);
            if (v is null) continue;
            var item = await s.Items.GetAsync(v.ItemId, ct);
            if (item is null) continue;
            if (item.Kind != ItemKind.Page) shared++;
            var (required, _) = await WorkflowRouting.RequiredApprovalsAsync(ctx, s, item, v, ct);
            var so = v.State == VersionState.PendingApproval ? WorkflowRouting.ApprovalsSoFar(await s.Versions.ListEventsAsync(v.Id, ct)).Count
                : v.State is VersionState.Approved or VersionState.Published ? required : 0;
            items.Add(new ChangeSetItem(item.Id, item.Path, item.Name, v.Id, v.VersionNo, Shape.State(v.State), so, required));
        }
        var who = (await s.Identity.GetUserAsync(set.CreatedBy, ct))?.Name;
        var why = (items.Count == 1 ? "A change set goes to a person, not to AI review" : $"Changes in {items.Count} items go to a person as one set") + (shared > 0 ? $", including {shared} shared item{(shared == 1 ? "" : "s")} that other pages use" : "") +
                  (items.Any(i => i.RequiredApprovals > 1) ? $"; {items.Max(i => i.RequiredApprovals)} people must approve because of {string.Join(", ", items.Where(i => i.RequiredApprovals > 1).Select(i => i.Path).Take(3))}" : "") + ".";
        return new ChangeSetView(set.Id, st.Key, set.Title, set.Find, set.Replace, set.Note, Shape.Enum(set.Status), set.CreatedBy, who, set.Agent, set.CreatedAt,
            (JsonNode.Parse(set.Changes) as JsonArray ?? []).OfType<JsonObject>().ToList(), (JsonNode.Parse(set.LeftOut) as JsonArray ?? []).OfType<JsonObject>().ToList(),
            items, set.DecidedBy, set.DecidedAt, set.DecisionNote, set.PublishJobId, why);
    }
}

/// <summary>change_sets: a site's change sets (pending first), or one set in full.</summary>
public sealed class ChangeSetQueries(CmsContext ctx)
{
    public async Task<IReadOnlyList<ChangeSetView>> ListAsync(CallerContext caller, string site, string? status = null, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadDrafts, ct);
        ChangeSetStatus? want = status switch
        {
            null or "" or "all" => null,
            "pending" => ChangeSetStatus.Pending, "published" => ChangeSetStatus.Published, "sent_back" => ChangeSetStatus.SentBack, "withdrawn" => ChangeSetStatus.Withdrawn,
            _ => throw CmsException.Invalid($"Unknown status '{status}'.", "pending, published, sent_back, withdrawn or all."),
        };
        var list = new List<ChangeSetView>();
        foreach (var set in await s.ChangeSets.ListAsync(st.Id, want, 50, ct)) list.Add(await ChangeSetViews.ShapeAsync(ctx, s, set, st, ct));
        return list;
    }

    public async Task<ChangeSetView> GetAsync(CallerContext caller, string id, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var set = await s.ChangeSets.GetAsync(id, ct) ?? throw CmsException.NotFound("Change set", id);
        var st = await s.Sites.GetAsync(set.SiteId, ct) ?? throw CmsException.NotFound("Site", set.SiteId);
        caller.Require(st.Id, Permission.ReadDrafts);
        return await ChangeSetViews.ShapeAsync(ctx, s, set, st, ct);
    }
}

/// <summary>Approve, send back or withdraw a change set: always the whole set.</summary>
public sealed class DecideChangeSet(CmsContext ctx)
{
    public async Task<WriteResult<ChangeSetView>> ExecuteAsync(CallerContext caller, string id, string action, string? note, WriteOptions opts, CancellationToken ct = default)
    {
        ContentChangeSet set;
        Site st;
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            set = await s.ChangeSets.GetAsync(id, ct) ?? throw CmsException.NotFound("Change set", id);
            st = await s.Sites.GetAsync(set.SiteId, ct) ?? throw CmsException.NotFound("Site", set.SiteId);
        }
        if (set.Status != ChangeSetStatus.Pending) throw CmsException.Conflict($"\"{set.Title}\" is already {Shape.Enum(set.Status).Replace('_', ' ')}.");
        string summary;
        switch (action)
        {
            case "approve":
            {
                caller.Require(st.Id, Permission.Approve);
                if (opts.DryRun) throw CmsException.Invalid("A change set has no dry run.", "Read it with change_sets id first.");
                var waiting = new List<string>();
                foreach (var vid in set.VersionIds)
                {
                    await using (var s = await ctx.Store.OpenAsync(ct))
                    {
                        var v = await s.Versions.GetAsync(vid, ct);
                        if (v is null || v.State != VersionState.PendingApproval) continue; // already approved earlier, by this or another person
                    }
                    var r = await new Approve(ctx).ExecuteAsync(caller, new ApproveInput(vid, note) { ChangeSet = set.Id }, opts, ct);
                    if (r.Data.Approvals < r.Data.RequiredApprovals) waiting.Add(r.Data.Version.Id);
                }
                var states = new List<VersionState>();
                await using (var s1 = await ctx.Store.OpenAsync(ct))
                    foreach (var vid in set.VersionIds) states.Add((await s1.Versions.GetAsync(vid, ct))?.State ?? VersionState.Draft);
                if (states.All(x => x == VersionState.Approved))
                {
                    var outcome = (await new Publish(ctx).ExecuteAsync(caller, new PublishInput(set.VersionIds, st.Key), opts, ct)).Data;
                    await using var s3 = await ctx.Store.OpenAsync(ct);
                    set = (await s3.ChangeSets.GetAsync(set.Id, ct))!;
                    set.Status = ChangeSetStatus.Published;
                    set.DecidedBy = caller.UserId;
                    set.DecidedAt = ctx.Clock.UtcNow;
                    set.DecisionNote = note;
                    set.PublishJobId = outcome.JobId;
                    await s3.ChangeSets.UpdateAsync(set, ct);
                    summary = $"Approved and published \"{set.Title}\": {set.VersionIds.Length} items in one publish. {outcome.Summary}";
                    await Audit.WriteAsync(s3, ctx, caller, "approve_change_set", summary, st.Id, ct: ct);
                    await s3.CommitAsync(ct);
                    return new WriteResult<ChangeSetView>(summary, false, await ChangeSetViews.ShapeAsync(ctx, s3, set, st, ct));
                }
                await using var s2 = await ctx.Store.OpenAsync(ct);
                summary = $"Your approval of \"{set.Title}\" is recorded. It publishes once {(waiting.Count == 1 ? "one more item has" : "more items have")} the approvals its rules need.";
                await Audit.WriteAsync(s2, ctx, caller, "approve_change_set", summary, st.Id, ct: ct);
                await s2.CommitAsync(ct);
                return new WriteResult<ChangeSetView>(summary, false, await ChangeSetViews.ShapeAsync(ctx, s2, set, st, ct));
            }
            case "send_back":
            {
                caller.Require(st.Id, Permission.Approve);
                if (string.IsNullOrWhiteSpace(note)) throw CmsException.Invalid("Say what should change, so the author can act on it.");
                foreach (var vid in set.VersionIds)
                    await new Reject(ctx).ExecuteAsync(caller, new RejectInput(vid, $"Change set \"{set.Title}\" sent back: {note.Trim()}") { ChangeSet = set.Id }, opts, ct);
                summary = $"Sent back \"{set.Title}\": {note.Trim()}";
                break;
            }
            case "withdraw":
            {
                if (set.CreatedBy != caller.UserId) caller.Require(st.Id, Permission.Approve);
                foreach (var vid in set.VersionIds)
                    await new Authoring.WithdrawSubmission(ctx).ExecuteAsync(caller, vid, opts, st.Key, ct, changeSet: set.Id);
                summary = $"Withdrew \"{set.Title}\"; {(set.VersionIds.Length == 1 ? "its item is a draft" : $"its {set.VersionIds.Length} items are drafts")} again.";
                break;
            }
            default:
                throw CmsException.Invalid($"Unknown action '{action}'.", "approve, send_back or withdraw.");
        }
        await using var s4 = await ctx.Store.OpenAsync(ct);
        set = (await s4.ChangeSets.GetAsync(set.Id, ct))!;
        set.Status = action == "send_back" ? ChangeSetStatus.SentBack : ChangeSetStatus.Withdrawn;
        set.DecidedBy = caller.UserId;
        set.DecidedAt = ctx.Clock.UtcNow;
        set.DecisionNote = note;
        await s4.ChangeSets.UpdateAsync(set, ct);
        await Audit.WriteAsync(s4, ctx, caller, action == "send_back" ? "send_back_change_set" : "withdraw_change_set", summary, st.Id, ct: ct);
        if (!opts.DryRun) await s4.CommitAsync(ct);
        return new WriteResult<ChangeSetView>(summary, opts.DryRun, await ChangeSetViews.ShapeAsync(ctx, s4, set, st, ct));
    }
}
