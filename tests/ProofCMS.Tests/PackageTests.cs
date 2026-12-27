using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Schemas;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

public class PackageTests
{
    private const string FaqItemV1 = """{ "type": "object", "required": ["question"], "properties": { "question": { "type": "string" }, "answer": { "type": "string" } } }""";
    private const string FaqPage = """{ "type": "object", "properties": {}, "x-zones": { "main": { "allow": ["FaqItem"], "max": 50 } } }""";

    /// <summary>An uploaded package: two schemas, a prompt and a theme layer.</summary>
    private static Dictionary<string, string> Faq(string version = "1.0.0", string item = FaqItemV1, bool page = true, string name = "faq") => new()
    {
        ["package.json"] = $$"""
            { "name": "{{name}}", "version": "{{version}}", "description": "Questions and answers.",
              "requires": { "features": ["schemas", "prompts", "site-themes"] },
              "schemas": [{{(page ? "\"FaqItem\", \"FaqPage\"" : "\"FaqItem\"")}}], "theme": { "extends": "default" } }
            """,
        ["schemas/FaqItem.json"] = $$"""{ "name": "FAQ item", "kind": "component", "schema": {{item}} }""",
        [page ? "schemas/FaqPage.json" : "README.md"] = page ? $$"""{ "name": "FAQ page", "kind": "page", "schema": {{FaqPage}} }""" : "No page in this version.",
        ["prompts/write-faq.md"] = "---\ntitle: Write an FAQ\nroles: author, developer\nstarter: true\nsort: 3\n---\nWrite five questions and answers about {topic}.",
        ["theme/components/FaqItem.liquid"] = "<details><summary>{{ data.question | str }}</summary>{{ data.answer | str }}</details>",
    };

    private static async Task<SchemaStatus?> StatusAsync(TestCms cms, string site, string key)
    {
        await using var s = await cms.Store.OpenAsync();
        var st = await s.Sites.GetByKeyAsync(site);
        return (await s.Schemas.GetByKeyAsync(st!.Id, key)) is { } sc && sc.SiteId == st.Id ? sc.Status : null;
    }

