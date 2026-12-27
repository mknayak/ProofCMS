using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using ProofCMS.Schema;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Review;
using ProofCMS.Services.Themes;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>
/// The built-in blog package: it needs starter, its posts form series with previous and next links (x-sequence), code keeps its
/// text as written, and its theme layer renders posts like the golden files under Themes/Golden/blog-*.html.
/// </summary>
public class BlogPackageTests
{
    private static async Task<TestCms> CmsWithBlogAsync()
    {
        var cms = await CreateAsync();
        await new ManagePackages(cms.Ctx).InstallAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);
        return cms;
    }

    private static async Task PublishAsync(TestCms cms, string id)
    {
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(id, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);
    }

    private static async Task<string> ItemAsync(TestCms cms, string schema, string name, string fields)
    {
        var id = (await new CreateItem(cms.Ctx).ExecuteAsync(cms.Admin, new CreateItemInput("demo", schema, name, J(fields)), WriteOptions.Default)).Data.Item.Id;
        await PublishAsync(cms, id);
        return id;
    }

    private static async Task<string> PostAsync(TestCms cms, string url, string title, string fields, bool publish = true)
    {
        var id = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, title, null, "BlogPost", J(fields)), WriteOptions.Default)).Data.Item.Id;
        if (publish) await PublishAsync(cms, id);
        return id;
    }

    private static string InSeries(string series, int order, string body = "") =>
        $$"""{ "series": { "ref": "{{series}}" }, "order": {{order}}{{body}} }""";

    [Fact]
    public async Task Blog_installs_after_starter_with_its_schemas_prompts_and_theme_layer()
    {
        var cms = await CmsWithBlogAsync();
        var list = await new ManagePackages(cms.Ctx).ListAsync(cms.Admin, "demo");
        var blog = list.Installed.Single(p => p.Name == "blog");
        Assert.Equal(PackageLibrary.Get("blog").Schemas.Select(s => s.Key), blog.Schemas);
        Assert.Equal("blog", blog.Theme);
        Assert.Equal(3, blog.Prompts.Count);

        var package = PackageLibrary.Get("blog");
        Assert.Equal(new PackageVersion(1, 1, 0), package.Packages["starter"]);
        Assert.Empty(package.Warnings);
        foreach (var s in package.Schemas) Assert.Empty(SchemaDocument.Lint(J(s.Schema.ToJsonString())));
    }

    [Fact]
    public async Task Blog_is_refused_without_starter_and_starter_stays_while_blog_needs_it()
    {
        var cms = await CreateAsync();
        await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("shop", "Shop", ["shop.local"], ["en"], "en", Packages: []), WriteOptions.Default);
        var groups = await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "shop");
        await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, groups.Single(g => g.Roles.Contains(Role.Developer)).Id, ["admin@demo.local"], null, null, WriteOptions.Default);
        var dev = await cms.CallerAsync("admin@demo.local");
        var packages = new ManagePackages(cms.Ctx);

        var refused = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(dev, "shop", "blog", null, WriteOptions.Default));
        Assert.Equal(ErrorCode.Invalid, refused.Code);
        Assert.Contains(refused.Details, d => d.Contains("'starter' 1.1.0 or newer"));
        Assert.Empty((await packages.ListAsync(dev, "shop")).Installed);

        await packages.InstallAsync(dev, "shop", "starter", null, WriteOptions.Default);
        await packages.InstallAsync(dev, "shop", "blog", null, WriteOptions.Default);
        var held = await Assert.ThrowsAsync<CmsException>(() => packages.UninstallAsync(dev, "shop", "starter", WriteOptions.Default));
        Assert.Equal(ErrorCode.Conflict, held.Code);
        Assert.Contains("'blog' needs it", held.Message);

        await packages.UninstallAsync(dev, "shop", "blog", WriteOptions.Default);
        await packages.UninstallAsync(dev, "shop", "starter", WriteOptions.Default);
    }

    [Fact]
    public void Required_packages_must_be_names_with_versions()
    {
        Dictionary<string, string> Package(string requires) => new()
        {
            ["package.json"] = $$"""{ "name": "extra", "version": "1.0.0", "requires": { "features": ["schemas"], "packages": {{requires}} }, "schemas": [] }""",
        };
        Assert.Equal(new PackageVersion(1, 1, 0), PackageFormat.Parse(Package("""{ "starter": "1.1.0" }""")).Packages["starter"]);
        Assert.Contains(Assert.Throws<CmsException>(() => PackageFormat.Parse(Package("""{ "Bad Name": "1.0.0" }"""))).Details, d => d.Contains("not a package name"));
        Assert.Contains(Assert.Throws<CmsException>(() => PackageFormat.Parse(Package("""{ "extra": "1.0.0" }"""))).Details, d => d.Contains("can't require itself"));
        Assert.Contains(Assert.Throws<CmsException>(() => PackageFormat.Parse(Package("""{ "starter": "1.1" }"""))).Details, d => d.Contains("requires.packages.starter"));
        Assert.Contains(Assert.Throws<CmsException>(() => PackageFormat.Parse(Package("""["starter"]"""))).Details, d => d.Contains("must be an object"));
    }

    [Fact]
    public void Code_text_keeps_tags_and_generics_but_not_control_characters()
    {
        Assert.Empty(ContentFormats.Check(ContentFormats.Code, "var list = new List<string>();\n\tif (a < b && c > d) { }\r\n<div class=\"x\">hi</div>"));
        Assert.NotEmpty(ContentFormats.Check(ContentFormats.Code, "bad\u0007bell"));
        Assert.NotEmpty(ContentFormats.Check(ContentFormats.Plain, "List<string>"));
        var code = J(PackageLibrary.Get("blog").Schemas.Single(s => s.Key == "CodeBlock").Schema.ToJsonString());
        Assert.Equal(ContentFormats.Code, ContentFormats.FormatOf(code["properties"]!["code"]!.AsObject()));
    }

    [Fact]
    public void X_sequence_must_name_one_of_the_schemas_own_fields()
    {
        Assert.Empty(SchemaDocument.Lint(J("""{ "type": "object", "x-sequence": "series", "properties": { "series": { "type": "string" } } }""")));
        Assert.Contains(SchemaDocument.Lint(J("""{ "type": "object", "x-sequence": "nope", "properties": { "series": { "type": "string" } } }""")),
            p => p.StartsWith("$.x-sequence"));
        Assert.Contains(SchemaDocument.Lint(J("""{ "type": "object", "x-sequence": 3, "properties": {} }""")), p => p.StartsWith("$.x-sequence"));
    }

    [Fact]
    public async Task Posts_in_a_series_link_to_the_posts_either_side_and_follow_changes()
    {
        var cms = await CmsWithBlogAsync();
        var series = await ItemAsync(cms, "Series", "Design patterns", """{ "title": "Design patterns", "slug": "design-patterns" }""");
        var other = await ItemAsync(cms, "Series", "Other", """{ "title": "Other" }""");
        await PostAsync(cms, "/post-two", "Two", InSeries(series, 2));
        await PostAsync(cms, "/post-one", "One", InSeries(series, 1));
        var draft = await PostAsync(cms, "/post-draft", "Draft", InSeries(series, 3), publish: false);
        await PostAsync(cms, "/post-alone", "Alone", """{ "summary": "In no series." }""");
        await PostAsync(cms, "/post-elsewhere", "Elsewhere", InSeries(other, 1));

        var one = (await cms.LivePageAsync("/post-one"))["sequence"]!;
        Assert.Equal("series", one["field"]!.ToString());
        Assert.Equal(1, (int)one["position"]!);
        Assert.Equal(2, (int)one["count"]!);
        Assert.Null(one["previous"]);
        Assert.Equal("/post-two", one["next"]!["url"]!.ToString());
        Assert.Equal("Two", one["next"]!["title"]!.ToString());
        Assert.Null((await cms.LivePageAsync("/post-alone"))["sequence"]);
        Assert.Equal(1, (int)(await cms.LivePageAsync("/post-elsewhere"))["sequence"]!["count"]!);

        // Publishing the third post rebuilds the post before it, but not posts in other series.
        var elsewhereHash = (await cms.ManifestAsync()).Routes["en"]["/post-elsewhere"].Hash;
        await PublishAsync(cms, draft);
        var two = (await cms.LivePageAsync("/post-two"))["sequence"]!;
        Assert.Equal("/post-draft", two["next"]!["url"]!.ToString());
        Assert.Equal(3, (int)two["count"]!);
        Assert.Equal(elsewhereHash, (await cms.ManifestAsync()).Routes["en"]["/post-elsewhere"].Hash);

        // Moving a post to another series rebuilds both: the old one loses it, the new one gains it.
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput(draft, J(InSeries(other, 2))), WriteOptions.Default);
        await PublishAsync(cms, draft);
        Assert.Null((await cms.LivePageAsync("/post-two"))["sequence"]!["next"]);
        Assert.Equal("/post-draft", (await cms.LivePageAsync("/post-elsewhere"))["sequence"]!["next"]!["url"]!.ToString());

        // Unpublishing does the same.
        await new Unpublish(cms.Ctx).ExecuteAsync(cms.Approver, new UnpublishInput(draft), WriteOptions.Default);
        Assert.Null((await cms.LivePageAsync("/post-elsewhere"))["sequence"]!["next"]);
    }

    [Fact]
    public async Task The_page_tree_lists_posts_in_a_series_in_reading_order()
    {
        var cms = await CmsWithBlogAsync();
        var series = await ItemAsync(cms, "Series", "Patterns", """{ "title": "Patterns" }""");
        await PostAsync(cms, "/mid", "Mid", InSeries(series, 3), publish: false);
        await PostAsync(cms, "/alpha", "Alpha", InSeries(series, 2), publish: false);
        await PostAsync(cms, "/zeta", "Zeta", InSeries(series, 1), publish: false);

        // Studio's navigator reads browse_hierarchy: the posts come in series order (by their order field), not by name.
        var tree = await new Services.Shared.BrowseHierarchy(cms.Ctx).ExecuteAsync(cms.Admin, "demo", Paths.WebRoot, 1, take: 200);
        var posts = tree.Children!.Select(c => c.Item.Name).Where(n => n is "Mid" or "Alpha" or "Zeta").ToList();
        Assert.Equal(new[] { "Zeta", "Alpha", "Mid" }, posts);
    }

    [Fact]
    public async Task The_blog_theme_draws_the_series_and_loads_mermaid_only_where_a_diagram_is()
    {
        var cms = await CmsWithBlogAsync();
        var series = await ItemAsync(cms, "Series", "Patterns", """{ "title": "Patterns" }""");
        var author = await ItemAsync(cms, "Author", "Ana", """{ "name": "Ana Lee", "bio": "Writes about .NET." }""");
        await PostAsync(cms, "/post-one", "One", InSeries(series, 1, $$""", "author": { "ref": "{{author}}" }, "zones": { "body": [ { "id": "c1", "type": "CodeBlock", "inline": { "language": "csharp", "code": "var x = new List<string>();" } } ] }"""));
        await PostAsync(cms, "/post-two", "Two", InSeries(series, 2, """, "zones": { "body": [ { "id": "d1", "type": "Diagram", "inline": { "kind": "mermaid", "source": "graph TD; A-->B" } } ] }"""));
        await new ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);

        var one = cms.Target.Text(Keys.Html("demo", "/post-one"));
        Assert.Contains("<p class=\"blog-series-label\">Part 1 of 2 in Patterns</p>", one);
        Assert.Contains("<span class=\"blog-meta-author\">By Ana Lee</span>", one);
        Assert.Contains("<code class=\"language-csharp\">var x = new List&lt;string&gt;();</code>", one);
        Assert.Contains("rel=\"next\"", one);
        Assert.Contains("toc.js", one);
        Assert.DoesNotContain("mermaid.js", one);

        var two = cms.Target.Text(Keys.Html("demo", "/post-two"));
        Assert.Contains("<pre class=\"mermaid\">graph TD; A--&gt;B</pre>", two);
        Assert.Contains("mermaid.js", two);
        Assert.Contains("rel=\"prev\"", two);
    }

    // ---- Golden files: the theme layer rendered on its own, from fixed published JSON.

    private static Theme BlogTheme()
    {
        var files = PackageLibrary.Get("blog").Theme!.ToDictionary(f => f.Key, f => f.Value);
        return Theme.Load(files, ThemeLibrary.Find);
    }

    private static string Golden(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Themes", "Golden", name + ".html")).Replace("\r\n", "\n");

    private static PublishedBlock B(string id, string type, string data) => new() { Id = id, Type = type, Source = "inline", Data = J(data) };

    private static PublishedPage Post(string url, string title, string fields, Dictionary<string, List<PublishedBlock>> zones, PublishedSequence? sequence = null) => new()
    {
        Site = "demo", Url = url, Locale = "en", ItemId = "itm_post1", VersionId = "ver_1", Schema = "BlogPost",
        Meta = new PublishedMeta { Title = title, Description = "A post." }, Fields = J(fields), Zones = zones, Sequence = sequence,
    };

    private static string Render(PublishedPage page) =>
        HtmlRenderer.Render(page, Themes.ThemeFixtures.Site(), theme: BlogTheme(), assetUrl: (owner, path) => $"/_theme/{owner.Name}/{path}");

    [Fact]
    public void Blog_theme_renders_a_full_post_like_its_golden_file()
    {
        var page = Post("/blog/patterns/two", "Strategy <pattern> & you", """
            { "summary": "Swap algorithms at run time.", "date": "2026-12-01", "category": "Design", "tags": ["C#", "patterns", 3],
              "image": { "url": "/media/hero.png", "alt": "A \"hero\"", "width": 1200, "height": 630 },
              "author": { "id": "itm_a", "type": "Author", "name": "Ana Lee", "bio": "Writes about .NET & clouds.",
                          "photo": { "url": "/media/ana.jpg", "alt": "Ana" },
                          "links": [ { "_component": "Link", "label": "GitHub", "href": "https://github.com/ana" }, "junk" ] },
              "series": { "id": "itm_s", "type": "Series", "title": "Design patterns", "page": { "id": "itm_sp", "url": "/blog/patterns", "title": "Patterns" } },
              "order": 2 }
            """, new()
        {
            ["body"] = [
                B("r1", "RichText", """{ "body": "## Why\n\nBecause *it* helps.\n\n### Details\n\nMore." }"""),
                B("c1", "CodeBlock", """{ "language": "csharp", "code": "public interface IStrategy<T>\n{\n\tT Run(T input); // a < b && c > d\n}", "caption": "The <interface>" }"""),
                B("c2", "CodeBlock", """{ "code": "plain text" }"""),
                B("t1", "Table", """{ "caption": "Options", "header": ["Name", "Use"], "rows": [ ["Strategy", "Swap <algorithms>"], ["State", "Change behaviour"] ] }"""),
                B("k1", "Callout", """{ "tone": "warning", "title": "Watch out", "body": "Don't **overuse** it." }"""),
                B("k2", "Callout", """{ "tone": "\" onclick=\"x", "body": "Plain note." }"""),
                B("w1", "Takeaways", """{ "items": ["Prefer composition", "Keep strategies small", 7] }"""),
                B("f1", "Figure", """{ "image": { "url": "/media/uml.png", "alt": "UML" }, "caption": "The classes" }"""),
                B("g1", "Diagram", """{ "kind": "mermaid", "source": "graph TD;\n  A[Client] --> B{Strategy}\n  B -->|\"x\"| C<script>", "caption": "Flow" }"""),
            ],
        }, new PublishedSequence
        {
            Field = "series", Position = 2, Count = 3,
            Previous = new PublishedPageLink { Url = "/blog/patterns/one", Title = "One & only" },
            Next = new PublishedPageLink { Url = "/blog/patterns/three", Title = "Three" },
        });
        Assert.Equal(Golden("blog-post"), Render(page));
    }

    [Fact]
    public void Blog_theme_renders_a_bare_post_and_other_pages_like_the_default_theme()
    {
        var bare = Post("/blog/bare", "Bare", "{}", new() { ["body"] = [B("r1", "RichText", """{ "body": "Just text." }""")] });
        Assert.Equal(Golden("blog-bare"), Render(bare));

        // A page that isn't a post keeps the default layout, with the blog styles linked.
        var landing = Themes.ThemeFixtures.Cases().Single(c => c.Name == "hero-and-zones");
        var html = HtmlRenderer.Render(landing.Page, landing.Site, landing.CanonicalBase, landing.Preview, landing.Renderers, landing.FormsBaseUrl,
            BlogTheme(), (owner, path) => $"/_theme/{owner.Name}/{path}");
        var expected = Golden("hero-and-zones").Replace("</style>\n", "</style>\n<link rel=\"stylesheet\" href=\"/_theme/blog/blog.css\">\n");
        Assert.Equal(expected, html);
    }
}
