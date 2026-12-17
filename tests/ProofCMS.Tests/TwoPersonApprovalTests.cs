using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using ProofCMS.Workflow;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>A workflow class that needs more than one approval waits for that many different people, and only the last can publish.</summary>
public class TwoPersonApprovalTests
{
    private static readonly JsonObject TwoPeople = J("""
        { "classes": [ { "id": "policy-legal", "name": "Policy and legal", "match": { "schemas": ["LandingPage"] }, "publish": "people", "approvals": 2 } ] }
        """);

    private static readonly JsonObject Brief = J("""
        { "audience": "Developers", "purpose": "Understand what ProofCMS is", "key_points": ["Content by conversation", "Open source"] }
        """);

    /// <summary>The demo home page (a LandingPage), edited by a new Author and submitted. With AI review on, the agents run first.</summary>
    private static async Task<(TestCms Cms, CallerContext Author, CallerContext Second)> SetupAsync(JsonObject? workflow, bool aiReview)
    {
        var cms = await CreateAsync();
        cms.Ctx.ReviewModel = new FakeReviewModel();
        var policy = J($$"""{ "enabled": {{(aiReview ? "true" : "false")}}, "spot_check_rate": 0 }""");
        if (workflow is not null) policy["workflow"] = workflow.DeepClone();
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", policy), WriteOptions.Default);
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var second = await NewApproverAsync(cms, "second-approver@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "ProofCMS: content by conversation, open source.", Site: "demo"), WriteOptions.Default);
        await new SetBrief(cms.Ctx).ExecuteAsync(author, new SetBriefInput("/", Brief, "demo"), WriteOptions.Default);
        await SubmitAsync(cms, author);
        if (aiReview)
            Assert.Equal(ReviewOutcome.AwaitingApproval, Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync()).Outcome);
        return (cms, author, second);
    }

