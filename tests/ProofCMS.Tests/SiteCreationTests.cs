using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Packages;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>A new site starts ready to build: the starter package installed and its creator able to author and develop there.</summary>
public class SiteCreationTests
{
    private static async Task<SchemaStatus?> StatusAsync(TestCms cms, string site, string key)
    {
        await using var s = await cms.Store.OpenAsync();
        var st = await s.Sites.GetByKeyAsync(site);
        return (await s.Schemas.GetByKeyAsync(st!.Id, key)) is { } sc && sc.SiteId == st.Id ? sc.Status : null;
    }

    [Fact]
    public async Task A_new_site_gets_the_starter_package_and_its_creator_can_make_the_home_page()
    {
        var cms = await CreateAsync();
        var created = await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("docs", "My Docs"), WriteOptions.Default);
        Assert.Contains("Installed the starter package", created.Summary);
        Assert.Contains("You're in its Authors, Developers and Admins groups.", created.Summary);
        Assert.Contains("Add someone to My Docs Approvers to publish", created.Summary);
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "docs", "LandingPage"));
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "docs", "Hero"));

        var groups = created.Data.Groups;
        foreach (var role in ManageSite.CreatorRoles)
            Assert.Contains(cms.Admin.UserId, groups.Single(g => g.Roles.Contains(role)).MemberIds);
        Assert.Empty(groups.Single(g => g.Roles.Contains(Role.Approver)).MemberIds);

        // A fresh sign-in sees the new roles, and can create the home page straight away.
        var me = await cms.CallerAsync("admin@demo.local");
        var home = await new CreatePage(cms.Ctx).ExecuteAsync(me,
            new CreatePageInput("docs", "/", "Home", "Welcome", "LandingPage", J("""{ "zones": { "main": [] } }""")), WriteOptions.Default);
        Assert.False(string.IsNullOrEmpty(home.Data.Item.Id));
        var installed = await new ManagePackages(cms.Ctx).ListAsync(me, "docs");
        Assert.Equal("starter", installed.Installed.Single().Name);
    }

    [Fact]
    public async Task Packages_can_be_left_out_or_named_and_an_unknown_one_creates_nothing()
    {
        var cms = await CreateAsync();
        var bare = await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("bare", Packages: []), WriteOptions.Default);
        Assert.DoesNotContain("package", bare.Summary);
        Assert.Null(await StatusAsync(cms, "bare", "LandingPage"));

        var ex = await Assert.ThrowsAsync<CmsException>(() =>
            new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("nope", Packages: ["no-such-kit"]), WriteOptions.Default));
        Assert.Contains("no built-in package called 'no-such-kit'", ex.Message);
        await using (var s = await cms.Store.OpenAsync())
            Assert.Null(await s.Sites.GetByKeyAsync("nope"));

        var named = await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("named", Packages: [" Starter "]), WriteOptions.Default);
        Assert.Contains("Installed the starter package", named.Summary);
    }

    [Fact]
    public async Task A_dry_run_says_what_it_would_install_and_creates_nothing()
    {
        var cms = await CreateAsync();
        var plan = await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("docs"), new WriteOptions(DryRun: true));
        Assert.True(plan.DryRun);
        Assert.EndsWith("It would get the starter package.", plan.Summary);
        await using var s = await cms.Store.OpenAsync();
        Assert.Null(await s.Sites.GetByKeyAsync("docs"));
    }

    [Fact]
    public void Adding_site_roles_to_a_caller_keeps_everything_else()
    {
        var caller = new CallerContext { UserId = "usr_1", Email = "a@b.c", StepUpAt = DateTimeOffset.UnixEpoch, SessionId = "ses_1", Agent = "client" };
        var more = caller.WithSiteRoles("site_1", [Role.Developer]);
        Assert.True(more.Has("site_1", Permission.ManageSchemas));
        Assert.False(caller.Has("site_1", Permission.ManageSchemas));
        Assert.Equal(("usr_1", "ses_1", "client", DateTimeOffset.UnixEpoch), (more.UserId, more.SessionId!, more.Agent!, more.StepUpAt!.Value));
    }
}
