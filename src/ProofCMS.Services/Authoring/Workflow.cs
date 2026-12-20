using static ProofCMS.Services.Events;
using System.Text.Json;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Publishing;
using ProofCMS.Repository;
using ProofCMS.Workflow;

namespace ProofCMS.Services.Authoring;

public sealed record CheckResult(string ItemId, string VersionId, int Errors, int Warnings, IReadOnlyList<CheckFinding> Findings);

/// <summary>check_draft: runs the same checks an approver will see (schema, links, SEO, accessibility, policy).</summary>
public sealed class CheckDraft(CmsContext ctx)
{
    public async Task<CheckResult> ExecuteAsync(CallerContext caller, string itemOrVersion, string? site = null, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var (item, version) = await Load.TargetAsync(s, caller, itemOrVersion, Permission.ReadDrafts, i => i.LatestVersionId, ct, site);
        var findings = await DraftChecks.RunAsync(ctx, s, caller, item, version, strict: false, ct);
        return new CheckResult(item.Id, version.Id, findings.Count(f => f.Severity == Severity.Error), findings.Count(f => f.Severity == Severity.Warning), findings);
    }
}

public sealed record SubmitInput(string Item, string? Note = null, DateTimeOffset? PublishAt = null, DateTimeOffset? UnpublishAt = null, string? Site = null);

/// <summary>submit_for_approval: moves a draft to pending approval. Schema errors block submission; warnings travel with it.</summary>
public sealed class SubmitForApproval(CmsContext ctx)
{
    public Task<WriteResult<CheckResult>> ExecuteAsync(CallerContext caller, SubmitInput input, WriteOptions opts, CancellationToken ct = default) =>
        ExecuteAsync(caller, input, opts, allowAgentReview: true, ct);

    /// <summary>Bootstrap seeds demo content through the plain approval path (nothing to review yet, and no model may be configured).</summary>
    internal async Task<WriteResult<CheckResult>> ExecuteAsync(CallerContext caller, SubmitInput input, WriteOptions opts, bool allowAgentReview, CancellationToken ct)
    {
        var (result, liteLive) = await SubmitAsync(caller, input, opts, allowAgentReview, ct);
        if (liteLive is not { } v) return result;
        // Lite: the change is live in the store; write the site now the store session is closed, as publish does.
        var job = await ctx.Publisher.PublishAsync(new PublishRequest(v.SiteId, [v.ItemId], false, caller.UserId) { VersionIds = [v.Id] }, ct);
        await Proof.ProofRecorder.RecordJobAsync(ctx, job, ct: ct);
        return job.Status == PublishJobStatus.Succeeded ? result
            : result with { Summary = result.Summary + $" Writing the site failed: {job.Error}. Run publish again to retry." };
    }

    private async Task<(WriteResult<CheckResult> Result, ItemVersion? LiteLive)> SubmitAsync(CallerContext caller, SubmitInput input, WriteOptions opts, bool allowAgentReview, CancellationToken ct)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var (item, version) = await Load.TargetAsync(s, caller, input.Item, Permission.SubmitForApproval, i => i.LatestVersionId, ct, input.Site);
        if (version.State != VersionState.Draft)
            throw CmsException.Conflict($"Version v{version.VersionNo} is {VersionWorkflow.Describe(version.State)}, not a draft.", "Edit the item to start a new draft.");
        if (input.PublishAt is { } pa && input.UnpublishAt is { } ua && ua <= pa)
            throw CmsException.Invalid("unpublish_at must be after publish_at.");

        var findings = await DraftChecks.RunAsync(ctx, s, caller, item, version, strict: false, ct);
        var errors = findings.Where(f => f.Severity == Severity.Error && f.Check is "schema" or "seo").ToList();
        if (errors.Count > 0)
            throw CmsException.Invalid($"{errors.Count} problem(s) must be fixed before submitting.", "Fix them with update_draft or set_seo, then submit again.",
                errors.Select(e => $"{e.Path}: {e.Message}").ToList());

