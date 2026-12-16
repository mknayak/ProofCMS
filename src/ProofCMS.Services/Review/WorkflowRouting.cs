using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Repository;
using ProofCMS.Schema;
using ProofCMS.Workflow;

namespace ProofCMS.Services.Review;

/// <summary>
/// Which workflow class a version falls in, and how many people must approve it.
/// Classification uses the page type, section and tags only (never an AI judgement). The live version's class applies when it is
/// stricter, so an edit can't move a page onto an easier path.
/// </summary>
public static class WorkflowRouting
{
    public static async Task<WorkflowRoute?> ClassifyAsync(IStoreSession s, ReviewPolicy policy, Item item, ItemVersion v, CancellationToken ct)
    {
        if (policy.Workflow is not { } workflow) return null;
        var schemaKey = item.SchemaId is null ? null : (await s.Schemas.GetAsync(item.SchemaId, ct))?.Key;
        var live = item.LiveVersionId is { } lv && lv != v.Id ? await s.Versions.GetAsync(lv, ct) : null;
        return workflow.Classify(Subject(schemaKey, item, v), live is null ? null : Subject(schemaKey, item, live));
    }

    private static WorkflowSubject Subject(string? schemaKey, Item item, ItemVersion v) =>
        new(schemaKey, PageMeta.Parse(v.Meta).Url ?? Paths.TreePathToUrl(item.Path), WorkflowSubject.TagsOf(Json.ParseObject(v.Fields)));

    /// <summary>
    /// Approvals this version needs: the larger of what its AI review recorded (for this exact content) and what the site's rules
    /// say now, so neither turning AI review off nor an older review can lower it. At least 1, at most <see cref="WorkflowRules.MaxApprovals"/>.
    /// </summary>
    public static async Task<(int Required, WorkflowRoute? Route)> RequiredApprovalsAsync(CmsContext ctx, IStoreSession s, Item item, ItemVersion v, CancellationToken ct)
    {
        var required = 1;
        if (await s.Reviews.GetLatestAsync(v.Id, ct) is { Status: ReviewStatus.Completed } run && run.ReviewHash == ReviewHash.For(v)
            && Json.ParseObject(run.Scope)["workflow"] is JsonObject wf && wf["required_approvals"] is JsonValue n && n.TryGetValue<int>(out var recorded))
            required = recorded;
        WorkflowRoute? route = null;
        if (await s.Sites.GetAsync(item.SiteId, ct) is { } site)
        {
            route = await ClassifyAsync(s, ctx.ReviewPolicyFor(site), item, v, ct);
            if (route is not null) required = Math.Max(required, route.Class.Approvals);
        }
        return (Math.Clamp(required, 1, WorkflowRules.MaxApprovals), route);
    }

    /// <summary>
    /// The people who have approved this version since it last arrived in the approval queue. Rejecting, withdrawing or a new
    /// review sends it out of the queue, so approvals start again from none.
    /// </summary>
    public static IReadOnlyList<VersionEvent> ApprovalsSoFar(IReadOnlyList<VersionEvent> events)
    {
        var list = new List<VersionEvent>();
        foreach (var e in events.OrderBy(e => e.At))
        {
            if (VersionWorkflow.IsPartialApproval(e)) list.Add(e);
            else list.Clear();
        }
        return list;
    }
}
