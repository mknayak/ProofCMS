using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Proof;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>"How far to trust the AI" comes from proof records, not from the AI.</summary>
public class ProofTrustTests
{
    private static readonly JsonObject Brief = J("""
        { "audience": "Developers evaluating ProofCMS", "purpose": "Understand what ProofCMS is and try it",
          "key_points": ["Content by conversation", "Open source"], "call_to_action": "Start the tutorial" }
        """);

    private static async Task EditAndSubmitAsync(TestCms cms, CallerContext author, string text)
    {
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: text, Site: "demo"), WriteOptions.Default);
        await new SetBrief(cms.Ctx).ExecuteAsync(author, new SetBriefInput("/", Brief, "demo"), WriteOptions.Default);
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
    }

    [Fact]
    public async Task Trust_numbers_count_what_went_live_by_path_and_the_spot_checks_people_disagreed_with()
    {
        var cms = await CreateAsync();
        cms.Ctx.ReviewModel = new FakeReviewModel();
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", J("""{ "enabled": true, "spot_check_rate": 0 }""")), WriteOptions.Default);
        var author = await cms.NewAuthorAsync("writer@demo.local");

        // 1: the AI publishes it on its own, and a person disagrees on a spot check.
        await EditAndSubmitAsync(cms, author, "First description, published by the AI agent.");
        var run = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        await new RecordSpotCheck(cms.Ctx).ExecuteAsync(cms.Approver, new SpotCheckInput(run.RunId, "disagree", "The opening overstates what it does."), WriteOptions.Default);

        // 2: AI review off, a person sends one back and then approves the next.
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", J("""{ "enabled": false }""")), WriteOptions.Default);
        await EditAndSubmitAsync(cms, author, "Second description, sent back once.");
        var pending = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        await new Reject(cms.Ctx).ExecuteAsync(cms.Approver, new RejectInput(pending.Version.Id, "Shorter, please."), WriteOptions.Default);
        await EditAndSubmitAsync(cms, author, "Second description, shorter.");
        pending = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(pending.Version.Id, PublishNow: true), WriteOptions.Default);

        var trust = await new ProofTrust(cms.Ctx).ExecuteAsync(cms.Approver, "demo");

        Assert.Equal(1, trust.OnTheirOwn);
        Assert.Equal(trust.WentLive - 1, trust.ByPeople);
        Assert.Equal(1, trust.SentBack);
        Assert.Equal((1, 1, 100.0), (trust.SpotChecks, trust.Disagreed, trust.DisagreeRate!.Value));
        var d = Assert.Single(trust.Disagreements);
        Assert.Equal("The opening overstates what it does.", d.Note);
        Assert.Equal("Welcome to ProofCMS", d.Title);
        Assert.Equal(trust.WentLive, trust.Weeks.Sum(w => w.Auto + w.People));
        Assert.Contains(trust.Writers, w => w.Who.Contains("writer", StringComparison.OrdinalIgnoreCase) || w.Ai);
    }

    [Fact]
    public async Task The_audit_log_names_people()
    {
        var cms = await CreateAsync();
        var rows = await new AuditLog(cms.Ctx).ExecuteAsync(cms.Admin, "demo", null, null, null, 20);
        Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(r.UserName)));
        Assert.Contains(rows, r => r.UserName == "Demo Approver");
    }
}