    private static async Task<CallerContext> NewApproverAsync(TestCms cms, string email)
    {
        await new ManageUsers(cms.Ctx).InviteAsync(cms.Admin, email, email, WriteOptions.Default);
        var approvers = (await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "demo")).Single(g => g.Roles.Contains(Role.Approver));
        await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, approvers.Id, [email], null, null, WriteOptions.Default);
        return await cms.CallerAsync(email);
    }

    private static async Task SubmitAsync(TestCms cms, CallerContext author)
    {
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
    }

    private static async Task<WriteResult<ApproveResult>> ApproveAsync(TestCms cms, CallerContext who, bool publishNow = false)
    {
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        var entry = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        return await new Approve(cms.Ctx).ExecuteAsync(who, new ApproveInput(entry.Version.Id, "Looks right.", publishNow), WriteOptions.Default);
    }

    [Fact]
    public async Task Two_different_people_must_approve_and_only_the_last_one_publishes()
    {
        var (cms, _, second) = await SetupAsync(TwoPeople, aiReview: true);

        var first = await ApproveAsync(cms, cms.Approver, publishNow: true);
        Assert.False(first.Data.FullyApproved);
        Assert.Equal((1, 2), (first.Data.Approvals, first.Data.RequiredApprovals));
        Assert.Null(first.Data.Publish);
        Assert.Equal("pending_approval", first.Data.Version.State);
        Assert.Contains("Approval 1 of 2", first.Summary);
        Assert.Contains("publishing waits for the last approval", first.Summary);

        var q = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        Assert.Equal((1, 2), (q.Approvals, q.RequiredApprovals));
        Assert.True(q.ApprovedByYou);
        Assert.Contains("1 of 2 approvals so far", q.WhyHere);
        Assert.False(Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(second, "demo")).ApprovedByYou);

        var again = await Assert.ThrowsAsync<CmsException>(() => ApproveAsync(cms, cms.Approver));
        Assert.Contains("already approved", again.Message);

        var last = await ApproveAsync(cms, second, publishNow: true);
        Assert.True(last.Data.FullyApproved);
        Assert.Equal((2, 2), (last.Data.Approvals, last.Data.RequiredApprovals));
        Assert.NotNull(last.Data.Publish);
        Assert.Contains("approval 2 of 2", last.Summary);
        Assert.Empty(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
    }

    [Fact]
    public async Task The_queue_names_the_rule_the_sender_and_who_has_approved()
    {
        var (cms, author, second) = await SetupAsync(TwoPeople, aiReview: true);
        await ApproveAsync(cms, cms.Approver);

        var q = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(second, "demo"));
        Assert.Equal("Policy and legal", q.ClassName);
        Assert.Contains("writer", q.SubmittedByName);
        Assert.False(q.SubmittedByYou);
        var name = Assert.Single(q.ApprovedByNames!);
        Assert.NotEqual(Assert.Single(q.ApprovedBy!), name);
        Assert.False(string.IsNullOrWhiteSpace(name));
    }

    [Fact]
    public async Task The_author_cannot_be_one_of_the_approvers()
    {
        var (cms, author, _) = await SetupAsync(TwoPeople, aiReview: true);
        await ApproveAsync(cms, cms.Approver);
        var ex = await Assert.ThrowsAsync<CmsException>(() => ApproveAsync(cms, author));
        Assert.Equal(ErrorCode.Forbidden, ex.Code);
    }

    [Fact]
    public async Task With_AI_review_off_the_site_rules_still_set_the_number_of_approvals()
    {
        var (cms, _, _) = await SetupAsync(TwoPeople, aiReview: false);
        var first = await ApproveAsync(cms, cms.Approver);
        Assert.False(first.Data.FullyApproved);
        Assert.Equal(2, first.Data.RequiredApprovals);
    }

    [Fact]
    public async Task Sending_it_back_starts_the_count_again()
    {
        var (cms, author, second) = await SetupAsync(TwoPeople, aiReview: false);
        await ApproveAsync(cms, cms.Approver);
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        var pending = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        await new Reject(cms.Ctx).ExecuteAsync(second, new RejectInput(pending.Version.Id, "Add the effective date."), WriteOptions.Default);
        await SubmitAsync(cms, author);

        var q = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        Assert.Equal(0, q.Approvals);
        Assert.False(q.ApprovedByYou);
        var first = await ApproveAsync(cms, cms.Approver);
        Assert.Equal(1, first.Data.Approvals);
        Assert.False(first.Data.FullyApproved);
    }

    [Fact]
    public async Task Without_a_workflow_one_approval_is_enough_as_before()
    {
        var (cms, _, _) = await SetupAsync(null, aiReview: false);
        var r = await ApproveAsync(cms, cms.Approver);
        Assert.True(r.Data.FullyApproved);
        Assert.Equal("approved", r.Data.Version.State);
        Assert.DoesNotContain("approval 1 of", r.Summary);
    }

    [Fact]
    public void Approvals_so_far_count_only_since_the_version_last_entered_the_queue()
    {
        var t = DateTimeOffset.Parse("2026-12-16T00:00:00Z");
        VersionEvent E(VersionState? from, VersionState to, string who, int min) =>
            new() { FromState = from, ToState = to, ActorUserId = who, At = t.AddMinutes(min) };
        var events = new[]
        {
            E(VersionState.Draft, VersionState.PendingApproval, "author", 0),
            E(VersionState.PendingApproval, VersionState.PendingApproval, "ana", 1),
            E(VersionState.PendingApproval, VersionState.Draft, "ben", 2),
            E(VersionState.Draft, VersionState.PendingApproval, "author", 3),
            E(VersionState.PendingApproval, VersionState.PendingApproval, "ben", 4),
        };
        var so = WorkflowRouting.ApprovalsSoFar(events);
        Assert.Equal(["ben"], so.Select(e => e.ActorUserId));
        Assert.True(VersionWorkflow.CanApply(VersionState.PendingApproval, WorkflowAction.CoApprove));
    }
}
