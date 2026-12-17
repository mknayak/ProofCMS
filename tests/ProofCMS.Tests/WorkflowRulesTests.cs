using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using ProofCMS.Workflow;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Workflow classes: review paths chosen by page type, section or tags, with AI only ever adding review.</summary>
public class WorkflowRulesTests
{
    private static readonly JsonObject Sample = J("""
        { "classes": [
            { "id": "policy-legal", "name": "Policy and legal", "match": { "paths": ["/legal"], "tags": ["policy"] }, "publish": "people", "approvals": 2 },
            { "id": "blog", "name": "Blog posts", "match": { "schemas": ["BlogPost"] }, "publish": "auto", "bar": 70 },
            { "id": "marketing", "name": "Marketing pages", "match": { "paths": ["/products", "/pricing"] }, "publish": "auto", "bar": 80 }
          ],
          "otherwise": { "publish": "people", "approvals": 1 } }
        """);

    private static WorkflowRules Rules(JsonObject? o = null) => WorkflowRules.Parse(o ?? Sample)!;
    private static WorkflowSubject Page(string? schema, string url, params string[] tags) => new(schema, url, tags);

    [Fact]
    public void Classes_are_checked_in_order_and_match_on_page_type_section_or_tag()
    {
        var w = Rules();
        Assert.Equal("policy-legal", w.Classify(Page("LandingPage", "/legal/privacy")).Class.Id);
        Assert.Equal("section /legal", w.Classify(Page("LandingPage", "/legal")).MatchedBy);
        Assert.Equal("tag policy", w.Classify(Page("BlogPost", "/blog/refunds", "Policy")).MatchedBy); // first match wins over the blog class
        Assert.Equal("blog", w.Classify(Page("BlogPost", "/blog/hello")).Class.Id);
        Assert.Equal("marketing", w.Classify(Page("LandingPage", "/pricing")).Class.Id);
        Assert.Equal(WorkflowRules.OtherwiseId, w.Classify(Page("LandingPage", "/legalese")).Class.Id); // a prefix is a whole segment
        Assert.Equal("no class matched", w.Classify(Page(null, "/about")).MatchedBy);
    }

    [Fact]
    public void An_edit_cannot_move_a_page_onto_an_easier_path()
    {
        var w = Rules();
        // The live page is tagged policy; the draft drops the tag. The live class still applies.
        var route = w.Classify(Page("BlogPost", "/blog/refunds"), live: Page("BlogPost", "/blog/refunds", "policy"));
        Assert.Equal("policy-legal", route.Class.Id);
        Assert.True(route.FromLive);
        // Moving into a stricter class applies straight away.
        Assert.Equal("policy-legal", w.Classify(Page("BlogPost", "/legal/refunds"), live: Page("BlogPost", "/blog/refunds")).Class.Id);
        // An easier live class never relaxes a stricter draft.
        Assert.False(w.Classify(Page("BlogPost", "/legal/x"), live: Page("BlogPost", "/blog/x")).FromLive);
    }

    [Fact]
    public void Reading_settings_is_lenient_but_never_loosens_review()
    {
        var w = Rules(J("""
            { "classes": [
                { "id": "a", "match": { "schemas": ["A"] }, "publish": "auto", "ai_review": false },
                { "id": "b", "match": { "schemas": ["B"] }, "publish": "auto", "bar": 10 },
                { "id": "c", "match": { "schemas": ["C"] }, "approvals": 9 },
                { "id": "c", "match": { "schemas": ["D"] } },
                { "id": "e", "match": {} }
              ] }
            """));
        Assert.Equal(["a", "b", "c"], w.Classes.Select(c => c.Id));
        Assert.Equal(PublishPath.People, w.Classes[0].Publish); // auto publish without AI review falls back to people
        Assert.Equal(50, w.Classes[1].Bar);                        // raised to the deployment's minimum
        Assert.Equal(3, w.Classes[2].Approvals);
        Assert.Equal(PublishPath.People, w.Otherwise.Publish);     // no otherwise: a person approves
        Assert.Null(WorkflowRules.Parse(null));
    }

