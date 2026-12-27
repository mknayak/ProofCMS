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

    /// <summary>
    /// Writes the HTML a layer test rendered next to the test binaries when it differs from the golden file (set
    /// TWF_WRITE_GOLDEN=1 to refresh Themes/Golden after a deliberate change to the theme).
    /// </summary>
    private static void MatchesGolden(string name, string html)
    {
        if (Environment.GetEnvironmentVariable("TWF_WRITE_GOLDEN") is { Length: > 0 } dir)
            File.WriteAllText(Path.Combine(dir, name + ".html"), html);
        Assert.Equal(Golden(name), html);
    }

    private static Site TechWayFitSite() => new()
    {
        Id = "site_1", Key = "demo", Name = "TechWayFit", Settings = """
            { "layout": { "nav": [ { "label": "Articles", "url": "/blogs" }, { "label": "Quizzes", "url": "/quizs" } ], "footer": "© TechWayFit",
                          "cta": { "label": "Start learning", "url": "/blogs" },
                          "footer_nav": [ { "label": "About", "url": "/about-us" }, { "label": "Privacy", "url": "/privacy-policy" }, { "label": "No link" } ] } }
            """,
    };

    private static string Render(PublishedPage page, Site? site = null) =>
        HtmlRenderer.Render(page, site ?? Themes.ThemeFixtures.Site(), theme: TechWayFitTheme(), assetUrl: (owner, path) => $"/_theme/{owner.Name}/{path}");

    [Fact]
    public void A_post_without_the_extra_fields_keeps_the_blog_article_inside_the_techwayfit_page()
    {
        var page = new PublishedPage
        {
            Site = "demo", Url = "/blog/bare", Locale = "en", ItemId = "itm_post1", VersionId = "ver_1", Schema = "BlogPost",
            Meta = new PublishedMeta { Title = "Bare", Description = "A post." }, Fields = J("{}"),
            Zones = new() { ["body"] = [new PublishedBlock { Id = "r1", Type = "RichText", Source = "inline", Data = J("""{ "body": "Just text." }""") }] },
        };
        var html = Render(page);

        // The article itself is the blog layer's, unchanged, so posts render the same content under the new look.
        static string Article(string h) => h[h.IndexOf("<article", StringComparison.Ordinal)..(h.IndexOf("</article>", StringComparison.Ordinal) + "</article>".Length)];
        Assert.Equal(Article(Golden("blog-bare")), Article(html));
        foreach (var css in new[] { "/_theme/blog/blog.css", "/_theme/learning/learning.css", "/_theme/techwayfit/techwayfit.css" })
            Assert.Contains($"<link rel=\"stylesheet\" href=\"{css}\">", html);
        Assert.Contains("<body class=\"twf\">", html);
        // The fixture site's name doesn't end in "Fit", so the brand shows it whole, escaped.
        Assert.Contains("<span class=\"twf-brand-name\">Demo &lt;Site&gt; &amp; Co&#39;s</span>", html);
        Assert.DoesNotContain("twf-header-cta", html);   // no call to action in that site's settings
        Assert.DoesNotContain("twf-footer-nav", html);
        MatchesGolden("techwayfit-bare", html);
    }

    [Fact]
    public void The_home_page_has_the_redesigns_header_hero_cards_and_footer()
    {
        var page = new PublishedPage
        {
            Site = "demo", Url = "/", Locale = "en", ItemId = "itm_home", VersionId = "ver_1", Schema = "LandingPage",
            Meta = new PublishedMeta { Title = "TechWayFit", Description = "Build better." },
            Zones = new()
            {
                ["hero"] = [new PublishedBlock { Id = "h1", Type = "Hero", Source = "inline", Variant = "dark", Data = J("""
                    { "title": "Build better. Code it right.", "subtitle": "Practical engineering articles & quizzes.",
                      "cta": { "_component": "Link", "label": "Explore articles", "kind": "page", "href": "/blogs" } }
                    """) }],
                ["main"] = [new PublishedBlock { Id = "l1", Type = "PostList", Source = "inline", Data = J("""
                    { "heading": "Latest articles", "source": "latest", "schema": "BlogPost", "items": [
                        { "url": "/blogs/ai-security", "title": "AI Security <for> GenAI", "summary": "Prompt injection and its controls.", "date": "2026-12-01",
                          "image": { "url": "/media/sec.png", "alt": "A shield" } },
                        { "url": "/blogs/evals", "title": "Evaluating LLM Systems", "summary": "Golden sets and release gates." },
                        { "url": "/blogs/untitled" } ] }
                    """) }],
            },
        };
        var html = Render(page, TechWayFitSite());

        Assert.Contains("<span class=\"twf-brand-name\">TechWay<span>Fit</span></span>", html);
        Assert.Contains("<a class=\"twf-header-cta\" href=\"/blogs\">Start learning", html);
        Assert.Contains("<h1 class=\"twf-hero-title\">Build better.<br><span>Code it right.</span></h1>", html);
        Assert.Contains("<p class=\"twf-hero-subtitle\">Practical engineering articles &amp; quizzes.</p>", html);
        Assert.Contains("class=\"twf-button\"", html);
        Assert.Contains("learn_better.py", html);                       // no hero image, so the editor art stands in
        Assert.Contains("<h2 class=\"twf-section-title\">Latest articles<span>.</span></h2>", html);
        Assert.Contains("<h3><a href=\"/blogs/ai-security\">AI Security &lt;for&gt; GenAI</a></h3>", html);
        Assert.Contains("twf-card-art twf-card-art-1", html);           // the second post has no picture
        Assert.Contains("<h3><a href=\"/blogs/untitled\">/blogs/untitled</a></h3>", html);
        Assert.Contains("<a href=\"/about-us\">About</a><a href=\"/privacy-policy\">Privacy</a></nav>", html);
        Assert.DoesNotContain("No link", html);
        Assert.Equal(1, html.Split("<h1").Length - 1);                 // the hero's headline is the page's only h1
        MatchesGolden("techwayfit-home", html);
    }

    [Fact]
    public void A_hero_with_an_image_and_one_sentence_shows_the_image_and_the_title_as_written()
    {
        var page = new PublishedPage
        {
            Site = "demo", Url = "/about", Locale = "en", ItemId = "itm_about", VersionId = "ver_1", Schema = "LandingPage",
            Meta = new PublishedMeta { Title = "About" },
            Zones = new() { ["hero"] = [new PublishedBlock { Id = "h1", Type = "Hero", Source = "inline", Data = J("""
                { "title": "About TechWayFit", "image": { "url": "/media/team.png", "alt": "The team" } }
                """) }] },
        };
        var html = Render(page, TechWayFitSite());
        Assert.Contains("<h1 class=\"twf-hero-title\">About TechWayFit</h1>", html);
        Assert.Contains("<div class=\"twf-hero-media\"><img", html);
        Assert.DoesNotContain("learn_better.py", html);
        Assert.DoesNotContain("twf-hero-actions", html);
    }

    [Fact]
    public void Quiz_pages_and_code_blocks_use_the_learning_markup_in_the_new_frame()
    {
        var quiz = new PublishedPage
        {
            Site = "demo", Url = "/quiz/di", Locale = "en", ItemId = "itm_quiz", VersionId = "ver_1", Schema = "Quiz",
            Meta = new PublishedMeta { Title = "DI quiz" },
            Fields = J($$"""{ "summary": "Ten minutes on DI.", "questions": {{Questions}}, "post": { "url": "/di", "title": "Dependency injection" } }"""),
        };
        var html = Render(quiz, TechWayFitSite());
        Assert.Contains("<label class=\"quiz-option\"><input type=\"radio\" name=\"q2\" value=\"2\"> Transient&lt;T&gt;</label>", html);
        Assert.DoesNotContain("from outside", html);
        Assert.Contains("/_theme/learning/quiz.js", html);
        MatchesGolden("techwayfit-quiz", html);

        var post = new PublishedPage
        {
            Site = "demo", Url = "/di", Locale = "en", ItemId = "itm_post", VersionId = "ver_1", Schema = "BlogPost",
            Meta = new PublishedMeta { Title = "DI" }, Fields = J("""{ "reading_time": 7 }"""),
            Zones = new() { ["body"] = [new PublishedBlock { Id = "c1", Type = "CodeBlock", Source = "inline", Data = J("""
                { "language": "csharp", "code": "var x = new List<int>();", "caption": "A list" }
                """) }] },
        };
        var postHtml = Render(post, TechWayFitSite());
        Assert.Contains("<figure class=\"blog-code twf-code\"><div class=\"twf-code-bar\" aria-hidden=\"true\">", postHtml);
        Assert.Contains("<pre><code class=\"language-csharp\">var x = new List&lt;int&gt;();</code></pre><figcaption>A list</figcaption></figure>", postHtml);
        Assert.Contains("<span class=\"twf-reading-time\">7 min read</span>", postHtml);
    }
}