        // Agent review: AI agents score the draft against its brief and the site's standards before any person sees it.
        var site = await s.Sites.GetAsync(item.SiteId, ct) ?? throw CmsException.NotFound("Site", item.SiteId);
        if (Editions.Of(site.Settings) == Edition.Lite)
            return await SubmitOnLiteAsync(s, caller, input, opts, item, version, site, findings, allowAgentReview, ct);
        var review = allowAgentReview && ctx.ReviewPolicyFor(site).Enabled;
        if (review && Review.ContentBrief.Parse(version.Brief).MissingForReview() is { Count: > 0 } missing)
            throw CmsException.Invalid("AI review scores the draft against its brief, and the brief is incomplete.",
                "Ask the author what this is for, save it with set_brief (purpose, key points, audience, call to action, sources), then submit again.", missing);

        var evt = VersionWorkflow.Apply(version, review ? WorkflowAction.StartReview : WorkflowAction.Submit, caller.UserId, caller.Agent, input.Note, ctx.Clock.UtcNow).By(caller);
        version.SubmittedBy = caller.UserId;
        version.SubmitNote = input.Note;
        version.PublishAt = input.PublishAt?.ToUniversalTime();
        version.UnpublishAt = input.UnpublishAt?.ToUniversalTime();
        await s.Versions.UpdateAsync(version, ct);
        await s.Versions.AddEventAsync(evt, ct);
        await DraftChecks.RecordAsync(ctx, s, version, "submit", findings, ct); // gate: checks run on every submission
        await s.Outbox.EnqueueAsync(OutboxKinds.VersionStateChanged, JsonSerializer.Serialize(new { version_id = version.Id, item_id = item.Id, site_id = item.SiteId }), ct);

        var warn = findings.Count(f => f.Severity != Severity.Info);
        var summary = review
            ? $"Submitted v{version.VersionNo} of {item.Path}. AI agents are reviewing it now (intent, then brand, policy and UI); get_review shows the result."
            : $"Submitted v{version.VersionNo} of {item.Path} for approval" + (warn > 0 ? $" with {warn} finding(s) for the approver." : ".");
        await Audit.WriteAsync(s, ctx, caller, "submit_for_approval", summary, item.SiteId, item.Id, version.Id, ct: ct);
        await Webhooks.WebhookQueue.EnqueueAsync(s, ctx.Clock, item.SiteId, WebhookEvents.VersionSubmitted, VersionEvent(item, version), ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return (new WriteResult<CheckResult>(summary, opts.DryRun,
            new CheckResult(item.Id, version.Id, findings.Count(f => f.Severity == Severity.Error), findings.Count(f => f.Severity == Severity.Warning), findings)), null);
    }