    [Fact]
    public void Proposed_rules_list_every_problem()
    {
        var errors = WorkflowRules.Validate(J("""
            { "classes": [
                { "id": "Bad Id", "match": { "schemas": ["A"] } },
                { "id": "x", "match": {} },
                { "id": "y", "match": { "ai_score": ["low"] } },
                { "id": "z", "match": { "schemas": ["Z"] }, "publish": "auto", "ai_review": false, "bar": 20, "approvals": 5, "on_fail": "ignore" },
                { "id": "z", "match": { "schemas": ["Z2"] } }
              ],
              "otherwise": { "publish": "sometimes" } }
            """));
        Assert.Contains(errors, e => e.Contains("classes[0].id"));
        Assert.Contains(errors, e => e.Contains("classes[1].match needs"));
        Assert.Contains(errors, e => e.Contains("ai_score isn't a criterion"));
        Assert.Contains(errors, e => e.Contains("has AI review off"));
        Assert.Contains(errors, e => e.Contains("bar must be"));
        Assert.Contains(errors, e => e.Contains("approvals must be 1 to 3"));
        Assert.Contains(errors, e => e.Contains("on_fail"));
        Assert.Contains(errors, e => e.Contains("\"z\" is used twice"));
        Assert.Contains(errors, e => e.Contains("workflow.otherwise.publish"));
        Assert.Empty(WorkflowRules.Validate(Sample));
    }

    private static readonly ReviewSubject LivePage = new(ItemKind.Page, true, "/blog/hello", "/blog/hello", "BlogPost");
    private static DimensionResult Dim(ReviewDimension d, int score, int threshold, bool passed = true) =>
        new(d, [new ReviewCheck("check", passed, "evidence")], score, threshold);

    [Fact]
    public void Decisions_follow_the_class_and_ai_only_adds_review()
    {
        var w = Rules();
        var policy = new ReviewPolicy(true, SpotCheckRate: 0, Workflow: w);
        var blog = w.Classify(Page("BlogPost", "/blog/hello"));
        var bp = policy.ForClass(blog.Class);
        Assert.Equal(70, bp.ThresholdFor(ReviewDimension.Brand));

        var pass = ReviewDecider.Decide(bp, [Dim(ReviewDimension.Brand, 74, 70)], LivePage, "k", blog);
        Assert.Equal(ReviewOutcome.AutoApproved, pass.Outcome);
        Assert.Equal("blog", pass.ClassId);
        Assert.Contains("met the bar of 70", pass.Reason);

        // A low score goes to a person, not back to the author.
        var low = ReviewDecider.Decide(bp, [Dim(ReviewDimension.Brand, 60, 70)], LivePage, "k", blog);
        Assert.Equal(ReviewOutcome.AwaitingApproval, low.Outcome);
        Assert.Contains("scored 60 (needs 70)", low.Reason);
        // A failed rule check too, even with a high score.
        Assert.Equal(ReviewOutcome.AwaitingApproval, ReviewDecider.Decide(bp, [Dim(ReviewDimension.Brand, 99, 70, passed: false)], LivePage, "k", blog).Outcome);
        // Without a connected model nothing publishes on its own.
        var noModel = ReviewDecider.Decide(bp, [Dim(ReviewDimension.Brand, 90, 70)], LivePage, "k", blog, modelAvailable: false);
        Assert.Equal(ReviewOutcome.AwaitingApproval, noModel.Outcome);
        Assert.Contains("no AI model is connected", noModel.Reason);
        // The manual-approval floors still apply: a new URL waits for a person.
        Assert.Equal(ReviewOutcome.AwaitingApproval,
            ReviewDecider.Decide(bp, [Dim(ReviewDimension.Brand, 90, 70)], LivePage with { HasLiveVersion = false, LiveUrl = null }, "k", blog).Outcome);

        var legal = w.Classify(Page("LandingPage", "/legal/privacy"));
        var people = ReviewDecider.Decide(policy, [Dim(ReviewDimension.Brand, 99, 85)], LivePage, "k", legal);
        Assert.Equal(ReviewOutcome.AwaitingApproval, people.Outcome);
        Assert.Equal(2, people.RequiredApprovals);
        Assert.Contains("needs 2 people's approval", people.Reason);

        var returning = Rules(J("""{ "classes": [ { "id": "r", "match": { "schemas": ["BlogPost"] }, "publish": "auto", "on_fail": "return" } ] }"""));
        var r = returning.Classify(Page("BlogPost", "/blog/x"));
        Assert.Equal(ReviewOutcome.Returned, ReviewDecider.Decide(policy, [Dim(ReviewDimension.Brand, 60, 85)], LivePage, "k", r).Outcome);
    }

