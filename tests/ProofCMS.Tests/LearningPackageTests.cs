using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using ProofCMS.Schema;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Learning;
using ProofCMS.Services.Library;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Review;
using ProofCMS.Services.Schemas;
using ProofCMS.Services.Themes;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>
/// The built-in learning package: it needs blog, owns Quiz pages and the quiz prompt, and its theme layer (on the blog layer) links a
/// post to its quiz. Quiz pages don't carry their answers: ProofCMS marks a reader's picks against the live quiz.
/// </summary>
public class LearningPackageTests
{
    private static async Task<TestCms> CmsWithLearningAsync()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        await packages.InstallAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);
        await packages.InstallAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default);
        return cms;
    }

    /// <summary>The site's quiz field on BlogPost, as the package README gives it.</summary>
    private static async Task AddQuizFieldAsync(TestCms cms)
    {
        var json = J("""{ "x-extends": "BlogPost", "properties": { "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }""");
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "BlogPost", "Blog post", "page", json), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", "BlogPost"), WriteOptions.Default);
    }

    private static async Task PublishAsync(TestCms cms, string id)
    {
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(id, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);
    }

    private static async Task<string> PageAsync(TestCms cms, string url, string title, string schema, string fields, bool publish = true)
    {
        var id = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, title, null, schema, J(fields)), WriteOptions.Default)).Data.Item.Id;
        if (publish) await PublishAsync(cms, id);
        return id;
    }

    private const string Questions = """
        [ { "question": "What does DI stand for?", "options": ["Dependency injection", "Direct input"], "correct_index": 0,
            "explanation": "It hands a class what it needs <from outside>." },
          { "question": "Which lifetime makes one instance per request?", "options": ["Singleton", "Scoped", "Transient<T>"], "correct_index": 1 } ]
        """;

    private static Dictionary<string, string> Picks(params (string Key, string Value)[] picks) => picks.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public async Task Learning_installs_after_blog_with_Quiz_its_prompt_and_a_theme_on_the_blog_theme()
    {
        var package = PackageLibrary.Get("learning");
        Assert.Empty(package.Warnings);
        Assert.Equal(new PackageVersion(1, 0, 0), package.Packages["blog"]);
        foreach (var s in package.Schemas) Assert.Empty(SchemaDocument.Lint(J(s.Schema.ToJsonString())));
        Assert.Equal(["write-quiz"], package.Prompts.Select(p => p.Key));

        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        var refused = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default));
        Assert.Contains(refused.Details, d => d.Contains("'blog' 1.0.0 or newer"));

        await packages.InstallAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);
        await packages.InstallAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default);
        var installed = (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "learning");
        Assert.Equal(["Quiz"], installed.Schemas);
        Assert.Equal("learning", installed.Theme);
        var theme = (await new ManageThemes(cms.Ctx).ListAsync(cms.Admin, "demo")).Site.Single(t => t.Name == "learning");
        Assert.Equal("blog", theme.Versions.Single().Extends);
    }

    [Fact]
    public async Task Quiz_pages_leave_the_answers_out_and_ProofCMS_marks_them_against_the_live_quiz()
    {
        var cms = await CmsWithLearningAsync();
        await AddQuizFieldAsync(cms);
        var post = await PageAsync(cms, "/di", "Dependency injection", "BlogPost", """{ "summary": "Why it helps." }""");
        var quiz = await PageAsync(cms, "/di-quiz", "DI quiz", "Quiz", $$"""{ "summary": "Ten minutes on DI.", "post": { "ref": "{{post}}" }, "questions": {{Questions}} }""");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput(post, J($$"""{ "summary": "Why it helps.", "quiz": { "ref": "{{quiz}}" } }""")), WriteOptions.Default);
        await PublishAsync(cms, post);
        await new ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default);

        var html = cms.Target.Text(Keys.Html("demo", "/di"));
        Assert.Contains("<aside class=\"quiz-link\"><p class=\"quiz-link-title\">Test yourself</p><a href=\"/di-quiz\">DI quiz</a></aside>", html);
        Assert.Contains("learning.css", html);
        Assert.DoesNotContain("quiz.js", html);

        var page = cms.Target.Text(Keys.Html("demo", "/di-quiz"));
        Assert.Contains($"<form class=\"quiz\" data-quiz method=\"post\" action=\"/quiz/demo/{quiz}\">", page);
        Assert.Contains("<fieldset class=\"quiz-question\" data-question=\"2\">", page);
        Assert.Contains("<label class=\"quiz-option\"><input type=\"radio\" name=\"q2\" value=\"2\"> Transient&lt;T&gt;</label>", page);
        Assert.DoesNotContain("correct", page);
        Assert.DoesNotContain("from outside", page);
        Assert.Contains("<a href=\"/di\">Back to Dependency injection</a>", page);
        Assert.Contains("quiz.js", page);

        var check = new CheckQuiz(cms.Ctx);
        var r = await check.ExecuteAsync(new CheckQuizInput("demo", quiz, Picks(("q1", "0"), ("q2", "0"))));
        Assert.False(r.NotFound);
        Assert.Equal((1, 2), (r.Right, r.Total));
        Assert.Equal("You got 1 of 2 right.", r.Message);
        Assert.Equal(new QuizMark(1, 0, 0, true, "It hands a class what it needs <from outside>."), r.Marks[0]);
        Assert.Equal(new QuizMark(2, 0, 1, false, null), r.Marks[1]);

        // A new draft changes nothing until it is live.
        var changed = Questions.Replace("\"correct_index\": 1", "\"correct_index\": 0");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput(quiz, J($$"""{ "summary": "Ten minutes on DI.", "questions": {{changed}} }""")), WriteOptions.Default);
        Assert.Equal(1, (await check.ExecuteAsync(new CheckQuizInput("demo", quiz, Picks(("q1", "0"), ("q2", "0"))))).Right);

        // Only live quizzes on that site: not a draft-only quiz, another site's address, or a page with no questions.
        var draftOnly = await PageAsync(cms, "/draft-quiz", "Draft quiz", "Quiz", $$"""{ "questions": {{Questions}} }""", publish: false);
        Assert.True((await check.ExecuteAsync(new CheckQuizInput("demo", draftOnly, Picks()))).NotFound);
        Assert.True((await check.ExecuteAsync(new CheckQuizInput("other", quiz, Picks()))).NotFound);
        Assert.True((await check.ExecuteAsync(new CheckQuizInput("demo", post, Picks()))).NotFound);
        Assert.True((await check.ExecuteAsync(new CheckQuizInput("demo", "itm_nope", Picks()))).NotFound);
    }

    [Fact]
    public void Marking_ignores_picks_that_name_no_option()
    {
        var fields = J($$"""{ "questions": {{Questions}} }""");
        var r = CheckQuiz.Mark(fields, Picks(("q1", "x"), ("q2", "9"), ("q3", "0")))!;
        Assert.Equal(0, r.Right);
        Assert.All(r.Marks, m => Assert.Null(m.Picked));
        Assert.Null(CheckQuiz.Mark(J("""{ "summary": "No questions" }"""), Picks()));
        Assert.Equal(1, CheckQuiz.Mark(J("""{ "questions": [ { "question": "Bad", "options": ["a"], "correct_index": 3 }, { "question": "Ok", "options": ["a", "b"], "correct_index": 1 } ] }"""), Picks(("q2", "1")))!.Right);
    }

    [Fact]
    public void A_post_without_a_quiz_renders_like_the_blog_theme_with_the_learning_styles()
    {
        var blog = Theme.Load(PackageLibrary.Get("blog").Theme!.ToDictionary(f => f.Key, f => f.Value), ThemeLibrary.Find);
        var learning = Theme.Load(PackageLibrary.Get("learning").Theme!.ToDictionary(f => f.Key, f => f.Value), n => n == "blog" ? blog : ThemeLibrary.Find(n));
        var page = new PublishedPage
        {
            Site = "demo", Url = "/blog/bare", Locale = "en", ItemId = "itm_post1", VersionId = "ver_1", Schema = "BlogPost",
            Meta = new PublishedMeta { Title = "Bare", Description = "A post." }, Fields = J("{}"),
            Zones = new() { ["body"] = [new PublishedBlock { Id = "r1", Type = "RichText", Source = "inline", Data = J("""{ "body": "Just text." }""") }] },
        };
        var html = HtmlRenderer.Render(page, Themes.ThemeFixtures.Site(), theme: learning, assetUrl: (owner, path) => $"/_theme/{owner.Name}/{path}");
        var golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Themes", "Golden", "blog-bare.html")).Replace("\r\n", "\n");
        Assert.Equal(golden.Replace("<link rel=\"stylesheet\" href=\"/_theme/blog/blog.css\">\n",
            "<link rel=\"stylesheet\" href=\"/_theme/blog/blog.css\">\n<link rel=\"stylesheet\" href=\"/_theme/learning/learning.css\">\n"), html);
    }

    [Fact]
    public async Task Content_health_lists_live_posts_that_no_quiz_tests()
    {
        var blogOnly = await CreateAsync();
        await new ManagePackages(blogOnly.Ctx).InstallAsync(blogOnly.Admin, "demo", "blog", null, WriteOptions.Default);
        Assert.DoesNotContain((await new ContentHealth(blogOnly.Ctx).ExecuteAsync(blogOnly.Admin, "demo")).Checks, c => c.Key == "posts_without_quiz");

        var cms = await CmsWithLearningAsync();
        var tested = await PageAsync(cms, "/di", "Dependency injection", "BlogPost", """{ "summary": "Why it helps." }""");
        await PageAsync(cms, "/di-quiz", "DI quiz", "Quiz", $$"""{ "post": { "ref": "{{tested}}" }, "questions": {{Questions}} }""");
        var plain = await PageAsync(cms, "/plain", "Plain", "BlogPost", """{ "summary": "No quiz yet." }""");
        await PageAsync(cms, "/draft", "Draft", "BlogPost", """{ "summary": "Not live." }""", publish: false);

        var check = (await new ContentHealth(cms.Ctx).ExecuteAsync(cms.Admin, "demo")).Checks.Single(c => c.Key == "posts_without_quiz");
        Assert.Equal((1, 2), (check.Count, check.OutOf));
        Assert.Equal(plain, check.Items.Single().ItemId);
    }
}
