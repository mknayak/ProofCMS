using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using ProofCMS.Workflow;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Proof report, step 1: what a proof record needs is captured when it happens.</summary>
public class ProofCaptureTests
{
    private static async Task<(TestCms Cms, string VersionId)> SubmittedAsync()
    {
        var cms = await CreateAsync();
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", J("""{ "enabled": false }""")), WriteOptions.Default);
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "ProofCMS: content by conversation.", Site: "demo"), WriteOptions.Default);
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
        var entry = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        return (cms, entry.Version.Id);
    }

    /// <summary>The demo Approver as a person signed in with a passkey, not as a trusted internal caller.</summary>
    private static async Task<CallerContext> ApproverInPersonAsync(TestCms cms, DateTimeOffset? stepUpAt)
    {
        await using var s = await cms.Store.OpenAsync();
        var user = await s.Identity.GetUserByEmailAsync("approver@demo.local") ?? throw new InvalidOperationException();
        return CallerFactory.Build(user, await s.Identity.ListGroupsForUserAsync(user.Id), "Studio", authMethod: "passkey",
            stepUpAt: stepUpAt, stepUpMethod: "passkey");
    }

    [Fact]
    public async Task An_approval_records_how_the_approver_confirmed_and_the_publish_job_names_the_version()
    {
        var (cms, versionId) = await SubmittedAsync();
        var checkedAt = cms.Clock.UtcNow;
        cms.Clock.Advance(TimeSpan.FromMinutes(2));
        var approver = await ApproverInPersonAsync(cms, checkedAt);

        var result = await new Approve(cms.Ctx).ExecuteAsync(approver, new ApproveInput(versionId, "Looks right.", PublishNow: true), WriteOptions.Default);

        await using var s = await cms.Store.OpenAsync();
        var events = await s.Versions.ListEventsAsync(versionId);
        var approved = Assert.Single(events, e => e.ToState == VersionState.Approved);
        Assert.Equal(("passkey", checkedAt, "passkey"), (approved.AuthMethod, approved.StepUpAt, approved.StepUpMethod));
        var published = Assert.Single(events, e => e.ToState == VersionState.Published);
        Assert.Equal("passkey", published.AuthMethod);

        var job = await s.Publishing.GetJobAsync(result.Data.Publish!.JobId);
        Assert.Equal([versionId], job!.VersionIds);
        Assert.NotNull(job.SnapshotId);

        var audit = await s.Audit.QueryAsync(new AuditQuery(UserId: approver.UserId, Agent: "Studio", Take: 10));
        Assert.Equal("passkey", Assert.Single(audit, a => a.Action == "approve").AuthMethod);
    }

    [Fact]
    public async Task Approving_needs_a_recent_passkey_or_authenticator_check()
    {
        var (cms, versionId) = await SubmittedAsync();
        var approver = await ApproverInPersonAsync(cms, stepUpAt: null);

        var ex = await Assert.ThrowsAsync<CmsException>(() =>
            new Approve(cms.Ctx).ExecuteAsync(approver, new ApproveInput(versionId, "Looks right."), WriteOptions.Default));
        Assert.Equal(ErrorCode.StepUpRequired, ex.Code);

        // A check that is too old counts as none.
        var stale = await ApproverInPersonAsync(cms, cms.Clock.UtcNow - TimeSpan.FromHours(1));
        Assert.Equal(ErrorCode.StepUpRequired, (await Assert.ThrowsAsync<CmsException>(() =>
            new Approve(cms.Ctx).ExecuteAsync(stale, new ApproveInput(versionId), WriteOptions.Default))).Code);

        // A dry run shows what would happen without asking.
        var dry = await new Approve(cms.Ctx).ExecuteAsync(approver, new ApproveInput(versionId), new WriteOptions(DryRun: true));
        Assert.True(dry.DryRun);
    }

    [Fact]
    public async Task A_rollback_job_names_the_version_it_made_live()
    {
        var (cms, first) = await SubmittedAsync();
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(first, PublishNow: true), WriteOptions.Default);
        var author = await cms.CallerAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "ProofCMS, second edit.", Site: "demo"), WriteOptions.Default);
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
        var second = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Version.Id;
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(second, PublishNow: true), WriteOptions.Default);

        var back = await new Rollback(cms.Ctx).ExecuteAsync(cms.Approver, new RollbackInput("/", Site: "demo"), WriteOptions.Default);

        await using var s = await cms.Store.OpenAsync();
        Assert.Equal([first], (await s.Publishing.GetJobAsync(back.Data.JobId))!.VersionIds);
    }

    [Fact]
    public void The_scorer_quotes_the_source_words_behind_a_claim()
    {
        var reply = ReviewModelReply.Parse("""
            {"score": 90, "checks": [{"name": "Claim: open source", "passed": true, "evidence": "Says it is open source.",
              "source": "Product facts", "quote": "ProofCMS is open source under the MIT licence."}]}
            """);
        Assert.Equal("ProofCMS is open source under the MIT licence.", Assert.Single(reply.Checks).Quote);
    }

    [Fact]
    public void A_quote_is_kept_only_when_the_named_source_contains_it()
    {
        IReadOnlyList<(string, string)> sources = [("Product facts", "ProofCMS is  open source\nunder the MIT licence. It runs on .NET 10.")];
        var policy = new DimensionResult(ReviewDimension.Policy,
        [
            new ReviewCheck("Claim: open source", true, "ok", "Product facts", Quote: "ProofCMS is open source under the MIT licence."),
            new ReviewCheck("Claim: fast", true, "ok", "Product facts", Quote: "ProofCMS is the fastest CMS."),
            new ReviewCheck("Claim: runs on .NET", true, "ok", "Other source", Quote: "It runs on .NET 10."),
            new ReviewCheck("Key fact: price", true, "ok", "Price list", Deterministic: true, Quote: "Pro: 19 SGD"),
        ], 90, 70);

        var checks = ClaimQuotes.Verify(policy, sources).Checks;

        Assert.Equal("ProofCMS is open source under the MIT licence.", checks[0].Quote);
        Assert.Null(checks[1].Quote);
        Assert.Null(checks[2].Quote);
        Assert.Equal("Pro: 19 SGD", checks[3].Quote);
    }
}