    // ---------- end to end on the demo site (the home page is a LandingPage) ----------

    private static readonly JsonObject Brief = J("""
        { "audience": "Developers", "purpose": "Understand what ProofCMS is", "key_points": ["Content by conversation", "Open source"] }
        """);

    private static async Task<(TestCms Cms, CallerContext Author, FakeReviewModel Model)> SetupAsync(JsonObject workflow)
    {
        var cms = await CreateAsync();
        var model = new FakeReviewModel();
        cms.Ctx.ReviewModel = model;
        var policy = J("""{ "enabled": true, "spot_check_rate": 0 }""");
        policy["workflow"] = workflow;
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", policy), WriteOptions.Default);
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "ProofCMS: content by conversation, open source.", Site: "demo"), WriteOptions.Default);
        await new SetBrief(cms.Ctx).ExecuteAsync(author, new SetBriefInput("/", Brief, "demo"), WriteOptions.Default);
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
        return (cms, author, model);
    }

    [Fact]
    public async Task A_class_bar_publishes_a_page_the_site_threshold_would_have_returned_and_the_record_names_the_rule()
    {
        var (cms, author, model) = await SetupAsync(J("""
            { "classes": [ { "id": "landing", "name": "Landing pages", "match": { "schemas": ["LandingPage"] }, "publish": "auto", "bar": 70 } ] }
            """));
        model.Results[ReviewDimension.Brand] = new(75, [new ModelCheck("Tone of voice", true, "Fine.")]);
        var r = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        Assert.Equal(ReviewOutcome.AutoApproved, r.Outcome);
        Assert.True(r.Published);

        var record = await new GetReviewRecord(cms.Ctx).ExecuteAsync(cms.Admin, r.RunId);
        var wf = record.Scope["workflow"]!.AsObject();
        Assert.Equal("landing", wf["class"]!.ToString());
        Assert.Equal("page type LandingPage", wf["matched_by"]!.ToString());
        Assert.Equal("auto_approved", wf["outcome"]!.ToString());
        Assert.Contains(record.Review.Dimensions, d => d.Dimension == "brand" && d.Threshold == 70 && d.Score == 75);
    }

    [Fact]
    public async Task A_people_class_waits_for_its_approvals_with_the_reason_in_the_queue()
    {
        var (cms, _, model) = await SetupAsync(J("""
            { "classes": [ { "id": "policy-legal", "name": "Policy and legal", "match": { "schemas": ["LandingPage"] }, "publish": "people", "approvals": 2 } ] }
            """));
        var r = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        Assert.Equal(ReviewOutcome.AwaitingApproval, r.Outcome);
        Assert.Contains("Policy and legal", r.Reason);
        Assert.NotEmpty(model.Requests); // AI review still ran, as advice for the approvers

        var q = Assert.Single(await new ApprovalQueue(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
        Assert.Contains("needs 2 people's approval", q.WhyHere);
        var record = await new GetReviewRecord(cms.Ctx).ExecuteAsync(cms.Admin, r.RunId);
        Assert.Equal(2, record.Scope["workflow"]!["required_approvals"]!.GetValue<int>());
    }

    [Fact]
    public async Task With_AI_review_off_for_a_class_no_model_is_called_and_a_person_decides()
    {
        var (cms, _, model) = await SetupAsync(J("""
            { "classes": [ { "id": "manual", "name": "Manual pages", "match": { "schemas": ["LandingPage"] }, "ai_review": false } ] }
            """));
        var r = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        Assert.Equal(ReviewOutcome.AwaitingApproval, r.Outcome);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task Without_a_connected_model_an_auto_class_goes_to_a_person()
    {
        var (cms, _, _) = await SetupAsync(J("""
            { "classes": [ { "id": "landing", "name": "Landing pages", "match": { "schemas": ["LandingPage"] }, "publish": "auto", "bar": 70 } ] }
            """));
        cms.Ctx.ReviewModel = new UnavailableReviewModel();
        var r = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        Assert.Equal(ReviewOutcome.AwaitingApproval, r.Outcome);
        Assert.False(r.Published);
    }

    [Fact]
    public async Task Workflow_rules_round_trip_through_the_policy_and_bad_ones_are_refused()
    {
        var cms = await CreateAsync();
        var policy = J("""{ "enabled": true }""");
        policy["workflow"] = Sample.DeepClone();
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", policy), WriteOptions.Default);
        var got = await new GetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, "demo");
        var classes = got.Policy["workflow"]!["classes"]!.AsArray();
        Assert.Equal(["policy-legal", "blog", "marketing"], classes.Select(c => c!["id"]!.ToString()));
        Assert.Equal(2, classes[0]!["approvals"]!.GetValue<int>());

        var bad = J("""{ "workflow": { "classes": [ { "id": "x", "match": {} } ] } }""");
        var ex = await Assert.ThrowsAsync<CmsException>(() => new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", bad), WriteOptions.Default));
        Assert.Contains("match needs", ex.Message);
        await Assert.ThrowsAsync<CmsException>(() => new ProposeReviewConfig(cms.Ctx).ExecuteAsync(cms.Admin,
            new ProposeReviewConfigInput("demo", "rules", Patch: bad), WriteOptions.Default));
    }

    [Fact]
    public async Task An_Admin_can_try_a_page_against_an_edited_workflow_before_proposing_it()
    {
        var cms = await CreateAsync();
        var edited = J("""
            { "classes": [ { "id": "landing", "name": "Landing pages", "match": { "schemas": ["LandingPage"] }, "publish": "people", "approvals": 2 } ],
              "otherwise": { "publish": "people", "approvals": 1 } }
            """);
        var tried = await new TryWorkflowPath(cms.Ctx).ExecuteAsync(cms.Admin, new TryPathInput("demo", "/", edited));
        Assert.Equal("landing", tried.Path.Class);
        Assert.Equal(2, tried.Path.Approvals);
        Assert.Equal("LandingPage", tried.PageType);
        Assert.Equal("/", tried.Url);
        Assert.Empty(tried.Problems);

        // Without an edit it shows the active rules: this site has no workflow yet, so the site default applies.
        Assert.Null((await new TryWorkflowPath(cms.Ctx).ExecuteAsync(cms.Admin, new TryPathInput("demo", "/"))).Path.Class);

        // A rule that can't be proposed is still tried leniently, with its problems listed.
        var bad = J("""{ "classes": [ { "id": "landing", "match": { "schemas": ["LandingPage"] }, "publish": "auto", "ai_review": false } ] }""");
        var b = await new TryWorkflowPath(cms.Ctx).ExecuteAsync(cms.Admin, new TryPathInput("demo", "/", bad));
        Assert.Contains(b.Problems, p => p.Contains("AI review off"));
        Assert.Equal("people", b.Path.Publish);

        var author = await cms.NewAuthorAsync("writer@demo.local");
        await Assert.ThrowsAnyAsync<Exception>(() => new TryWorkflowPath(cms.Ctx).ExecuteAsync(author, new TryPathInput("demo", "/", edited)));
    }

    [Fact]
    public async Task The_versions_list_names_who_proposed_each_version()
    {
        var cms = await CreateAsync();
        await new ProposeReviewConfig(cms.Ctx).ExecuteAsync(cms.Admin,
            new ProposeReviewConfigInput("demo", "rules", Patch: J("""{ "workflow": { "classes": [] } }""")), WriteOptions.Default);
        var v = Assert.Single((await new ListReviewConfigs(cms.Ctx).ExecuteAsync(cms.Admin, "demo", "rules")).Configs);
        Assert.False(string.IsNullOrEmpty(v.ProposedByName));
        Assert.NotEqual(v.ProposedBy, v.ProposedByName);
        Assert.Null(v.ApprovedByName);
    }
}
