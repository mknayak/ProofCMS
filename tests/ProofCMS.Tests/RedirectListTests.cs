using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>The redirect list in site settings: old addresses that were never ProofCMS pages, published with move_page's 301s.</summary>
public class RedirectListTests
{
    private static IReadOnlyList<string> Problems(string json) => SiteRedirects.Parse(JsonNode.Parse(json)).Problems;

    private static async Task<string> PageAsync(TestCms cms, string url, bool publish = true)
    {
        var id = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin,
            new CreatePageInput("demo", url, "Page " + url, null, "LandingPage", J("{}")), WriteOptions.Default)).Data.Item.Id;
        if (publish)
        {
            await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
            var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(id, PublishNow: true), WriteOptions.Default);
            Assert.Equal("succeeded", approved.Data.Publish!.Status);
        }
        return id;
    }

    private static Task<WriteResult<SiteResult>> SettingsAsync(TestCms cms, string settings, bool dryRun = false) =>
        new ManageSite(cms.Ctx).UpdateAsync(cms.Admin, new SiteInput("demo", Settings: J(settings)), dryRun ? WriteOptions.Default with { DryRun = true } : WriteOptions.Default);

    private static async Task<Redirect?> LiveRedirectAsync(TestCms cms, string from) =>
        (await cms.ManifestAsync()).Redirects.SingleOrDefault(r => r.From == from);

    [Fact]
    public void Entries_are_normalised_and_take_a_string_or_an_object()
    {
        var (entries, problems) = SiteRedirects.Parse(JsonNode.Parse("""
            { "/Old-Post/": "/blog/New-Post/", "/temp": { "to": "https://example.com/x?y=1", "status": 302 },
              "/q": "/search?q=a#top", "/perm": { "to": "/kept", "status": 308 } }
            """));
        Assert.Empty(problems);
        Assert.Contains(new SiteRedirects.Entry("/old-post", "/blog/new-post", 301), entries);
        Assert.Contains(new SiteRedirects.Entry("/temp", "https://example.com/x?y=1", 302), entries);
        Assert.Contains(new SiteRedirects.Entry("/q", "/search?q=a#top", 301), entries);
        Assert.Contains(new SiteRedirects.Entry("/perm", "/kept", 308), entries);
        Assert.Empty(SiteRedirects.Parse(null).Entries);
    }

    [Theory]
    [InlineData("""{ "old": "/new" }""", "starting with /")]
    [InlineData("""{ "//evil.com": "/new" }""", "starting with /")]
    [InlineData("""{ "https://x.com/a": "/new" }""", "starting with /")]
    [InlineData("""{ "/a?x=1": "/new" }""", "leave out ?query")]
    [InlineData("""{ "/": "/new" }""", "home page")]
    [InlineData("""{ "/a": "/b", "/A/": "/c" }""", "same address")]
    [InlineData("""{ "/a": "http://x.com" }""", "https")]
    [InlineData("""{ "/a": "https://user:pw@x.com/" }""", "valid https")]
    [InlineData("""{ "/a": "//x.com/b" }""", "path on this site")]
    [InlineData("""{ "/a": "new" }""", "path on this site")]
    [InlineData("""{ "/a": "" }""", "empty")]
    [InlineData("""{ "/a": { "to": "/b", "status": 404 } }""", "isn't a redirect")]
    [InlineData("""{ "/a": { "to": "/b", "status": "301" } }""", "must be a number")]
    [InlineData("""{ "/a": { "to": "/b", "why": "x" } }""", "unknown field 'why'")]
    [InlineData("""{ "/a": 5 }""", "give the new address")]
    [InlineData("""{ "/a": "/A/" }""", "itself")]
    [InlineData("""["/a"]""", "must be an object")]
    public void Bad_entries_are_named_in_plain_words(string json, string expected)
    {
        var problems = Problems(json);
        Assert.Single(problems);
        Assert.Contains(expected, problems[0]);
    }

    [Fact]
    public void A_loop_is_reported_once()
    {
        var problems = Problems("""{ "/a": "/b", "/b": "/c", "/c": "/a", "/d": "/a" }""");
        Assert.Equal(["Redirect loop: /a → /b → /c → /a. Point one of them at a page."], problems);
    }

    [Fact]
    public void Resolve_prefers_the_settings_list_drops_live_pages_and_collapses_chains()
    {
        var moved = new[] { new SiteRedirects.Entry("/old", "/moved", 301), new SiteRedirects.Entry("/same", "/from-move", 301) };
        var listed = new[]
        {
            new SiteRedirects.Entry("/same", "/from-list", 302), new SiteRedirects.Entry("/legacy", "/old", 301),
            new SiteRedirects.Entry("/live", "/elsewhere", 301), new SiteRedirects.Entry("/ext", "https://example.com/", 301),
            new SiteRedirects.Entry("/x", "/y", 301), new SiteRedirects.Entry("/y", "/x", 301),
        };
        var result = SiteRedirects.Resolve(moved, listed, new HashSet<string> { "/live" });
        Assert.Equal(
        [
            new("/ext", "https://example.com/", 301), new("/legacy", "/moved", 301),
            new("/old", "/moved", 301), new("/same", "/from-list", 302),
        ], result);
    }

    [Fact]
    public async Task Adding_entries_on_a_published_site_puts_them_live_at_once_and_null_removes_one()
    {
        var cms = await CreateAsync();
        await PageAsync(cms, "/about");

        var added = await SettingsAsync(cms, """{ "redirects": { "/about-us": "/about", "/team": { "to": "https://example.com/team", "status": 302 } } }""");
        Assert.Contains("Redirects: 2 in the list (2 added, 0 changed, 0 removed).", added.Summary);
        Assert.EndsWith("The redirects are live.", added.Summary);
        Assert.Equal(new Redirect("/about-us", "/about", 301), await LiveRedirectAsync(cms, "/about-us"));
        Assert.Equal(new Redirect("/team", "https://example.com/team", 302), await LiveRedirectAsync(cms, "/team"));
        Assert.Contains("\"/about-us\"", cms.Target.Text(Keys.Redirects("demo")));
        Assert.NotNull(await cms.LivePageAsync("/about")); // the page itself is still live

        var removed = await SettingsAsync(cms, """{ "redirects": { "/team": null } }""");
        Assert.Contains("(0 added, 0 changed, 1 removed)", removed.Summary);
        Assert.Null(await LiveRedirectAsync(cms, "/team"));
        Assert.NotNull(await LiveRedirectAsync(cms, "/about-us"));
    }

    [Fact]
    public async Task Other_settings_changes_leave_the_redirects_alone()
    {
        var cms = await CreateAsync();
        await PageAsync(cms, "/about");
        await SettingsAsync(cms, """{ "redirects": { "/about-us": "/about" } }""");
        var other = await SettingsAsync(cms, """{ "tagline": "Hello" }""");
        Assert.DoesNotContain("Redirects", other.Summary);
        Assert.NotNull(await LiveRedirectAsync(cms, "/about-us"));
    }

    [Fact]
    public async Task A_bad_list_is_refused_with_every_problem_and_nothing_is_saved()
    {
        var cms = await CreateAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => SettingsAsync(cms, """{ "redirects": { "/a": "http://x.com", "b": "/c" } }"""));
        Assert.Equal(ErrorCode.Invalid, ex.Code);
        Assert.StartsWith("settings.redirects has 2 problem(s):", ex.Message);
        Assert.Equal(2, ex.Details.Count);

        var site = (await new ManageSite(cms.Ctx).UpdateAsync(cms.Admin, new SiteInput("demo"), WriteOptions.Default)).Data.Site;
        Assert.Null(Json.ParseObject(site.Settings)["redirects"]);
    }

    [Fact]
    public async Task A_dry_run_describes_the_change_and_publishes_nothing()
    {
        var cms = await CreateAsync();
        await PageAsync(cms, "/about");
        var dry = await SettingsAsync(cms, """{ "redirects": { "/about-us": "/about" } }""", dryRun: true);
        Assert.True(dry.DryRun);
        Assert.Contains("1 added", dry.Summary);
        Assert.DoesNotContain("live", dry.Summary);
        Assert.Null(await LiveRedirectAsync(cms, "/about-us"));
    }

    [Fact]
    public async Task A_listed_address_that_is_a_page_is_named_and_the_page_wins()
    {
        var cms = await CreateAsync();
        await PageAsync(cms, "/about");
        await PageAsync(cms, "/pricing");
        var result = await SettingsAsync(cms, """{ "redirects": { "/pricing": "/about" } }""");
        Assert.Contains("1 of them are addresses of pages, which win while they're live: /pricing.", result.Summary);
        Assert.Null(await LiveRedirectAsync(cms, "/pricing"));
        Assert.NotNull(await cms.LivePageAsync("/pricing"));
    }

    [Fact]
    public async Task The_list_wins_over_move_page_and_chains_end_at_the_moved_page()
    {
        var cms = await CreateAsync();
        var id = await PageAsync(cms, "/old");
        await new MovePage(cms.Ctx).ExecuteAsync(cms.Admin, new MovePageInput(id, "/new"), WriteOptions.Default);
        await new Publish(cms.Ctx).ExecuteAsync(cms.Approver, new PublishInput([id]), WriteOptions.Default);
        await PageAsync(cms, "/other");
        Assert.Equal(new Redirect("/old", "/new", 301), await LiveRedirectAsync(cms, "/old"));

        await SettingsAsync(cms, """{ "redirects": { "/legacy": "/old", "/old": { "to": "/other", "status": 302 } } }""");
        Assert.Equal(new Redirect("/old", "/other", 302), await LiveRedirectAsync(cms, "/old"));
        Assert.Equal(new Redirect("/legacy", "/other", 301), await LiveRedirectAsync(cms, "/legacy"));

        await SettingsAsync(cms, """{ "redirects": { "/old": null } }""");
        Assert.Equal(new Redirect("/old", "/new", 301), await LiveRedirectAsync(cms, "/old")); // move_page's again
        Assert.Equal(new Redirect("/legacy", "/new", 301), await LiveRedirectAsync(cms, "/legacy"));
    }

    [Fact]
    public async Task A_new_site_with_a_list_gets_it_on_its_first_publish()
    {
        var cms = await CreateAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => new ManageSite(cms.Ctx).CreateAsync(cms.Admin,
            new SiteInput("bad", Settings: J("""{ "redirects": { "/a": "/a" } }""")), WriteOptions.Default));
        Assert.Contains("redirects to itself", ex.Message);

        var fresh = (await new ManageSite(cms.Ctx).CreateAsync(cms.Admin,
            new SiteInput("fresh", Settings: J("""{ "redirects": { "/old-home": "/" } }""")), WriteOptions.Default)).Data.Site;
        var update = await new ManageSite(cms.Ctx).UpdateAsync(cms.Admin,
            new SiteInput("fresh", Settings: J("""{ "redirects": { "/older": "/" } }""")), WriteOptions.Default);
        Assert.EndsWith("They go live with the site's first publish.", update.Summary);

        var job = await cms.Ctx.Publisher.PublishAsync(new PublishRequest(fresh.Id, [], true, cms.Admin.UserId));
        Assert.Equal(PublishJobStatus.Succeeded, job.Status);
        var m = await cms.ManifestAsync("fresh");
        Assert.Equal([new Redirect("/older", "/", 301), new Redirect("/old-home", "/", 301)], m.Redirects.OrderByDescending(r => r.From).ToList());
    }
}
