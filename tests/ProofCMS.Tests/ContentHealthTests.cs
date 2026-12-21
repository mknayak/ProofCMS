using ProofCMS.Core;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Jobs;
using ProofCMS.Services.Library;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>content_health: counts with the items behind them and a way to fix each, read-only.</summary>
public class ContentHealthTests
{
    private static async Task<TestCms> SiteAsync()
    {
        var cms = await CreateAsync();
        await new ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "lite", WriteOptions.Default);
        await new CreateSection(cms.Ctx).ExecuteAsync(cms.Admin, new SectionInput("demo", "/web", "guides", "Guides"), WriteOptions.Default);
        foreach (var (url, desc) in new[] { ("/guides/one", null), ("/guides/two", new string('x', 170)), ("/guides/three", "Fine.") })
        {
            var id = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, url, desc, "LandingPage"), WriteOptions.Default)).Data.Item.Id;
            await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        }
        return cms;
    }

    [Fact]
    public async Task Missing_and_long_descriptions_are_counted_with_a_fix_that_plans_an_AI_Job()
    {
        var cms = await SiteAsync();
        var h = await new ContentHealth(cms.Ctx).ExecuteAsync(cms.Admin, "demo");
        var missing = h.Checks.Single(c => c.Key == "missing_description");
        Assert.Contains(missing.Items, i => i.Path == "/web/guides/one");
        Assert.Equal(h.LivePages, missing.OutOf);
        Assert.Equal("ai_job", missing.Fix!.Kind);
        Assert.Equal("description", missing.Fix.Target);
        Assert.Single(h.Checks.Single(c => c.Key == "long_description").Items, i => i.Path == "/web/guides/two");
        Assert.InRange(h.SearchReadyPercent, 1, 99);
        Assert.Contains("have a search description", h.Summary);

        // The fix's target plans as it says.
        cms.Ctx.JobWriter = new FakeJobWriter();
        var plan = await new AiJobs(cms.Ctx).PlanAsync(cms.Admin, new AiJobInput("demo", "Write it.", missing.Fix.Target!, Path: missing.Fix.Path), WriteOptions.Default);
        Assert.Contains(plan.Data.Changes, c => c["path"]!.ToString() == "/web/guides/one");
    }

    [Fact]
    public async Task Stale_and_returned_drafts_and_waiting_changes_are_listed()
    {
        var cms = await SiteAsync();
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput("/guides/three", Title: "Three, edited", Site: "demo"), WriteOptions.Default);
        cms.Clock.Advance(TimeSpan.FromDays(31));
        var h = await new ContentHealth(cms.Ctx).ExecuteAsync(cms.Admin, "demo");
        var stale = h.Checks.Single(c => c.Key == "stale_drafts");
        Assert.Single(stale.Items);
        Assert.Contains("days ago", stale.Items[0].Detail);
        Assert.Equal("Changes still waiting from before the switch to Lite", h.Checks.Single(c => c.Key == "waiting").Label);
    }

    [Fact]
    public async Task An_author_can_read_it_and_an_outsider_cannot()
    {
        var cms = await SiteAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        Assert.NotEmpty((await new ContentHealth(cms.Ctx).ExecuteAsync(author, "demo")).Checks);
        await new ProofCMS.Services.Admin.ManageUsers(cms.Ctx).InviteAsync(cms.Admin, "nobody@demo.local", "Nobody", WriteOptions.Default);
        var nobody = await cms.CallerAsync("nobody@demo.local");
        await Assert.ThrowsAnyAsync<CmsException>(() => new ContentHealth(cms.Ctx).ExecuteAsync(nobody, "demo"));
    }
}
