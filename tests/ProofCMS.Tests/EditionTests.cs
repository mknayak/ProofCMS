using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Proof;
using ProofCMS.Services.Review;
using ProofCMS.Services.Shared;
using ProofCMS.Tests.Support;
using ProofCMS.Workflow;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>One engine, two editions: Lite publishes on submit with AI review as advice; Proof keeps workflow rules and approvals.</summary>
public class EditionTests
{
    private static readonly JsonObject Brief = J("""
        { "audience": "Developers", "purpose": "Understand what ProofCMS is", "key_points": ["Content by conversation", "Open source"] }
        """);

    private static DimensionResult Dim(ReviewDimension d, int score, int threshold, bool passed = true) =>
        new(d, [new ReviewCheck("check", passed, "evidence")], score, threshold);

    [Fact]
    public void A_site_that_never_chose_is_on_Proof_and_only_lite_or_proof_parse()
    {
        Assert.Equal(Edition.Proof, Editions.Of((string?)null));
        Assert.Equal(Edition.Proof, Editions.Of("{}"));
        Assert.Equal(Edition.Proof, Editions.Of("not json"));
        Assert.Equal(Edition.Lite, Editions.Of("""{ "edition": "Lite" }"""));
        Assert.False(Editions.TryParse("enterprise", out _));
        Assert.Equal("lite", Editions.Name(Edition.Lite));
    }

    [Fact]
    public void Lite_advice_never_holds_a_change_but_an_embargo_returns_it()
    {
        Assert.Equal(8, Editions.AdviceScore([Dim(ReviewDimension.Intent, 90, 90), Dim(ReviewDimension.Brand, 70, 85)]));
        Assert.Null(Editions.AdviceScore([new DimensionResult(ReviewDimension.Brand, [], Error: "down")]));

        var low = Editions.DecideLite([Dim(ReviewDimension.Intent, 40, 90, passed: false), Dim(ReviewDimension.Brand, 30, 85)]);
        Assert.Equal(ReviewOutcome.AutoApproved, low.Outcome);
        Assert.Contains("scored it 4/10", low.Reason);
        Assert.Contains("suggestions on Intent, Brand", low.Reason);

        var embargo = Editions.DecideLite([Dim(ReviewDimension.Brand, 95, 85)],
            [new ReviewCheck("Embargo", false, "The brief embargoes this until 2030-01-01.", Deterministic: true)]);
        Assert.Equal(ReviewOutcome.Returned, embargo.Outcome);
        Assert.Contains("embargoes", embargo.Reason);
    }

