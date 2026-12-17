using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Services.Shared;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>list_content: Studio's All content list, with where each page stands, filters, sections and paging done on the server.</summary>
public class ContentListTests
{
    /// <summary>
    /// The demo home page (live), plus an Author's pages: /about (draft), and under a Products section /products/alpha (awaiting approval),
    /// /products/beta (live with edits) and /products/gamma (changes requested by the approver).
    /// </summary>
    private static async Task<(TestCms Cms, CallerContext Author)> SetupAsync()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new CreateSection(cms.Ctx).ExecuteAsync(cms.Admin, new SectionInput("demo", "/web", "products", "Products"), WriteOptions.Default);

        async Task<string> Page(string url, string title)
        {
            cms.Clock.Advance(TimeSpan.FromMinutes(1));
            return (await new CreatePage(cms.Ctx).ExecuteAsync(author, new CreatePageInput("demo", url, title, $"{title} page.", "LandingPage"), WriteOptions.Default)).Data.Item.Id;
        }
        async Task<string> Submit(string id)
        {
            cms.Clock.Advance(TimeSpan.FromMinutes(1));
            await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput(id, Site: "demo"), WriteOptions.Default);
            return id; // approve and reject take the item and act on its submitted version
        }

        await Page("/about", "About us");
        await Submit(await Page("/products/alpha", "Alpha"));
        var beta = await Page("/products/beta", "Beta");
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(await Submit(beta), PublishNow: true), WriteOptions.Default);
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput(beta, Title: "Beta, second edition", Site: "demo"), WriteOptions.Default);
        var gamma = await Submit(await Page("/products/gamma", "Gamma"));
        await new Reject(cms.Ctx).ExecuteAsync(cms.Approver, new RejectInput(gamma, "Please add a price."), WriteOptions.Default);
        return (cms, author);
    }

    private static Task<ContentListResult> ListAsync(TestCms cms, CallerContext who, ContentListInput? input = null) =>
        new ListContent(cms.Ctx).ExecuteAsync(who, input ?? new ContentListInput("demo"));

    [Fact]
    public async Task Every_page_shows_where_it_stands_newest_edit_first()
    {
        var (cms, author) = await SetupAsync();
        var list = await ListAsync(cms, author);

        Assert.Equal((5, 5), (list.Total, list.Matched));
        Assert.Equal(["/products/gamma", "/products/beta", "/products/alpha", "/about", "/"], list.Rows.Select(r => r.Url));
        var status = list.Rows.ToDictionary(r => r.Url!, r => (r.Status, r.StatusLabel));
        Assert.Equal(("live", "Live"), status["/"]);
        Assert.Equal(("draft", "Draft, not live"), status["/about"]);
        Assert.Equal(("pending", "Awaiting approval"), status["/products/alpha"]);
        Assert.Equal(("edits", "Live, with edits"), status["/products/beta"]);
        Assert.Equal(("changes", "Changes requested"), status["/products/gamma"]);

        var beta = list.Rows.Single(r => r.Url == "/products/beta");
        Assert.Equal("Beta, second edition", beta.Title); // the draft's title, not the live one
        Assert.Equal(("LandingPage", "/products"), (beta.Schema, beta.Section));
        Assert.Equal(author.UserId, beta.EditedBy);
        Assert.NotEqual(beta.LatestVersionId, beta.LiveVersionId);
    }

    [Fact]
    public async Task Filters_sections_and_counts_describe_the_matching_pages()
    {
        var (cms, author) = await SetupAsync();

        var products = await ListAsync(cms, author, new ContentListInput("demo", Section: "/products", Sort: "title"));
        Assert.Equal(["Alpha", "Beta, second edition", "Gamma"], products.Rows.Select(r => r.Title));
        Assert.Equal((5, 3), (products.Total, products.Matched));

        var top = await ListAsync(cms, author, new ContentListInput("demo", Section: "/", Sort: "address"));
        Assert.Equal(["/", "/about"], top.Rows.Select(r => r.Url));

        var all = await ListAsync(cms, author);
        Assert.Equal([("", "Top level", 2), ("/products", "Products", 3)], all.Sections.Select(x => (x.Key, x.Name, x.Count)));
        Assert.Equal(5, Assert.Single(all.Schemas).Count);
        Assert.Equal(4, all.Editors.Single(e => e.Value == author.UserId).Count);
        Assert.Equal(["live", "edits", "draft", "pending", "changes"], all.Statuses.Select(x => x.Value));

        Assert.Equal("/products/alpha", Assert.Single((await ListAsync(cms, author, new ContentListInput("demo", Status: "pending"))).Rows).Url);
        Assert.Equal("/products/beta", Assert.Single((await ListAsync(cms, author, new ContentListInput("demo", Query: "SECOND"))).Rows).Url);
        Assert.Equal("/about", Assert.Single((await ListAsync(cms, author, new ContentListInput("demo", Query: "/ab"))).Rows).Url);
        var mine = await ListAsync(cms, author, new ContentListInput("demo", EditedBy: "writer@demo.local"));
        Assert.Equal(4, mine.Matched);
        Assert.Equal(1, Assert.Single(mine.Sections, x => x.Key == "").Count); // home was edited by the seed user, not the author
        Assert.Empty((await ListAsync(cms, author, new ContentListInput("demo", Schema: "BlogPost"))).Rows);
    }

    [Fact]
    public async Task Pages_come_in_pages_and_bad_filters_say_what_is_allowed()
    {
        var (cms, author) = await SetupAsync();
        var first = await ListAsync(cms, author, new ContentListInput("demo", Sort: "address", Take: 2));
        var second = await ListAsync(cms, author, new ContentListInput("demo", Sort: "address", Skip: 2, Take: 2));
        Assert.Equal(["/", "/about"], first.Rows.Select(r => r.Url));
        Assert.Equal(["/products/alpha", "/products/beta"], second.Rows.Select(r => r.Url));
        Assert.Equal(5, second.Matched);

        var bad = await Assert.ThrowsAsync<CmsException>(() => ListAsync(cms, author, new ContentListInput("demo", Status: "published")));
        Assert.Contains("live, edits, draft, pending, changes", bad.Message);
        await Assert.ThrowsAsync<CmsException>(() => ListAsync(cms, author, new ContentListInput("demo", Sort: "newest")));
    }
}