    [Fact]
    public async Task Bootstrap_installs_the_starter_package_on_the_demo_site()
    {
        var cms = await CreateAsync();
        var list = await new ManagePackages(cms.Ctx).ListAsync(cms.Admin, "demo");
        var starter = list.Installed.Single(p => p.Name == "starter");
        var current = PackageLibrary.Get("starter").Version.ToString();
        Assert.Equal(current, starter.Version);
        Assert.Equal("built-in", starter.Source);
        Assert.Equal(StarterSchemas.All.Select(x => x.Key), starter.Schemas);
        var available = list.BuiltIn.Single(p => p.Name == "starter");
        Assert.Equal(current, available.Installed);
        Assert.False(available.UpgradeAvailable);
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "demo", "LandingPage"));
    }

    [Fact]
    public void Starter_package_form_matches_the_form_schema()
    {
        Assert.True(JsonNode.DeepEquals(J(ProofCMS.Schema.Forms.StarterSchema), J(StarterSchemas.All.Single(x => x.Key == "Form").Json)));
    }

    [Fact]
    public async Task Install_on_a_new_site_and_dry_run_changes_nothing()
    {
        var cms = await CreateAsync();
        await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("shop", "Shop", ["shop.local"], ["en"], "en", Packages: []), WriteOptions.Default);
        var groups = await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "shop");
        await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, groups.Single(g => g.Roles.Contains(Role.Developer)).Id, ["admin@demo.local"], null, null, WriteOptions.Default);
        var dev = await cms.CallerAsync("admin@demo.local");
        var packages = new ManagePackages(cms.Ctx);

        var plan = await packages.InstallAsync(dev, "shop", "starter", null, new WriteOptions(DryRun: true));
        Assert.True(plan.DryRun);
        Assert.Equal(PackageLibrary.Get("starter").Schemas.Count, plan.Data.Steps.Count(x => x.Kind == "schema" && x.Change == "add"));
        Assert.Empty((await packages.ListAsync(dev, "shop")).Installed);
        Assert.Null(await StatusAsync(cms, "shop", "Hero"));

        await packages.InstallAsync(dev, "shop", "starter", null, WriteOptions.Default);
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "shop", "Hero"));
        Assert.Equal("installed", (await packages.ListAsync(dev, "shop")).Installed.Single().Status);
        var again = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(dev, "shop", "starter", null, WriteOptions.Default));
        Assert.Equal(ErrorCode.Conflict, again.Code);
    }

    /// <summary>The starter package as it was at 1.0.0 (before the list block), renamed so it installs beside the built-in one.</summary>
    private static Dictionary<string, string> Starter(string name, bool v1)
    {
        var files = PackageLibrary.Files("starter")!.ToDictionary(f => f.Key, f => f.Value);
        var manifest = J(files["package.json"]);
        manifest["name"] = name;
        if (v1)
        {
            manifest["version"] = "1.0.0";
            manifest.Remove("requires");
            var keys = manifest["schemas"]!.AsArray();
            keys.Remove(keys.First(k => k!.ToString() == "PostList"));
            files.Remove("schemas/PostList.json");
            var page = J(files["schemas/LandingPage.json"]);
            var allow = page["schema"]!["x-zones"]!["main"]!["allow"]!.AsArray();
            allow.Remove(allow.First(k => k!.ToString() == "PostList"));
            files["schemas/LandingPage.json"] = page.ToJsonString();
        }
        files["package.json"] = manifest.ToJsonString();
        return files;
    }

    [Fact]
    public async Task Starter_1_1_adds_the_list_block_as_a_minor_upgrade()
    {
        var cms = await CreateAsync();
        await new ManageSite(cms.Ctx).CreateAsync(cms.Admin, new SiteInput("shop", "Shop", ["shop.local"], ["en"], "en", Packages: []), WriteOptions.Default);
        var groups = await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "shop");
        await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, groups.Single(g => g.Roles.Contains(Role.Developer)).Id, ["admin@demo.local"], null, null, WriteOptions.Default);
        var dev = await cms.CallerAsync("admin@demo.local");
        var packages = new ManagePackages(cms.Ctx);
        await packages.InstallAsync(dev, "shop", null, Starter("kit", v1: true), WriteOptions.Default);
        Assert.Null(await StatusAsync(cms, "shop", "PostList"));

        var up = await packages.UpgradeAsync(dev, "shop", null, Starter("kit", v1: false), false, WriteOptions.Default);
        Assert.Equal("add", up.Data.Steps.Single(x => x.Key == "PostList").Change);
        Assert.Equal("update", up.Data.Steps.Single(x => x.Key == "LandingPage").Change);
        Assert.DoesNotContain(up.Data.Steps, x => x.Breaking);
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "shop", "PostList"));
    }

    [Fact]
    public async Task An_uploaded_package_adds_schemas_prompts_and_a_theme_layer()
    {
        var cms = await CreateAsync();
        var result = await new ManagePackages(cms.Ctx).InstallAsync(cms.Admin, "demo", null, Faq(), WriteOptions.Default);
        Assert.Equal(["FaqItem", "FaqPage"], result.Data.Steps.Where(x => x.Kind == "schema").Select(x => x.Key));
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "demo", "FaqPage"));

        await using var s = await cms.Store.OpenAsync();
        var site = (await s.Sites.GetByKeyAsync("demo"))!;
        var prompt = (await s.Prompts.ListAsync(site.Id)).Single(p => p.SiteId == site.Id && p.Key == "write-faq");
        Assert.Equal("Write an FAQ", prompt.Title);
        Assert.True(prompt.Starter);
        Assert.Equal([Role.Author, Role.Developer], prompt.Roles);
        var theme = (await s.Themes.FindAsync(site.Id, "faq", null))!;
        Assert.Equal("default", theme.Extends);
        var record = (await s.Packages.FindAsync(site.Id, "faq"))!;
        Assert.Equal("uploaded", record.Source);
        Assert.Equal("faq", record.Theme);
        Assert.Contains(await s.Audit.QueryAsync(new ProofCMS.Repository.AuditQuery(SiteId: site.Id, Take: 200)), a => a.Action == "manage_packages");
    }

    [Fact]
    public async Task Clashes_and_bad_packages_are_refused()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        var clash = Faq();
        clash["package.json"] = clash["package.json"].Replace("\"FaqItem\", \"FaqPage\"", "\"FaqItem\", \"FaqPage\", \"Hero\"");
        clash["schemas/Hero.json"] = """{ "name": "Hero", "kind": "component", "schema": { "type": "object", "properties": {} } }""";
        var e = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(cms.Admin, "demo", null, clash, WriteOptions.Default));
        Assert.Contains(e.Details, d => d.Contains("Schema Hero") && d.Contains("starter"));
        Assert.Null(await StatusAsync(cms, "demo", "FaqItem")); // nothing half-installed

        var builtInName = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(cms.Admin, "demo", null, Faq(name: "starter"), WriteOptions.Default));
        Assert.Equal(ErrorCode.Conflict, builtInName.Code);

        var bad = Faq(version: "1.0");
        bad["skills/faq/SKILL.md"] = "hi";
        bad["schemas/Stray.json"] = "{}";
        bad["prompts/Bad Key.md"] = "x";
        var invalid = Assert.Throws<CmsException>(() => PackageFormat.Parse(bad));
        Assert.Contains(invalid.Details, d => d.Contains("version"));
        Assert.Contains(invalid.Details, d => d.StartsWith("skills/"));
        Assert.Contains(invalid.Details, d => d.StartsWith("schemas/Stray.json"));
        Assert.Contains(invalid.Details, d => d.StartsWith("prompts/Bad Key.md"));

        var unknownFeature = Faq();
        unknownFeature["package.json"] = unknownFeature["package.json"].Replace("\"site-themes\"", "\"time-travel\"");
        Assert.Contains(Assert.Throws<CmsException>(() => PackageFormat.Parse(unknownFeature)).Details, d => d.Contains("time-travel"));
    }

    /// <summary>
    /// A site's own package that once shipped built in (techwayfit did, up to 2.0.0) now lives with the site: a site that installed the
    /// built-in copy keeps it, and moves to the site's own copy by upgrading with that package's files at a higher version.
    /// </summary>
    [Fact]
    public async Task A_package_that_left_the_built_ins_upgrades_from_its_files()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        await packages.InstallAsync(cms.Admin, "demo", null, Faq(), WriteOptions.Default);
        await using (var s = await cms.Store.OpenAsync())
        {
            var site = (await s.Sites.GetByKeyAsync("demo"))!;
            var record = (await s.Packages.FindAsync(site.Id, "faq"))!;
            record.Source = "built-in";     // as installed from a built-in package that ProofCMS no longer ships
            await s.Packages.UpdateAsync(record);
            await s.CommitAsync();
        }
        Assert.Null(PackageLibrary.Files("faq"));
        var listed = (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "faq");
        Assert.Equal("built-in", listed.Source);

        await Assert.ThrowsAsync<CmsException>(() => packages.UpgradeAsync(cms.Admin, "demo", "faq", null, false, WriteOptions.Default));

        var up = await packages.UpgradeAsync(cms.Admin, "demo", null, Faq("1.1.0"), false, WriteOptions.Default);
        Assert.Equal("1.0.0", up.Data.From);
        var after = (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "faq");
        Assert.Equal(("1.1.0", "uploaded"), (after.Version, after.Source));
    }

    [Fact]
    public async Task Minor_versions_may_only_add_and_major_versions_wait_for_accept_breaking()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        await packages.InstallAsync(cms.Admin, "demo", null, Faq(), WriteOptions.Default);

        var same = await Assert.ThrowsAsync<CmsException>(() => packages.UpgradeAsync(cms.Admin, "demo", null, Faq(), false, WriteOptions.Default));
        Assert.Equal(ErrorCode.Conflict, same.Code);

        const string added = """{ "type": "object", "required": ["question"], "properties": { "question": { "type": "string" }, "answer": { "type": "string" }, "tag": { "type": "string" } } }""";
        var minor = await packages.UpgradeAsync(cms.Admin, "demo", null, Faq("1.1.0", added), false, WriteOptions.Default);
        Assert.Equal("update", minor.Data.Steps.Single(x => x.Key == "FaqItem").Change);
        Assert.Equal("unchanged", minor.Data.Steps.Single(x => x.Key == "FaqPage").Change);
        Assert.Equal("unchanged", minor.Data.Steps.Single(x => x.Kind == "theme").Change);

        const string removed = """{ "type": "object", "required": ["question"], "properties": { "question": { "type": "string" } } }""";
        var breakingMinor = await Assert.ThrowsAsync<CmsException>(() => packages.UpgradeAsync(cms.Admin, "demo", null, Faq("1.2.0", removed), false, WriteOptions.Default));
        Assert.Contains("minor", breakingMinor.Message);
        var droppedPage = await Assert.ThrowsAsync<CmsException>(() => packages.UpgradeAsync(cms.Admin, "demo", null, Faq("1.2.0", added, page: false), false, WriteOptions.Default));
        Assert.Contains(droppedPage.Details, d => d.StartsWith("FaqPage"));

        await new CreateItem(cms.Ctx).ExecuteAsync(cms.Admin, new CreateItemInput("demo", "FaqItem", "Shipping", J("""{ "question": "Do you ship?", "answer": "Yes.", "tag": "x" }""")), WriteOptions.Default);
        var waits = await Assert.ThrowsAsync<CmsException>(() => packages.UpgradeAsync(cms.Admin, "demo", null, Faq("2.0.0", removed, page: false), false, WriteOptions.Default));
        Assert.Contains(waits.Details, d => d.StartsWith("FaqItem") && d.Contains("1 item(s)"));
        Assert.Equal("1.1.0", (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "faq").Version);

        var major = await packages.UpgradeAsync(cms.Admin, "demo", null, Faq("2.0.0", removed, page: false), true, WriteOptions.Default);
        var step = major.Data.Steps.Single(x => x.Key == "FaqItem");
        Assert.True(step.Breaking);
        Assert.Equal(1, step.Items);
        Assert.Equal("deprecate", major.Data.Steps.Single(x => x.Key == "FaqPage").Change);
        Assert.Equal(SchemaStatus.Deprecated, await StatusAsync(cms, "demo", "FaqPage"));
        Assert.Equal("2.0.0", (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "faq").Version);
    }

    [Fact]
    public async Task Uninstall_waits_until_nothing_uses_the_package_and_reinstall_takes_it_back()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        await packages.InstallAsync(cms.Admin, "demo", null, Faq(), WriteOptions.Default);

        // A schema outside the package places its component.
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "HelpPage", "Help page", "page", J(FaqPage)), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", "HelpPage"), WriteOptions.Default);
        var used = await Assert.ThrowsAsync<CmsException>(() => packages.UninstallAsync(cms.Admin, "demo", "faq", WriteOptions.Default));
        Assert.Contains(used.Details, d => d.StartsWith("HelpPage"));
        await new DeprecateSchema(cms.Ctx).ExecuteAsync(cms.Admin, "demo", "HelpPage", WriteOptions.Default);

        var plan = await packages.UninstallAsync(cms.Admin, "demo", "faq", new WriteOptions(DryRun: true));
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "demo", "FaqItem"));
        Assert.Contains(plan.Data.Steps, x => x.Key == "FaqItem" && x.Change == "deprecate");

        var done = await packages.UninstallAsync(cms.Admin, "demo", "faq", WriteOptions.Default);
        Assert.Contains(done.Data.Steps, x => x.Kind == "prompt" && x.Change == "deactivate");
        Assert.Equal(SchemaStatus.Deprecated, await StatusAsync(cms, "demo", "FaqItem"));
        Assert.Equal("uninstalled", (await packages.ListAsync(cms.Admin, "demo")).Installed.Single(p => p.Name == "faq").Status);

        var back = await packages.InstallAsync(cms.Admin, "demo", null, Faq(), WriteOptions.Default);
        Assert.Equal("reactivate", back.Data.Steps.Single(x => x.Key == "FaqItem").Change);
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "demo", "FaqItem"));

        await new CreateItem(cms.Ctx).ExecuteAsync(cms.Admin, new CreateItemInput("demo", "FaqItem", "Returns", J("""{ "question": "Can I return it?" }""")), WriteOptions.Default);
        var inUse = await Assert.ThrowsAsync<CmsException>(() => packages.UninstallAsync(cms.Admin, "demo", "faq", WriteOptions.Default));
        Assert.Contains(inUse.Details, d => d.StartsWith("FaqItem: 1 item(s)"));
        Assert.Equal(SchemaStatus.Active, await StatusAsync(cms, "demo", "FaqItem"));
    }

    [Fact]
    public async Task Authors_can_list_packages_but_not_change_them()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var packages = new ManagePackages(cms.Ctx);
        Assert.NotEmpty((await packages.ListAsync(author, "demo")).Installed);
        var e = await Assert.ThrowsAsync<CmsException>(() => packages.InstallAsync(author, "demo", null, Faq(), WriteOptions.Default));
        Assert.Equal(ErrorCode.Forbidden, e.Code);
        await Assert.ThrowsAsync<CmsException>(() => packages.UninstallAsync(author, "demo", "starter", WriteOptions.Default));
    }
}
