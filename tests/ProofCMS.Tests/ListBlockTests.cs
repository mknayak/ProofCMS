using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Schema;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Services.Schemas;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>The list block (PostList): a query run at publish over published pages, kept current as pages come and go.</summary>
public class ListBlockTests
{
    private const string PostSchema = """
        { "type": "object",
          "properties": {
            "summary": { "type": "string" }, "date": { "type": "string" }, "order": { "type": "integer" },
            "tags": { "type": "array", "items": { "type": "string" } }, "category": { "type": "string" } },
          "x-zones": { "main": { "allow": ["RichText"], "max": 10 } } }
        """;

    private static async Task<TestCms> CmsWithPostsAsync()
    {
        var cms = await CreateAsync();
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "Post", "Post", "page", J(PostSchema)), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", "Post"), WriteOptions.Default);
        return cms;
    }

    private static async Task<string> PageAsync(TestCms cms, string url, string title, string schema, string fields, bool publish = true, string? description = null)
    {
        var id = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, title, description, schema, J(fields)), WriteOptions.Default)).Data.Item.Id;
        if (publish) await PublishAsync(cms, id);
        return id;
    }

    private static async Task PublishAsync(TestCms cms, string id)
    {
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(id, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);
    }

    private static string ListPage(string list) => $$"""{ "zones": { "main": [ { "id": "list1", "type": "PostList", "inline": {{list}} } ] } }""";

    private static async Task<JsonArray> ItemsAsync(TestCms cms, string url) =>
        (await cms.LivePageAsync(url))["zones"]!["main"]![0]!["data"]!["items"]!.AsArray();

    private static string[] Urls(JsonArray items) => items.Select(i => i!["url"]!.ToString()).ToArray();

    [Fact]
    public async Task Publish_lists_published_pages_newest_first_and_never_drafts()
    {
        var cms = await CmsWithPostsAsync();
        await PageAsync(cms, "/first", "First post", "Post", """{ "date": "2026-01-10", "summary": "The first one." }""");
        await PageAsync(cms, "/second", "Second post", "Post", """{ "date": "2026-03-02" }""", description: "Meta description wins.");
        await PageAsync(cms, "/draft", "Draft post", "Post", """{ "date": "2026-06-01" }""", publish: false);
        var blog = await PageAsync(cms, "/blog", "Blog", "LandingPage", ListPage("""{ "heading": "Latest", "source": "latest", "schema": "Post" }"""));

        var items = await ItemsAsync(cms, "/blog");
        Assert.Equal(["/second", "/first"], Urls(items));
        Assert.Equal("Second post", items[0]!["title"]!.ToString());
        Assert.Equal("2026-03-02", items[0]!["date"]!.ToString());
        Assert.Equal("Meta description wins.", items[0]!["summary"]!.ToString());
        Assert.Equal("The first one.", items[1]!["summary"]!.ToString());
        Assert.Null(items[0]!["image"]); // not asked for

        var html = cms.Target.Text(Keys.Html("demo", "/blog"));
        Assert.Contains("<h2>Latest</h2>", html);
        Assert.Contains("<ul class=\"lc-posts\">", html);
        Assert.Contains("<a href=\"/second\">Second post</a>", html);
        Assert.Contains("<time datetime=\"2026-03-02\">", html);
        Assert.DoesNotContain("Draft post", html);
        Assert.Contains(">March 2, 2026</time>", html);

        Assert.Equal([PostLists.SchemaKey("Post")], (await cms.ManifestAsync()).Lists[blog]);
    }

    [Fact]
    public async Task Publishing_and_unpublishing_a_matching_page_rebuilds_the_list()
    {
        var cms = await CmsWithPostsAsync();
        await PageAsync(cms, "/first", "First post", "Post", """{ "date": "2026-01-10" }""");
        await PageAsync(cms, "/blog", "Blog", "LandingPage", ListPage("""{ "source": "latest", "schema": "Post" }"""));
        var other = await PageAsync(cms, "/about", "About", "LandingPage", """{ "zones": { "main": [ { "id": "b1", "type": "RichText", "inline": { "body": "Hi" } } ] } }""");
        var aboutHash = (await cms.ManifestAsync()).Routes["en"]["/about"].Hash;

        var newest = await PageAsync(cms, "/newest", "Newest post", "Post", """{ "date": "2026-11-30" }""");
        Assert.Equal(["/newest", "/first"], Urls(await ItemsAsync(cms, "/blog")));
        Assert.Contains("Newest post", cms.Target.Text(Keys.Html("demo", "/blog")));
        Assert.Equal(aboutHash, (await cms.ManifestAsync()).Routes["en"]["/about"].Hash); // unrelated pages untouched

        await new Unpublish(cms.Ctx).ExecuteAsync(cms.Approver, new UnpublishInput(newest), WriteOptions.Default);
        Assert.Equal(["/first"], Urls(await ItemsAsync(cms, "/blog")));
        Assert.DoesNotContain("Newest post", cms.Target.Text(Keys.Html("demo", "/blog")));
        Assert.NotNull(other);
    }

    [Fact]
    public async Task Tag_and_category_lists_match_ignoring_case_with_order_limit_and_show()
    {
        var cms = await CmsWithPostsAsync();
        await PageAsync(cms, "/b", "Bravo", "Post", """{ "tags": ["AI", "cloud"], "category": "Guides", "order": 2 }""");
        await PageAsync(cms, "/a", "Alpha", "Post", """{ "tags": ["ai"], "category": "News", "order": 3 }""");
        await PageAsync(cms, "/c", "Charlie", "Post", """{ "tags": ["cloud"], "category": "guides", "order": 1 }""");

        await PageAsync(cms, "/tagged", "Tagged", "LandingPage", ListPage("""{ "source": "tag", "schema": "Post", "match": "ai", "order": "title_asc", "show": ["title"] }"""));
        var tagged = await ItemsAsync(cms, "/tagged");
        Assert.Equal(["/a", "/b"], Urls(tagged));
        Assert.Null(tagged[0]!["date"]);
        Assert.Null(tagged[0]!["summary"]);

        await PageAsync(cms, "/guides", "Guides", "LandingPage", ListPage("""{ "source": "category", "schema": "Post", "match": "Guides", "order": "order_asc" }"""));
        Assert.Equal(["/c", "/b"], Urls(await ItemsAsync(cms, "/guides")));

        await PageAsync(cms, "/top", "Top", "LandingPage", ListPage("""{ "source": "latest", "schema": "Post", "order": "order_asc", "limit": 1 }"""));
        Assert.Equal(["/c"], Urls(await ItemsAsync(cms, "/top")));
    }

    [Fact]
    public async Task Children_lists_follow_pages_that_move_away()
    {
        var cms = await CmsWithPostsAsync();
        var guides = await PageAsync(cms, "/guides", "Guides", "LandingPage", ListPage("""{ "source": "children", "order": "title_asc" }"""));
        await PageAsync(cms, "/guides/setup", "Setup", "Post", "{}");
        var deploy = await PageAsync(cms, "/guides/deploy", "Deploy", "LandingPage", "{}");
        await PageAsync(cms, "/elsewhere", "Elsewhere", "Post", "{}");
        Assert.Equal(["/guides/deploy", "/guides/setup"], Urls(await ItemsAsync(cms, "/guides")));
        Assert.Equal([PostLists.ChildrenKey("/web/guides")], (await cms.ManifestAsync()).Lists[guides]);

        await new MovePage(cms.Ctx).ExecuteAsync(cms.Admin, new MovePageInput(deploy, "/deploy"), WriteOptions.Default);
        await new Publish(cms.Ctx).ExecuteAsync(cms.Approver, new PublishInput([deploy]), WriteOptions.Default);
        Assert.Equal(["/guides/setup"], Urls(await ItemsAsync(cms, "/guides")));
    }

    [Fact]
    public async Task Without_a_date_field_items_are_dated_by_when_they_went_live()
    {
        var cms = await CmsWithPostsAsync();
        await PageAsync(cms, "/older", "Older", "Post", "{}");
        cms.Clock.Advance(TimeSpan.FromDays(2));
        await PageAsync(cms, "/newer", "Newer", "Post", "{}");
        await PageAsync(cms, "/blog", "Blog", "LandingPage", ListPage("""{ "source": "latest", "schema": "Post" }"""));
        var items = await ItemsAsync(cms, "/blog");
        Assert.Equal(["/newer", "/older"], Urls(items));
        Assert.Equal(cms.Clock.UtcNow, DateTimeOffset.Parse(items[0]!["date"]!.ToString()));
        Assert.Contains(">December 3, 2026</time>", cms.Target.Text(Keys.Html("demo", "/blog")));
    }

    [Fact]
    public async Task A_list_with_nothing_to_show_says_so()
    {
        var cms = await CmsWithPostsAsync();
        await PageAsync(cms, "/blog", "Blog", "LandingPage", ListPage("""{ "source": "tag", "schema": "Post", "match": "nothing-yet" }"""));
        Assert.Empty(await ItemsAsync(cms, "/blog"));
        Assert.Contains("Nothing published here yet.", cms.Target.Text(Keys.Html("demo", "/blog")));
    }

    [Fact]
    public void List_schemas_are_zone_blocks_whose_items_come_from_the_query()
    {
        var nested = J("""{ "type": "object", "x-list": true, "x-placement": "nested", "properties": { "source": { "type": "string" } } }""");
        Assert.Contains(SchemaDocument.Lint(nested), p => p.StartsWith("$.x-list"));
        var withItems = J("""{ "type": "object", "x-list": true, "properties": { "items": { "type": "array" } } }""");
        Assert.Contains(SchemaDocument.Lint(withItems), p => p.StartsWith("$.properties.items"));
        var starter = J(ProofCMS.Services.Packages.PackageLibrary.Get("starter").Schemas.Single(s => s.Key == "PostList").Schema.ToJsonString());
        Assert.True(PostLists.IsList(starter));
        Assert.Empty(SchemaDocument.Lint(starter));
        Assert.Contains("PostList", HtmlRenderer.BuiltInRenderers);
    }
}