    private static async Task<TestCms> LiteAsync()
    {
        var cms = await CreateAsync();
        var r = await new ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "lite", WriteOptions.Default);
        Assert.Equal("lite", r.Data.Edition);
        Assert.Equal("proof", r.Data.Previous);
        return cms;
    }

    [Fact]
    public async Task On_Lite_without_a_model_an_authors_change_goes_live_when_submitted_with_a_proof_record()
    {
        var cms = await LiteAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "Lite publishes this at once.", Site: "demo"), WriteOptions.Default);
        var submitted = await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
        Assert.Contains("Published", submitted.Summary);
        Assert.Contains("AI advice skipped because AI review is off", submitted.Summary);

        Assert.Equal("Lite publishes this at once.", (await cms.LivePageAsync("/"))["meta"]?["description"]?.ToString());
        Assert.Empty(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        var proof = await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", "/");
        Assert.NotNull(proof);
    }

    [Fact]
    public async Task On_Lite_a_scheduled_change_waits_for_its_time_without_an_approver()
    {
        var cms = await LiteAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "Later.", Site: "demo"), WriteOptions.Default);
        var at = cms.Clock.UtcNow.AddHours(2);
        var submitted = await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", PublishAt: at, Site: "demo"), WriteOptions.Default);
        Assert.Contains("Scheduled", submitted.Summary);
        Assert.NotEqual("Later.", (await cms.LivePageAsync("/"))["meta"]?["description"]?.ToString());

        cms.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(1, await new ScheduledPublisher(cms.Ctx).RunDueAsync());
        Assert.Equal("Later.", (await cms.LivePageAsync("/"))["meta"]?["description"]?.ToString());
    }

    [Fact]
    public async Task On_Lite_with_a_model_low_advice_still_publishes_and_the_advice_reaches_the_author()
    {
        var cms = await LiteAsync();
        var model = new FakeReviewModel();
        cms.Ctx.ReviewModel = model;
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", J("""{ "enabled": true, "spot_check_rate": 0 }""")), WriteOptions.Default);
        // Workflow rules would send this page to two people on Proof; Lite doesn't use them.
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", J("""
            { "workflow": { "classes": [ { "id": "legal", "name": "Legal", "match": { "schemas": ["LandingPage"] }, "publish": "people", "approvals": 2 } ] } }
            """)), WriteOptions.Default);
        model.Results[ReviewDimension.Brand] = new(40, [new ModelCheck("Tone of voice", false, "Too much jargon.")]);

        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "Advice only.", Site: "demo"), WriteOptions.Default);
        await new SetBrief(cms.Ctx).ExecuteAsync(author, new SetBriefInput("/", Brief, "demo"), WriteOptions.Default);
        var submitted = await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
        Assert.Contains("scores it as advice", submitted.Summary);

        var r = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        Assert.Equal(ReviewOutcome.AutoApproved, r.Outcome);
        Assert.True(r.Published);
        Assert.Contains("Lite edition", r.Reason);
        Assert.Equal("Advice only.", (await cms.LivePageAsync("/"))["meta"]?["description"]?.ToString());

        var record = await new GetReviewRecord(cms.Ctx).ExecuteAsync(cms.Admin, r.RunId);
        Assert.Equal("lite", record.Scope["edition"]!.ToString());
        Assert.NotNull(record.Scope["advice_score"]);
        Assert.Null(record.Scope["workflow"]);

        var work = await new MyWork(cms.Ctx).ExecuteAsync(author, "demo");
        Assert.Empty(work.Pending);
        await using var s = await cms.Store.OpenAsync();
        var comments = await s.Comments.ListByVersionAsync(r.VersionId);
        Assert.Contains(comments, c => c.Body.StartsWith("Advice · Brand · Tone of voice"));
    }

    [Fact]
    public async Task On_Lite_an_embargo_in_the_brief_stops_an_early_publish()
    {
        var cms = await LiteAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var brief = (JsonObject)Brief.DeepClone();
        brief["embargo_until"] = cms.Clock.UtcNow.AddDays(2).ToString("O");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "Embargoed.", Site: "demo"), WriteOptions.Default);
        await new SetBrief(cms.Ctx).ExecuteAsync(author, new SetBriefInput("/", brief, "demo"), WriteOptions.Default);
        var ex = await Assert.ThrowsAsync<CmsException>(() =>
            new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default));
        Assert.Contains("embargoes", ex.Message);
    }

    [Fact]
    public async Task Switching_back_to_Proof_brings_approvals_back_and_counts_what_is_waiting()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "Waiting.", Site: "demo"), WriteOptions.Default);
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);

        var toLite = await new ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "lite", WriteOptions.Default);
        Assert.Equal(1, toLite.Data.Waiting);
        Assert.Contains("keeps the path it started on", toLite.Summary);
        // The change that was already waiting still waits for its Approver.
        Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));

        var again = await new ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "lite", WriteOptions.Default);
        Assert.Contains("already on the lite edition", again.Summary);

        await new ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "proof", WriteOptions.Default);
        var sites = await new ListSites(cms.Ctx).ExecuteAsync(cms.Admin);
        Assert.Equal("proof", sites.Single(x => x.Key == "demo").Edition);
    }

    [Fact]
    public async Task Only_a_site_admin_switches_edition_and_a_typo_is_refused()
    {
        var cms = await LiteAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await Assert.ThrowsAsync<CmsException>(() => new ManageSite(cms.Ctx).SetEditionAsync(author, "demo", "proof", WriteOptions.Default));
        var bad = await Assert.ThrowsAsync<CmsException>(() => new ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "enterprise", WriteOptions.Default));
        Assert.Contains("isn't an edition", bad.Message);
        var badSettings = await Assert.ThrowsAsync<CmsException>(() =>
            new ManageSite(cms.Ctx).UpdateAsync(cms.Admin, new SiteInput("demo", Settings: J("""{ "edition": "pro" }""")), WriteOptions.Default));
        Assert.Contains("settings.edition", badSettings.Message);
        Assert.Equal("lite", (await new ListSites(cms.Ctx).ExecuteAsync(cms.Admin)).Single(x => x.Key == "demo").Edition);
    }

    [Fact]
    public async Task A_new_site_can_start_on_Lite()
    {
        var cms = await CreateAsync();
        await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("blog", "Blog", Settings: J("""{ "edition": "lite" }"""), Packages: []), WriteOptions.Default);
        var admin = await cms.CallerAsync("admin@demo.local");
        Assert.Equal("lite", (await new ListSites(cms.Ctx).ExecuteAsync(admin)).Single(x => x.Key == "blog").Edition);
    }
}
