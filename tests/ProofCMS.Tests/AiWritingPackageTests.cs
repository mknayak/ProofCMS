using ProofCMS.Services;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Prompts;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>The built-in ai-writing package: prompts only, so it installs on any site and each prompt can be edited per site.</summary>
public class AiWritingPackageTests
{
    private static readonly string[] Panel =
        ["writing-expand", "writing-fix", "writing-improve", "writing-intro", "writing-seo-description", "writing-shorten", "writing-simplify", "writing-title"];

    [Fact]
    public void The_package_is_prompts_only_and_every_panel_prompt_takes_text_and_title()
    {
        var p = PackageLibrary.Get("ai-writing");
        Assert.Empty(p.Schemas);
        Assert.Null(p.Theme);
        Assert.Empty(p.Warnings);
        Assert.Equal(Panel.Concat(["generate-quiz", "image-brief", "plan-series"]).Order(), p.Prompts.Select(x => x.Key).Order());
        foreach (var key in Panel)
        {
            var body = p.Prompts.Single(x => x.Key == key).Body;
            Assert.Equal(["text", "title"], PromptCatalog.Placeholders(body).Order());
            Assert.Contains("Return only", body);
        }
        Assert.Equal(["count", "post"], PromptCatalog.Placeholders(p.Prompts.Single(x => x.Key == "generate-quiz").Body).Order());
    }

    [Fact]
    public async Task It_installs_on_a_bare_site_and_its_prompts_reach_authors_where_a_site_can_edit_them()
    {
        var cms = await CreateAsync();
        await new ManagePackages(cms.Ctx).InstallAsync(cms.Admin, "demo", "ai-writing", null, WriteOptions.Default);
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var prompts = await new ListPromptTemplates(cms.Ctx).ExecuteAsync(author, "demo");
        Assert.All(Panel, k => Assert.Contains(prompts, p => p.Key == k));
        Assert.Contains(prompts, p => p.Key == "generate-quiz" && p.Starter);

        var improve = prompts.Single(p => p.Key == "writing-improve");
        var used = await new UsePromptTemplate(cms.Ctx).ExecuteAsync(author, improve.Id,
            new Dictionary<string, string> { ["text"] = "Teh passage.", ["title"] = "Hello" });
        Assert.Contains("Teh passage.", used.Text);
        Assert.Contains("\"Hello\"", used.Text);
        Assert.Empty(used.MissingPlaceholders);

        await new ManagePromptTemplates(cms.Ctx).UpsertAsync(cms.Admin,
            new PromptInput("demo", "writing-improve", "Improve this passage", "Make {text} sound like us. Return only the passage. ({title})", ["author"]), WriteOptions.Default);
        var edited = (await new ListPromptTemplates(cms.Ctx).ExecuteAsync(author, "demo")).Single(p => p.Key == "writing-improve");
        Assert.StartsWith("Make {text} sound like us", edited.Body);
    }
}
