using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Channels;
using ProofCMS.Services.Themes;
using ProofCMS.Tests.Support;
using Xunit;

namespace ProofCMS.Tests.Themes;

public class SiteThemeTests
{
    private static Dictionary<string, string> Acme(string css = ".acme-hero{color:#c00}") => new()
    {
        ["theme.json"] = """{ "name": "acme", "description": "Acme's look", "extends": "default" }""",
        ["components/Hero.liquid"] = """<link rel="stylesheet" href="{{ 'site.css' | asset_url }}"><section class="acme-hero">{{ data.title | str }}</section><i data-missing="{{ 'missing.css' | asset_url }}"></i>""",
        ["assets/site.css"] = css,
        ["assets/fonts/logo.woff2"] = Convert.ToBase64String([0, 1, 2, 3]),
    };

    private static async Task<CallerContext> DeveloperAsync(TestCms cms)
    {
        const string email = "dev@demo.local";
        await new ManageUsers(cms.Ctx).InviteAsync(cms.Admin, email, email, WriteOptions.Default);
        var groups = await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "demo");
        await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, groups.Single(g => g.Roles.Contains(Role.Developer)).Id, [email], null, null, WriteOptions.Default);
        return await cms.CallerAsync(email);
    }

    [Fact]
    public void Check_reports_problems_and_warnings()
    {
        var files = Acme();
        files["theme.json"] = """{ "name": "default", "extends": "nope", "colour": "red" }""";
        files["components/Bad.liquid"] = "{% if %}";
        files["scripts/x.liquid"] = "hi";
        files["assets/evil.exe"] = "MZ";
        var check = ThemeFiles.Check(files, ThemeLibrary.Find);
        Assert.False(check.Ok);
        Assert.Contains(check.Problems, p => p.Contains("built-in"));
        Assert.Contains(check.Problems, p => p.Contains("nope"));
        Assert.Contains(check.Problems, p => p.StartsWith("components/Bad.liquid"));
        Assert.Contains(check.Problems, p => p.StartsWith("scripts/x.liquid"));
        Assert.Contains(check.Problems, p => p.StartsWith("assets/evil.exe"));
        Assert.Contains(check.Warnings, w => w.Contains("colour"));

        var good = ThemeFiles.Check(Acme(), ThemeLibrary.Find);
        Assert.True(good.Ok, string.Join("; ", good.Problems));
        Assert.Contains(good.Warnings, w => w.Contains("missing.css"));
        Assert.Contains("Hero", good.Components);
    }

    [Fact]
    public async Task Uploads_add_versions_and_the_same_files_change_nothing()
    {
        var cms = await TestCms.CreateAsync();
        var themes = new ManageThemes(cms.Ctx);
        var first = await themes.UploadAsync(cms.Admin, "demo", Acme(), WriteOptions.Default);
        Assert.Equal(1, first.Data.Version);
        var again = await themes.UploadAsync(cms.Admin, "demo", Acme(), WriteOptions.Default);
        Assert.True(again.Data.Unchanged);
        Assert.Equal(1, again.Data.Version);
        var second = await themes.UploadAsync(cms.Admin, "demo", Acme(".acme-hero{color:#00c}"), WriteOptions.Default);
        Assert.Equal(2, second.Data.Version);
        Assert.NotEqual(first.Data.Hash, second.Data.Hash);
        var dry = await themes.UploadAsync(cms.Admin, "demo", Acme("p{}"), new WriteOptions(DryRun: true));
        Assert.Equal(3, dry.Data.Version);

        var list = await themes.ListAsync(cms.Admin, "demo");
        Assert.Equal([2, 1], list.Site.Single(t => t.Name == "acme").Versions.Select(v => v.Version));
        Assert.Equal("default", list.Active.Name);
        Assert.Contains(list.BuiltIn, b => b.Name == "default");

        var broken = Acme();
        broken.Remove("theme.json");
        await Assert.ThrowsAsync<CmsException>(() => themes.UploadAsync(cms.Admin, "demo", broken, WriteOptions.Default));
    }

    [Fact]
    public async Task Only_developers_and_admins_manage_themes()
    {
        var cms = await TestCms.CreateAsync();
        var author = await cms.NewAuthorAsync("alice@demo.local");
        var ex = await Assert.ThrowsAsync<CmsException>(() => new ManageThemes(cms.Ctx).UploadAsync(author, "demo", Acme(), WriteOptions.Default));
        Assert.Equal(ErrorCode.Forbidden, ex.Code);
        await Assert.ThrowsAsync<CmsException>(() => new ManageThemes(cms.Ctx).ListAsync(cms.Approver, "demo"));

        var dev = await DeveloperAsync(cms);
        var up = await new ManageThemes(cms.Ctx).UploadAsync(dev, "demo", Acme(), WriteOptions.Default);
        Assert.Equal(1, up.Data.Version);
    }

    [Fact]
    public async Task Activating_republishes_the_site_with_the_theme_and_its_assets()
    {
        var cms = await TestCms.CreateAsync();
        var themes = new ManageThemes(cms.Ctx);
        var up = (await themes.UploadAsync(cms.Admin, "demo", Acme(), WriteOptions.Default)).Data;
        Assert.DoesNotContain("acme-hero", cms.Target.Text(Keys.Html("demo", "/")));

        var dry = await themes.ActivateAsync(cms.Admin, "demo", "acme", null, new WriteOptions(DryRun: true));
        Assert.Contains("live page", dry.Summary);
        Assert.DoesNotContain("acme-hero", cms.Target.Text(Keys.Html("demo", "/")));

        var done = await themes.ActivateAsync(cms.Admin, "demo", "acme", null, WriteOptions.Default);
        Assert.Equal(1, done.Data.Version);
        Assert.NotNull(done.Data.Publish);

        var html = cms.Target.Text(Keys.Html("demo", "/"));
        Assert.Contains("<section class=\"acme-hero\">Content, by conversation</section>", html);
        Assert.Contains($"href=\"https://demo.test/assets/theme/acme/{up.Hash}/site.css\"", html);
        Assert.Equal(".acme-hero{color:#c00}", cms.Target.Text(Keys.ThemeAsset("demo", "acme", up.Hash, "site.css")));
        Assert.Equal([0, 1, 2, 3], cms.Target.Files[Keys.ThemeAsset("demo", "acme", up.Hash, "fonts/logo.woff2")]);
        // Pages the theme doesn't change still come from its parent, the default theme.
        Assert.Contains("How it works", html);

        Assert.Equal("acme", (await themes.ListAsync(cms.Admin, "demo")).Active.Name);
        await themes.ActivateAsync(cms.Admin, "demo", "default", null, WriteOptions.Default);
        Assert.DoesNotContain("acme-hero", cms.Target.Text(Keys.Html("demo", "/")));

        await Assert.ThrowsAsync<CmsException>(() => themes.ActivateAsync(cms.Admin, "demo", "acme", 9, WriteOptions.Default));
    }

    [Fact]
    public async Task Preview_renders_a_page_in_an_unactivated_theme_with_signed_asset_links()
    {
        var cms = await TestCms.CreateAsync();
        var themes = new ManageThemes(cms.Ctx);
        var up = (await themes.UploadAsync(cms.Admin, "demo", Acme(), WriteOptions.Default)).Data;
        var preview = await themes.PreviewAsync(cms.Admin, "demo", "acme", null, "/");
        Assert.Contains("theme=" + up.Id, preview.Url);

        var link = await new GetPreview(cms.Ctx).ExecuteAsync(cms.Admin, "/", "demo");
        var html = (await new GetPreview(cms.Ctx).RenderAsync(link.VersionId, default, up.Id))!.Html;
        Assert.Contains("acme-hero", html);
        Assert.Contains($"/theme-assets/{up.Id}/", html);
        Assert.Contains("<i data-missing=\"\"></i>", html);

        // The live site is unchanged, and the asset is readable through the preview endpoint's helper.
        Assert.DoesNotContain("acme-hero", cms.Target.Text(Keys.Html("demo", "/")));
        var asset = await themes.AssetAsync(up.Id, "site.css");
        Assert.Equal("text/css; charset=utf-8", asset!.Value.ContentType);
        Assert.Null(await themes.AssetAsync(up.Id, "../theme.json"));
        Assert.Null(await themes.AssetAsync("builtin-default", "nothing.css"));
    }

    [Fact]
    public async Task The_web_channel_accepts_the_active_themes_component_templates()
    {
        var cms = await TestCms.CreateAsync();
        var files = Acme();
        files["components/HeroWide.liquid"] = "<section class=\"wide\">{{ data.title | str }}</section>";
        await new ManageThemes(cms.Ctx).UploadAsync(cms.Admin, "demo", files, WriteOptions.Default);
        var map = new RegisterChannelInput("demo", "web", "Web", null, [new ComponentMapping("Hero", "HeroWide", "generic")]);
        await Assert.ThrowsAsync<CmsException>(() => new RegisterChannel(cms.Ctx).ExecuteAsync(cms.Admin, map, WriteOptions.Default));

        await new ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "acme", null, WriteOptions.Default);
        var ok = await new RegisterChannel(cms.Ctx).ExecuteAsync(cms.Admin, map, WriteOptions.Default);
        Assert.Contains(ok.Data.Components, c => c.Renderer == "HeroWide");
    }
}
