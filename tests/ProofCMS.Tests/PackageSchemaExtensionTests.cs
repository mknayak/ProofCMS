using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Shared;
using ProofCMS.Services.Review;
using ProofCMS.Services.Schemas;
using ProofCMS.Services.Themes;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>
/// A site adds its own fields to a schema a package installed, under the package's key (x-extends naming the schema itself), so the
/// package's theme and lists keep working. A package upgrade puts the site's fields back on top of the new version.
/// </summary>
public class PackageSchemaExtensionTests
{
    private const string Extension = """
        { "x-extends": "BlogPost", "properties": {
            "reading_time": { "type": "integer", "minimum": 1, "maximum": 600, "description": "Minutes to read" },
            "quiz": { "type": "object", "x-ref": { "kind": "content", "schema": "Quiz" } } } }
        """;

    private const string QuizSchema = """
        { "type": "object", "required": ["question"], "properties": {
            "question": { "type": "string", "maxLength": 300, "x-search": "title" },
            "options": { "type": "array", "maxItems": 6, "items": { "type": "string", "maxLength": 200 } },
            "correct_index": { "type": "integer", "minimum": 0, "maximum": 5 } } }
        """;

    /// <summary>The built-in blog package, or (<paramref name="uploaded"/>) a copy uploaded as 'myblog' 1.0.0, so the tests can upgrade it.</summary>
    private static async Task<TestCms> CmsWithExtendedPostAsync(bool uploaded = false)
    {
        var cms = await CreateAsync();
        if (uploaded) await new ManagePackages(cms.Ctx).InstallAsync(cms.Admin, "demo", null, Blog("1.0.0", _ => { }), WriteOptions.Default);
        else await new ManagePackages(cms.Ctx).InstallAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);
        await SaveAsync(cms, "Quiz", "content", QuizSchema);
        await SaveAsync(cms, "BlogPost", "page", Extension);
        return cms;
    }

    private static async Task SaveAsync(TestCms cms, string key, string kind, string json)
    {
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", key, key, kind, J(json)), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", key), WriteOptions.Default);
    }

    private static Task<SchemaInfo> PostSchemaAsync(TestCms cms) => new GetSchema(cms.Ctx).ExecuteAsync(cms.Admin, "demo", "BlogPost", includeJson: true);

    /// <summary>The blog package's files as 'myblog' at <paramref name="version"/>, with BlogPost changed by <paramref name="change"/>.</summary>
    private static Dictionary<string, string> Blog(string version, Action<JsonObject> change)
    {
        var files = PackageLibrary.Files("blog")!.ToDictionary(f => f.Key, f => f.Value);
        var manifest = J(files["package.json"]);
        manifest["name"] = "myblog";
        manifest["version"] = version;
        files["package.json"] = manifest.ToJsonString();
        var post = J(files["schemas/BlogPost.json"]);
        change(post["schema"]!["properties"]!.AsObject());
        files["schemas/BlogPost.json"] = post.ToJsonString();
        return files;
    }

    private static async Task PublishAsync(TestCms cms, string id)
    {
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(id, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);
    }

    [Fact]
    public async Task A_site_adds_fields_to_the_blog_post_and_posts_still_render_with_the_blog_theme()
    {
        var cms = await CmsWithExtendedPostAsync();
        var info = await PostSchemaAsync(cms);
        var props = info.Json!["properties"]!.AsObject();
        Assert.True(props.ContainsKey("summary"));
        Assert.True(props.ContainsKey("reading_time"));
        Assert.True(props.ContainsKey("quiz"));
        Assert.Equal("BlogPost", info.Extends);
        Assert.Equal("blog", info.Json["x-extends"]!["package"]!.ToString());
        Assert.Equal(PackageLibrary.Get("blog").Version.ToString(), info.Json["x-extends"]!["version"]!.ToString());
        Assert.Equal("series", info.Json["x-sequence"]!.ToString());

        var quiz = (await new CreateItem(cms.Ctx).ExecuteAsync(cms.Admin,
            new CreateItemInput("demo", "Quiz", "Q1", J("""{ "question": "What does DI stand for?", "options": ["Dependency injection", "Direct input"], "correct_index": 0 }""")),
            WriteOptions.Default)).Data.Item.Id;
        await PublishAsync(cms, quiz);
        var post = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin,
            new CreatePageInput("demo", "/di", "Dependency injection", null, "BlogPost", J($$"""{ "summary": "Why it helps.", "reading_time": 7, "quiz": { "ref": "{{quiz}}" } }""")),
            WriteOptions.Default)).Data.Item.Id;
        await PublishAsync(cms, post);
        await new ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "blog", null, WriteOptions.Default);

        var html = cms.Target.Text(Keys.Html("demo", "/di"));
        Assert.Contains("blog.css", html);
        Assert.Contains("Dependency injection", html);
    }

    [Fact]
    public async Task A_site_can_add_fields_but_not_redefine_the_package_ones()
    {
        var cms = await CmsWithExtendedPostAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin,
            new SaveSchemaInput("demo", "BlogPost", "BlogPost", "page", J("""{ "x-extends": "BlogPost", "properties": { "summary": { "type": "string" } } }""")),
            WriteOptions.Default));
        Assert.Equal(ErrorCode.Invalid, ex.Code);
        Assert.Contains(ex.Details, d => d.Contains("summary") && d.Contains("already defined by BlogPost"));
    }

    [Fact]
    public async Task Only_a_package_schema_can_be_extended_under_its_own_key()
    {
        var cms = await CreateAsync();
        await SaveAsync(cms, "Note", "content", """{ "type": "object", "properties": { "text": { "type": "string" } } }""");
        var ex = await Assert.ThrowsAsync<CmsException>(() => new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin,
            new SaveSchemaInput("demo", "Note", "Note", "content", J("""{ "x-extends": "Note", "properties": { "mood": { "type": "string" } } }""")),
            WriteOptions.Default));
        Assert.Equal(ErrorCode.Invalid, ex.Code);
        Assert.Contains("no package installed", ex.Message);
    }

    [Fact]
    public async Task An_upgrade_keeps_the_site_fields_on_top_of_the_new_version()
    {
        var cms = await CmsWithExtendedPostAsync(uploaded: true);
        var up = await new ManagePackages(cms.Ctx).UpgradeAsync(cms.Admin, "demo", null,
            Blog("1.1.0", p => p["subtitle"] = J("""{ "type": "string", "maxLength": 200 }""")), false, WriteOptions.Default);

        var step = up.Data.Steps.Single(s => s.Kind == "schema" && s.Key == "BlogPost");
        Assert.Equal("update", step.Change);
        Assert.False(step.Breaking);
        Assert.Contains(step.Changes!, c => c.Contains("Kept demo's own fields: reading_time, quiz"));

        var info = await PostSchemaAsync(cms);
        var props = info.Json!["properties"]!.AsObject();
        Assert.True(props.ContainsKey("subtitle"));
        Assert.True(props.ContainsKey("reading_time"));
        Assert.True(props.ContainsKey("quiz"));
        Assert.Equal("1.1.0", info.Json["x-extends"]!["version"]!.ToString());
    }

    [Fact]
    public async Task An_upgrade_that_adds_a_field_the_site_already_added_is_refused()
    {
        var cms = await CmsWithExtendedPostAsync(uploaded: true);
        var packages = new ManagePackages(cms.Ctx);
        var ex = await Assert.ThrowsAsync<CmsException>(() => packages.UpgradeAsync(cms.Admin, "demo", null,
            Blog("1.1.0", p => p["reading_time"] = J("""{ "type": "integer" }""")), false, WriteOptions.Default));
        Assert.Equal(ErrorCode.Invalid, ex.Code);
        Assert.Contains("demo adds its own fields", ex.Message);
        Assert.Contains(ex.Details, d => d.Contains("reading_time"));
        Assert.Equal("1.0.0", (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "myblog").Version);
        Assert.True((await PostSchemaAsync(cms)).Json!["properties"]!.AsObject().ContainsKey("quiz"));
    }
}
