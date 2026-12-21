using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using ProofCMS.Schema;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Review;
using ProofCMS.Services.Schemas;
using ProofCMS.Services.Shared;
using ProofCMS.Services.Themes;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>
/// The built-in techwayfit package: it needs learning (which needs blog and owns Quiz pages), adds lesson prompts, and its theme layer
/// extends the learning layer, which extends the blog layer, drawing reading time once the site adds that field to BlogPost.
/// </summary>
public class TechWayFitPackageTests
{
    private static async Task<TestCms> CmsWithTechWayFitAsync()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        await packages.InstallAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);
        await packages.InstallAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default);
        await packages.InstallAsync(cms.Admin, "demo", "techwayfit", null, WriteOptions.Default);
        return cms;
    }

    /// <summary>The BlogPost extension exactly as the package's developer prompt gives it, so the prompt can't drift from what works.</summary>
    private static JsonObject PostFieldsFromPrompt()
    {
        var body = PackageLibrary.Get("techwayfit").Prompts.Single(p => p.Key == "add-post-fields").Body;
        var start = body.IndexOf("{ \"x-extends\"", StringComparison.Ordinal);
        var end = body.IndexOf("} } }", start, StringComparison.Ordinal) + "} } }".Length;
        return J(body[start..end]);
    }

    private static async Task AddPostFieldsAsync(TestCms cms)
    {
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "BlogPost", "Blog post", "page", PostFieldsFromPrompt()), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", "BlogPost"), WriteOptions.Default);
    }

    private static async Task PublishAsync(TestCms cms, string id)
    {
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(id, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);
    }

    private static async Task<string> PageAsync(TestCms cms, string url, string title, string schema, string fields)
    {
        string id;
        try { id = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, title, null, schema, J(fields)), WriteOptions.Default)).Data.Item.Id; }
        catch (CmsException e) { throw new InvalidOperationException($"{url}: {e.Message} {string.Join("; ", e.Details)}", e); }
        await PublishAsync(cms, id);
        return id;
    }

    private const string Questions = """
        [ { "question": "What does DI stand for?", "options": ["Dependency injection", "Direct input"], "correct_index": 0,
            "explanation": "It hands a class what it needs <from outside>." },
          { "question": "Which lifetime makes one instance per request?", "options": ["Singleton", "Scoped", "Transient<T>"], "correct_index": 1 } ]
        """;

    [Fact]
    public async Task TechWayFit_installs_after_learning_with_its_prompts_and_a_theme_on_the_learning_theme()
    {
        var package = PackageLibrary.Get("techwayfit");
        Assert.Empty(package.Warnings);
        Assert.Equal(new PackageVersion(1, 0, 0), package.Packages["learning"]);
        Assert.Empty(package.Schemas);
        Assert.Equal(["add-post-fields", "write-lesson"], package.Prompts.Select(p => p.Key));
        Assert.Equal([Role.Developer], package.Prompts.Single(p => p.Key == "add-post-fields").Roles);

        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        var refused = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(cms.Admin, "demo", "techwayfit", null, WriteOptions.Default));
        Assert.Contains(refused.Details, d => d.Contains("'learning' 1.0.0 or newer"));

        await packages.InstallAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);
        await packages.InstallAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default);
        await packages.InstallAsync(cms.Admin, "demo", "techwayfit", null, WriteOptions.Default);
        var installed = (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "techwayfit");
        Assert.Empty(installed.Schemas);
        Assert.Equal("techwayfit", installed.Theme);
        var theme = (await new ManageThemes(cms.Ctx).ListAsync(cms.Admin, "demo")).Site.Single(t => t.Name == "techwayfit");
        Assert.Equal("learning", theme.Versions.Single().Extends);

        var held = await Assert.ThrowsAsync<CmsException>(() => packages.UninstallAsync(cms.Admin, "demo", "learning", WriteOptions.Default));
        Assert.Contains("'techwayfit' needs it", held.Message);
    }

    [Fact]
    public async Task Posts_show_reading_time_and_their_quiz_with_the_learning_layer_underneath()
    {
        var cms = await CmsWithTechWayFitAsync();
        await AddPostFieldsAsync(cms);
        var post = await PageAsync(cms, "/di", "Dependency injection", "BlogPost", """{ "summary": "Why it helps.", "reading_time": 7 }""");
        var quiz = await PageAsync(cms, "/di-quiz", "DI quiz", "Quiz", $$"""{ "summary": "Ten minutes on DI.", "post": { "ref": "{{post}}" }, "questions": {{Questions}} }""");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput(post, J($$"""{ "summary": "Why it helps.", "reading_time": 7, "quiz": { "ref": "{{quiz}}" } }""")), WriteOptions.Default);
        await PublishAsync(cms, post);
        await PageAsync(cms, "/plain", "Plain", "BlogPost", """{ "summary": "No extras." }""");

        // A quiz needs at least one question, each with a right answer.
        await Assert.ThrowsAsync<CmsException>(() => new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin,
            new CreatePageInput("demo", "/empty-quiz", "Empty", null, "Quiz", J("""{ "questions": [ { "question": "No options?" } ] }""")), WriteOptions.Default));

        await new ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "techwayfit", null, WriteOptions.Default);

        var html = cms.Target.Text(Keys.Html("demo", "/di"));
        Assert.Contains("<span class=\"twf-reading-time\">7 min read</span>", html);
        Assert.Contains("<aside class=\"quiz-link\"><p class=\"quiz-link-title\">Test yourself</p><a href=\"/di-quiz\">DI quiz</a></aside>", html);
        Assert.Contains("blog.css", html);       // the blog layer's look and script still come through
        Assert.Contains("learning.css", html);
        Assert.Contains("techwayfit.css", html);
        Assert.Contains("toc.js", html);
        Assert.DoesNotContain("quiz.js", html);

        var plain = cms.Target.Text(Keys.Html("demo", "/plain"));
        Assert.DoesNotContain("min read", plain);
        Assert.DoesNotContain("quiz-link", plain);

        var page = cms.Target.Text(Keys.Html("demo", "/di-quiz"));
        Assert.Contains("<p class=\"quiz-summary\">Ten minutes on DI.</p>", page);
        Assert.Contains("<label class=\"quiz-option\"><input type=\"radio\" name=\"q2\" value=\"2\"> Transient&lt;T&gt;</label>", page);
        Assert.DoesNotContain("data-correct", page);    // the learning layer checks answers on the server
        Assert.DoesNotContain("from outside", page);
        Assert.Contains("<a href=\"/di\">Back to Dependency injection</a>", page);
        Assert.Contains("quiz.js", page);
        Assert.DoesNotContain("toc.js", page);

        // Every asset the pages link was published, the blog layer's included.
        foreach (var asset in new[] { "blog.css", "toc.js", "learning.css", "techwayfit.css", "quiz.js" })
            Assert.Contains(cms.Target.Files.Keys, k => k.StartsWith("demo/html/assets/theme/", StringComparison.Ordinal) && k.EndsWith("/" + asset, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_blog_package_upgrade_keeps_the_sites_post_fields()
    {
        var cms = await CmsWithTechWayFitAsync();
        await AddPostFieldsAsync(cms);
        var info = await new GetSchema(cms.Ctx).ExecuteAsync(cms.Admin, "demo", "BlogPost", includeJson: true);
        var props = info.Json!["properties"]!.AsObject();
        Assert.True(props.ContainsKey("reading_time"));
        Assert.True(props.ContainsKey("quiz"));
        Assert.True(props.ContainsKey("summary"));
    }

    // ---- The theme layer on its own, from fixed published JSON, against the blog layer's golden files.

    private static Theme Layer(string package, Func<string, Theme?> parent) =>
        Theme.Load(PackageLibrary.Get(package).Theme!.ToDictionary(f => f.Key, f => f.Value), parent);

    private static Theme TechWayFitTheme()
    {
        var blog = Layer("blog", ThemeLibrary.Find);
        var learning = Layer("learning", n => n == "blog" ? blog : ThemeLibrary.Find(n));
        return Layer("techwayfit", n => n == "learning" ? learning : ThemeLibrary.Find(n));
    }

    private static string Golden(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Themes", "Golden", name + ".html")).Replace("\r\n", "\n");

    [Fact]
    public void A_post_without_the_extra_fields_renders_like_the_blog_theme_with_the_techwayfit_styles()
    {
        var page = new PublishedPage
        {
            Site = "demo", Url = "/blog/bare", Locale = "en", ItemId = "itm_post1", VersionId = "ver_1", Schema = "BlogPost",
            Meta = new PublishedMeta { Title = "Bare", Description = "A post." }, Fields = J("{}"),
            Zones = new() { ["body"] = [new PublishedBlock { Id = "r1", Type = "RichText", Source = "inline", Data = J("""{ "body": "Just text." }""") }] },
        };
        var html = HtmlRenderer.Render(page, Themes.ThemeFixtures.Site(), theme: TechWayFitTheme(), assetUrl: (owner, path) => $"/_theme/{owner.Name}/{path}");
        var expected = Golden("blog-bare").Replace("<link rel=\"stylesheet\" href=\"/_theme/blog/blog.css\">\n",
            "<link rel=\"stylesheet\" href=\"/_theme/blog/blog.css\">\n<link rel=\"stylesheet\" href=\"/_theme/learning/learning.css\">\n<link rel=\"stylesheet\" href=\"/_theme/techwayfit/techwayfit.css\">\n");
        Assert.NotEqual(Golden("blog-bare"), expected);
        Assert.Equal(expected, html);
    }
}