    /// <summary>
    /// Lite edition: the change goes live when it is submitted. When AI review is on, a model is connected and the brief is complete,
    /// the AI Agent scores it first as advice and then publishes it whatever the score; otherwise it publishes now. Nobody approves:
    /// that is the point of Lite, and the review record and proof record say so.
    /// </summary>
    private async Task<(WriteResult<CheckResult>, ItemVersion?)> SubmitOnLiteAsync(IStoreSession s, CallerContext caller, SubmitInput input, WriteOptions opts,
        Item item, ItemVersion version, Site site, IReadOnlyList<CheckFinding> findings, bool allowAgentReview, CancellationToken ct)
    {
        var now = ctx.Clock.UtcNow;
        var brief = Review.ContentBrief.Parse(version.Brief);
        if (brief.EmbargoUntil is { } emb && emb > now && (input.PublishAt is null || input.PublishAt < emb))
            throw CmsException.Invalid($"The brief embargoes this until {emb:u}, and on Lite it would publish as soon as you submit.",
                $"Submit again with publish_at {emb:u} or later.");
        if (brief.ExpiresAt is { } exp && exp <= now)
            throw CmsException.Invalid($"The brief says this content expired at {exp:u}.", "Update the brief's expiry or the content, then submit again.");

        string? skipped = !allowAgentReview ? "seeded content"
            : !ctx.ReviewPolicyFor(site).Enabled ? "AI review is off for this site"
            : !Review.ReviewModels.IsConnected(ctx.ReviewModel) ? "no AI model is connected"
            : brief.MissingForReview() is { Count: > 0 } ? "the brief is incomplete, and AI advice scores the draft against it"
            : null;
        var advice = skipped is null;

        var action = advice ? WorkflowAction.StartReview : WorkflowAction.PublishOnSubmit;
        var evt = VersionWorkflow.Apply(version, action, caller.UserId, caller.Agent,
            input.Note ?? (advice ? null : "published on submit (Lite edition)"), now).By(caller);
        version.SubmittedBy = caller.UserId;
        version.SubmitNote = input.Note;
        version.PublishAt = input.PublishAt?.ToUniversalTime();
        version.UnpublishAt = input.UnpublishAt?.ToUniversalTime();
        if (!advice) version.ApprovedBy = caller.UserId;
        await s.Versions.UpdateAsync(version, ct);
        await s.Versions.AddEventAsync(evt, ct);
        await DraftChecks.RecordAsync(ctx, s, version, "submit", findings, ct);
        await s.Outbox.EnqueueAsync(OutboxKinds.VersionStateChanged, JsonSerializer.Serialize(new { version_id = version.Id, item_id = item.Id, site_id = item.SiteId }), ct);

        var publishNow = !advice && (version.PublishAt is null || version.PublishAt <= now);
        if (publishNow)
            await Review.PublishFlow.MakeLiveAsync(ctx, s, caller, item, version, WorkflowAction.Publish, "published on submit (Lite edition)", ct);

        var summary = advice
            ? $"Submitted v{version.VersionNo} of {item.Path} on the Lite edition. The AI Agent scores it as advice, then publishes it; get_review shows the advice."
            : publishNow
                ? $"Published v{version.VersionNo} of {item.Path} (Lite edition: no approval step; AI advice skipped because {skipped})."
                : $"Scheduled v{version.VersionNo} of {item.Path} to publish at {version.PublishAt:u} (Lite edition: no approval step).";
        await Audit.WriteAsync(s, ctx, caller, "submit_for_approval", summary, item.SiteId, item.Id, version.Id, ct: ct);
        await Webhooks.WebhookQueue.EnqueueAsync(s, ctx.Clock, item.SiteId, WebhookEvents.VersionSubmitted, VersionEvent(item, version), ct);
        var result = new CheckResult(item.Id, version.Id, findings.Count(f => f.Severity == Severity.Error), findings.Count(f => f.Severity == Severity.Warning), findings);
        if (opts.DryRun) return (new WriteResult<CheckResult>(summary.Replace("Published", "Would publish").Replace("Submitted", "Would submit"), true, result), null);
        await s.CommitAsync(ct);
        return (new WriteResult<CheckResult>(summary, false, result), publishNow ? version : null);
    }
}

/// <summary>withdraw_submission: pulls a pending submission back to draft.</summary>
public sealed class WithdrawSubmission(CmsContext ctx)
{
    public async Task<WriteResult<VersionSummary>> ExecuteAsync(CallerContext caller, string itemOrVersion, WriteOptions opts, string? site = null, CancellationToken ct = default,
        string? changeSet = null)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var (item, version) = await Load.TargetAsync(s, caller, itemOrVersion, Permission.SubmitForApproval, i => i.LatestVersionId, ct, site);
        await Review.ChangeSetGuard.EnsureNotInSetAsync(s, version, changeSet, "be withdrawn", ct);
        var evt = VersionWorkflow.Apply(version, WorkflowAction.Withdraw, caller.UserId, caller.Agent, "withdrawn", ctx.Clock.UtcNow).By(caller);
        await s.Versions.UpdateAsync(version, ct);
        await s.Versions.AddEventAsync(evt, ct);
        var summary = $"Withdrew v{version.VersionNo} of {item.Path}; it is a draft again.";
        await Audit.WriteAsync(s, ctx, caller, "withdraw_submission", summary, item.SiteId, item.Id, version.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<VersionSummary>(summary, opts.DryRun, Shape.Version(version));
    }
}

