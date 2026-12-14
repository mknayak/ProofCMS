using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Schema;

namespace ProofCMS.Services.Submissions;

/// <param name="ItemId">The item holding the form: a shared Form item, or the page when <paramref name="BlockId"/> names an inline Form block.</param>
/// <param name="PageUrl">Where it was sent from (the Referer), if known. Only the path is kept.</param>
public sealed record SubmitFormInput(string Site, string ItemId, string? BlockId, IReadOnlyDictionary<string, string> Values, string? PageUrl = null);

/// <summary>What the visitor's browser gets back. <see cref="NotFound"/>: no live form at that address.</summary>
public sealed record SubmitFormResult(bool Ok, string Message, IReadOnlyList<string> Problems, string? SubmissionId = null, bool NotFound = false);

/// <summary>
/// A visitor sends a published form (POST /forms/...; no sign-in). The answers are checked against the live version of the form,
/// stored, and sent to the site's webhooks as form.submitted. Drafts never take submissions: only what is live does.
/// </summary>
public sealed class SubmitForm(CmsContext ctx)
{
    public async Task<SubmitFormResult> ExecuteAsync(SubmitFormInput input, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await s.Sites.GetByKeyAsync(input.Site, ct);
        if (site is null) return Missing();
        var item = await s.Items.GetAsync(input.ItemId, ct);
        if (item is null || item.SiteId != site.Id || item.ArchivedAt is not null || item.LiveVersionId is null) return Missing();
        var version = await s.Versions.GetAsync(item.LiveVersionId, ct);
        if (version is null) return Missing();
        var fields = Json.ParseObject(version.Fields);

        JsonObject? form = null;
        string? title;
        if (input.BlockId is null)
        {
            if (item.Kind == ItemKind.Page) return Missing();
            var sv = await s.Schemas.GetVersionAsync(version.SchemaVersionId, ct);
            if (sv is not null && Forms.IsForm(SchemaDocument.Parse(sv.Json))) form = fields;
        }
        else if (item.Kind == ItemKind.Page && Zones.Find(fields, input.BlockId) is { } found && found.Block["inline"] is JsonObject inline)
        {
            var comp = await s.Schemas.GetByKeyAsync(site.Id, found.Block["type"]?.ToString() ?? "", ct);
            var cv = comp?.CurrentVersionId is null ? null : await s.Schemas.GetVersionAsync(comp.CurrentVersionId, ct);
            if (cv is not null && Forms.IsForm(SchemaDocument.Parse(cv.Json))) form = inline;
        }
        if (form is null) return Missing();
        title = form["title"]?.GetValueKind() == JsonValueKind.String ? form["title"]!.GetValue<string>() : null;
        var success = form["success_message"]?.GetValueKind() == JsonValueKind.String ? form["success_message"]!.GetValue<string>() : "Thank you. We've received your message.";

        // Spam trap filled in: answer as if it worked so the bot learns nothing, and keep nothing.
        if (input.Values.TryGetValue(Forms.HoneypotName, out var trap) && !string.IsNullOrWhiteSpace(trap))
            return new SubmitFormResult(true, success, []);

        var (answers, problems) = Forms.Accept(Forms.Fields(form), input.Values);
        if (answers is null) return new SubmitFormResult(false, "Please check the form.", problems);

        var submission = new FormSubmission
        {
            SiteId = site.Id, ItemId = item.Id, BlockId = input.BlockId, VersionId = version.Id,
            PageUrl = PagePath(input.PageUrl), Answers = answers.ToJsonString(), CreatedAt = ctx.Clock.UtcNow,
        };
        await s.FormSubmissions.AddAsync(submission, ct);
        await Webhooks.WebhookQueue.EnqueueAsync(s, ctx.Clock, site.Id, WebhookEvents.FormSubmitted, new JsonObject
        {
            ["submission_id"] = submission.Id, ["item_id"] = item.Id, ["block_id"] = input.BlockId, ["form_title"] = title,
            ["page_url"] = submission.PageUrl, ["answers"] = answers.DeepClone(),
        }, ct);
        await s.CommitAsync(ct);
        return new SubmitFormResult(true, success, [], submission.Id);
    }

    private static SubmitFormResult Missing() => new(false, "This form is not available.", [], NotFound: true);

    /// <summary>Keeps only the path of the page the form was sent from (no host, query or fragment), at most 300 characters.</summary>
    internal static string? PagePath(string? referer)
    {
        if (string.IsNullOrWhiteSpace(referer) || !Uri.TryCreate(referer, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return null;
        var path = u.AbsolutePath;
        return path.Length > 300 ? path[..300] : path;
    }
}

public sealed record FormSubmissionView(string Id, string ItemId, string? BlockId, string VersionId, string? PageUrl, JsonObject Answers, DateTimeOffset CreatedAt);

/// <summary>list_form_submissions: newest first, for one site, optionally one form. Approvers and Admins (the answers are personal data).</summary>
public sealed class ListFormSubmissions(CmsContext ctx)
{
    public async Task<IReadOnlyList<FormSubmissionView>> ExecuteAsync(CallerContext caller, string site, string? form = null, string? blockId = null,
        DateTimeOffset? since = null, int take = 50, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadFormSubmissions, ct);
        string? itemId = null;
        if (form is not null) itemId = (await Load.ItemAsync(s, caller, form, Permission.ReadFormSubmissions, ct, st.Key)).Id;
        var list = await s.FormSubmissions.QueryAsync(new FormSubmissionQuery(st.Id, itemId, blockId, since, Math.Clamp(take, 1, 500)), ct);
        await Audit.WriteAsync(s, ctx, caller, "list_form_submissions", $"Read {list.Count} form submission(s){(itemId is null ? "" : $" of {itemId}")}.", st.Id, itemId, ct: ct);
        await s.CommitAsync(ct);
        return list.Select(f => new FormSubmissionView(f.Id, f.ItemId, f.BlockId, f.VersionId, f.PageUrl, Json.ParseObject(f.Answers), f.CreatedAt)).ToList();
    }
}

/// <summary>delete_form_submissions: removes submissions for good (e.g. a person asked for their data to be erased). Audited.</summary>
public sealed class DeleteFormSubmissions(CmsContext ctx)
{
    public async Task<WriteResult<int>> ExecuteAsync(CallerContext caller, string site, IReadOnlyCollection<string> ids, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadFormSubmissions, ct);
        if (ids.Count == 0) throw CmsException.Invalid("No submission ids given.", "Pass the ids list_form_submissions shows.");
        var removed = await s.FormSubmissions.DeleteAsync(st.Id, ids.Distinct().ToList(), ct);
        var summary = $"Deleted {removed} form submission(s){(removed < ids.Count ? $"; {ids.Count - removed} id(s) were not found on {st.Key}" : "")}.";
        await Audit.WriteAsync(s, ctx, caller, "delete_form_submissions", summary, st.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<int>(summary, opts.DryRun, removed);
    }
}
