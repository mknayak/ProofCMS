using System.Text.Json.Nodes;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using ProofCMS.Workflow;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>get_review's path: what will happen to a draft when it's submitted, shown to the author before they submit.</summary>
public class ReviewPathTests
{
    private static readonly JsonObject Rules = J("""
        { "classes": [
            { "id": "policy-legal", "name": "Policy and legal", "match": { "paths": ["/legal"] }, "publish": "people", "approvals": 2 },
            { "id": "products", "name": "Product pages", "match": { "paths": ["/products"] }, "publish": "auto", "bar": 92, "on_fail": "return" },
            { "id": "landing", "name": "Landing pages", "match": { "schemas": ["LandingPage"] }, "ai_review": false, "publish": "people" }
          ],
          "otherwise": { "publish": "people", "approvals": 1 } }
        """);

    private static async Task<TestCms> SetupAsync(JsonObject? workflow, bool aiReview = true)
    {
        var cms = await CreateAsync();
        var policy = J($$"""{ "enabled": {{(aiReview ? "true" : "false")}}, "spot_check_rate": 0 }""");
        if (workflow is not null) policy["workflow"] = workflow.DeepClone();
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo", policy), WriteOptions.Default);
        return cms;
    }

    private static async Task<ReviewPathView> PathAsync(TestCms cms, string url)
    {
        var path = (await new GetReview(cms.Ctx).ExecuteAsync(cms.Admin, url, "demo")).Path;
        Assert.NotNull(path);
        return path;
    }

    [Fact]
    public async Task Without_rules_the_site_default_path_shows_checks_ai_review_and_auto_publish()
    {
        var cms = await SetupAsync(null);
        var path = await PathAsync(cms, "/");

        Assert.Null(path.Class);
        Assert.Equal("Site default", path.Name);
        Assert.Contains("no workflow rules", path.Reason);
        Assert.True(path.AiReview);
        Assert.Equal("auto", path.Publish);
        Assert.Equal(["Checks", "AI review", "Publishes on its own"], path.Steps.Select(s => s.Label));
        Assert.Contains("depending on what failed", path.Steps[2].Detail);
    }

    [Fact]
    public async Task With_ai_review_off_a_person_decides()
    {
        var cms = await SetupAsync(null, aiReview: false);
        var path = await PathAsync(cms, "/");

        Assert.False(path.AiReview);
        Assert.Equal(("people", 1), (path.Publish, path.Approvals));
        Assert.Equal(["Checks", "An approver decides"], path.Steps.Select(s => s.Label));
    }

    [Fact]
    public async Task A_matching_class_sets_the_path_and_says_why()
    {
        var cms = await SetupAsync(Rules);

        // The demo home page is a LandingPage: AI review is off for that class, so one person decides.
        var home = await PathAsync(cms, "/");
        Assert.Equal(("landing", "Landing pages"), (home.Class, home.Name));
        Assert.Equal("Matched by page type LandingPage.", home.Reason);
        Assert.Equal(["Checks", "An approver decides"], home.Steps.Select(s => s.Label));

        // A page under /legal needs two different people.
        await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/legal", "Legal", "Legal notices.", "LandingPage"), WriteOptions.Default);
        var legal = await PathAsync(cms, "/legal");
        Assert.Equal(("policy-legal", 2), (legal.Class, legal.Approvals));
        Assert.Equal("Matched by section /legal.", legal.Reason);
        Assert.Equal("2 approvers decide", legal.Steps[^1].Label);

        // Under /products the class publishes on its own above its bar, and returns to the author otherwise.
        await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/products", "Products", "What we sell.", "LandingPage"), WriteOptions.Default);
        var products = await PathAsync(cms, "/products");
        Assert.Equal(("auto", 92, "return"), (products.Publish, products.Bar, products.OnFail));
        Assert.Contains("92 or more", products.Steps[1].Detail);
        Assert.Contains("comes back to you", products.Steps[2].Detail);
    }

    [Fact]
    public void A_stricter_live_class_is_named_as_the_reason()
    {
        var rules = WorkflowRules.Parse(Rules)!;
        var legal = rules.Classes.Single(c => c.Id == "policy-legal");
        var path = ReviewPathView.For(new ReviewPolicy(Enabled: true, Workflow: rules), new WorkflowRoute(legal, "section /legal", FromLive: true));

        Assert.True(path.FromLive);
        Assert.Equal("The live version is in Policy and legal, which is stricter, so this edit stays on that path.", path.Reason);
        Assert.Equal(["Checks", "AI review", "2 approvers decide"], path.Steps.Select(s => s.Label));
    }
}