public sealed record RequestSchemaInput(string Site, string Summary, string? Detail = null);

/// <summary>request_schema: authors never get schemas created for them; they file a request to the site's developers.</summary>
public sealed class RequestSchema(CmsContext ctx)
{
    public async Task<WriteResult<SchemaRequest>> ExecuteAsync(CallerContext caller, RequestSchemaInput input, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, input.Site, Permission.RequestSchema, ct);
        var req = new SchemaRequest { SiteId = site.Id, RequestedBy = caller.UserId, Summary = input.Summary.Trim(), Detail = input.Detail, CreatedAt = ctx.Clock.UtcNow };
        await s.SchemaRequests.AddAsync(req, ct);
        var summary = $"Filed schema request {req.Id}: {req.Summary}";
        await Audit.WriteAsync(s, ctx, caller, "request_schema", summary, site.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<SchemaRequest>(summary, opts.DryRun, req);
    }
}

public sealed record WorkEntry(ItemSummary Item, VersionSummary Version, IReadOnlyList<string> Comments);
public sealed record MyWorkResult(IReadOnlyList<WorkEntry> Drafts, IReadOnlyList<WorkEntry> Pending, IReadOnlyList<WorkEntry> Rejected,
    IReadOnlyList<WorkEntry>? InReview = null, IReadOnlyList<WorkEntry>? ReturnedByAgent = null);

/// <summary>my_work: the author's drafts, pending submissions, rejections and drafts returned by the AI Agent, with comments.</summary>
public sealed class MyWork(CmsContext ctx)
{
    public async Task<MyWorkResult> ExecuteAsync(CallerContext caller, string? site = null, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var siteId = site is null ? null : (await Load.SiteAsync(s, site, ct)).Id;
        var mine = await s.Versions.QueryAsync(new VersionQuery(siteId,
            [VersionState.Draft, VersionState.PendingApproval, VersionState.InReview, VersionState.Returned], caller.UserId, Take: 100), ct);
        var drafts = new List<WorkEntry>();
        var pending = new List<WorkEntry>();
        var rejected = new List<WorkEntry>();
        var inReview = new List<WorkEntry>();
        var returned = new List<WorkEntry>();
        foreach (var v in mine)
        {
            var item = await s.Items.GetAsync(v.ItemId, ct);
            if (item is null || item.ArchivedAt is not null || !caller.Has(item.SiteId, Permission.ReadDrafts)) continue;
            if (v.State == VersionState.Returned && item.LatestVersionId != v.Id) continue; // already superseded by a newer draft
            var events = await s.Versions.ListEventsAsync(v.Id, ct);
            var comments = (await s.Comments.ListByVersionAsync(v.Id, ct)).Where(c => c.ResolvedAt is null)
                .Select(c => c.FieldPath is null ? c.Body : $"{c.FieldPath}: {c.Body}").ToList();
            var entry = new WorkEntry(await Shape.ItemAsync(s, item, ct, latest: v), Shape.Version(v), comments);
            if (v.State == VersionState.PendingApproval) pending.Add(entry);
            else if (v.State == VersionState.InReview) inReview.Add(entry);
            else if (v.State == VersionState.Returned) returned.Add(entry);
            else if (events.LastOrDefault() is { FromState: VersionState.PendingApproval or VersionState.Approved, ToState: VersionState.Draft } last
                     && last.ActorUserId != caller.UserId) rejected.Add(entry);
            else drafts.Add(entry);
        }
        return new MyWorkResult(drafts, pending, rejected, inReview, returned);
    }
}
