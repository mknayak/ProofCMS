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

/// <summary>Nested components (x-component), conditional fields (x-when) and how they are published.</summary>
public class ComponentModelTests
{
    private static async Task<(int Version, JsonObject Json)> CurrentAsync(TestCms cms, string key)
    {
        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        var sc = await s.Schemas.GetByKeyAsync(site!.Id, key) ?? throw new InvalidOperationException(key);
        var v = await s.Schemas.GetVersionAsync(sc.CurrentVersionId!);
        return (v!.VersionNo, J(v.Json));
    }

    private static async Task<WriteResult<SavedSchema>> SaveAndPromoteAsync(TestCms cms, string key, string json, string kind = "component", bool acceptBreaking = false)
    {
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", key, key, kind, J(json)), WriteOptions.Default);
        return await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", key, acceptBreaking), WriteOptions.Default);
    }

    private static async Task<string> PublishPageAsync(TestCms cms, string url, string title, string zonesJson)
    {
        var page = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, title, title, "LandingPage", J(zonesJson)), WriteOptions.Default)).Data.Item.Id;
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(page), WriteOptions.Default);
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(page, PublishNow: true), WriteOptions.Default);
        return page;
    }

    private static Task<WriteResult<CreatedItem>> HeroPageAsync(TestCms cms, string url, string cta) =>
        new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", url, "Hero test", "Hero test", "LandingPage",
            J($$"""{ "zones": { "hero": [ { "id": "b1", "type": "Hero", "inline": { "title": "Fit at 40", "cta": {{cta}} } } ] } }""")), WriteOptions.Default);

    [Fact]
    public async Task Saving_a_schema_pins_and_inlines_the_components_it_nests()
    {
        var cms = await CreateAsync();
        var (linkVersion, _) = await CurrentAsync(cms, "Link");
        var (_, hero) = await CurrentAsync(cms, "Hero");
        var cta = hero["properties"]!["cta"]!.AsObject();
        Assert.Equal("Link", cta["x-component"]!["key"]!.ToString());
        Assert.Equal(linkVersion, cta["x-component"]!["version"]!.GetValue<int>());
        Assert.Equal("object", cta["type"]!.ToString());
        Assert.NotNull(cta["properties"]!["label"]);
        Assert.Equal("Button", cta["x-ui"]!["label"]!.ToString()); // the parent's own hints stay
        Assert.Null(cta["x-placement"]); // describes Link itself, not its data

        var outline = SchemaDocument.Parse(hero.ToJsonString()).Outline();
        Assert.Equal("Link", outline["fields"]!["cta"]!["type"]!.ToString());
        Assert.NotNull(outline["fields"]!["cta"]!["fields"]!["new_tab"]);
        Assert.Equal("page", outline["fields"]!["cta"]!["fields"]!["page"]!["when"]!["kind"]!.ToString());
    }

    [Fact]
    public async Task Nested_data_is_validated_with_its_conditions()
    {
        var cms = await CreateAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => HeroPageAsync(cms, "/bad-cta", """{ "label": "Go", "kind": "page", "url": "https://example.com" }"""));
        var problems = string.Join("\n", ex.Details ?? []);
        Assert.Contains("cta.page: is required when kind is page", problems);
        Assert.Contains("cta.url: only applies when kind is", problems);

        ex = await Assert.ThrowsAsync<CmsException>(() => HeroPageAsync(cms, "/bad-cta2", """{ "label": "Go", "kind": "ftp" }"""));
        Assert.Contains("cta.kind: must be one of", string.Join("\n", ex.Details ?? []));

        await HeroPageAsync(cms, "/good-cta", """{ "label": "Write to us", "kind": "email", "email": "hello@example.com", "new_tab": false }""");
    }

    [Fact]
    public async Task Nested_only_components_cannot_be_placed_in_zones()
    {
        var cms = await CreateAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => SaveAndPromoteAsync(cms, "PlainPage",
            """{ "type": "object", "x-zones": { "main": { "allow": ["RichText", "Link"] } } }""", "page"));
        Assert.Contains("Link only goes inside other components", string.Join("\n", ex.Details ?? []));

        ex = await Assert.ThrowsAsync<CmsException>(() => SaveAndPromoteAsync(cms, "Banner",
            """{ "type": "object", "properties": { "hero": { "x-component": "Hero" } } }"""));
        Assert.Contains("'Hero' is placed on pages only", string.Join("\n", ex.Details ?? []));

        ex = await Assert.ThrowsAsync<CmsException>(() => SaveAndPromoteAsync(cms, "Banner",
            """{ "type": "object", "properties": { "more": { "x-component": "Nope" } } }"""));
        Assert.Contains("there is no promoted component 'Nope'", string.Join("\n", ex.Details ?? []));
    }

    [Fact]
    public async Task Cycles_are_refused()
    {
        var cms = await CreateAsync();
        await SaveAndPromoteAsync(cms, "Card", """
            { "type": "object", "x-placement": "both", "properties": { "title": { "type": "string" }, "link": { "x-component": "Link" } } }
            """);
        var ex = await Assert.ThrowsAsync<CmsException>(() => new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "Link", "Link", "component", J("""
            { "type": "object", "x-placement": "nested", "properties": { "label": { "type": "string" }, "card": { "x-component": "Card" } } }
            """)), WriteOptions.Default));
        Assert.Contains("Card already contains Link", string.Join("\n", ex.Details ?? []));
    }

    [Fact]
    public async Task A_compatible_change_to_a_nested_component_rolls_out_to_its_parents()
    {
        var cms = await CreateAsync();
        var (heroBefore, _) = await CurrentAsync(cms, "Hero");
        var link = J(StarterSchemas.LinkSchema);
        link["properties"]!["title"] = J("""{ "type": "string", "maxLength": 120, "description": "Tooltip" }""");
        var promoted = await SaveAndPromoteAsync(cms, "Link", link.ToJsonString());
        Assert.Contains("Updated 2 schema(s) that nest it", promoted.Summary);

        var (linkVersion, _) = await CurrentAsync(cms, "Link");
        var (heroAfter, hero) = await CurrentAsync(cms, "Hero");
        Assert.Equal(heroBefore + 1, heroAfter);
        Assert.Equal(linkVersion, hero["properties"]!["cta"]!["x-component"]!["version"]!.GetValue<int>());
        Assert.NotNull(hero["properties"]!["cta"]!["properties"]!["title"]);
        var (_, carousel) = await CurrentAsync(cms, "Carousel");
        Assert.NotNull(carousel["properties"]!["slides"]!["items"]!["properties"]!["link"]!["properties"]!["title"]);
    }

    [Fact]
    public async Task A_breaking_change_leaves_parents_pinned()
    {
        var cms = await CreateAsync();
        var (heroBefore, _) = await CurrentAsync(cms, "Hero");
        var link = J(StarterSchemas.LinkSchema);
        link["properties"]!.AsObject().Remove("new_tab");
        var promoted = await SaveAndPromoteAsync(cms, "Link", link.ToJsonString());
        Assert.Contains("stay on the previous Link", promoted.Summary);
        var (heroAfter, hero) = await CurrentAsync(cms, "Hero");
        Assert.Equal(heroBefore, heroAfter);
        Assert.NotNull(hero["properties"]!["cta"]!["properties"]!["new_tab"]);
    }

    [Fact]
    public async Task Slots_that_take_several_components_need_the_component_named()
    {
        var cms = await CreateAsync();
        await SaveAndPromoteAsync(cms, "MessageAction", """{ "type": "object", "x-placement": "nested", "required": ["message"], "properties": { "message": { "type": "string" } } }""");
        await SaveAndPromoteAsync(cms, "RedirectAction", """{ "type": "object", "x-placement": "nested", "required": ["to"], "properties": { "to": { "x-component": "Link" } } }""");
        await SaveAndPromoteAsync(cms, "Signup", """
            { "type": "object", "properties": { "title": { "type": "string" },
              "actions": { "type": "array", "items": { "x-component": ["MessageAction", "RedirectAction"] } } } }
            """);
        var page = J("""{ "type": "object", "x-zones": { "main": { "allow": ["Signup"] } } }""");
        await SaveAndPromoteAsync(cms, "SignupPage", page.ToJsonString(), "page");

        var create = (string actions) => new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/signup-" + actions.Length, "Signup", "Signup", "SignupPage",
            J($$"""{ "zones": { "main": [ { "id": "b1", "type": "Signup", "inline": { "title": "Join", "actions": {{actions}} } } ] } }""")), WriteOptions.Default);
        var ex = await Assert.ThrowsAsync<CmsException>(() => create("""[ { "message": "Thanks" } ]"""));
        Assert.Contains("actions[0]._component: must name the component this is: one of MessageAction, RedirectAction", string.Join("\n", ex.Details ?? []));
        ex = await Assert.ThrowsAsync<CmsException>(() => create("""[ { "_component": "RedirectAction" } ]"""));
        Assert.Contains("actions[0].to: is required", string.Join("\n", ex.Details ?? []));
        await create("""[ { "_component": "MessageAction", "message": "Thanks" }, { "_component": "RedirectAction", "to": { "label": "Home", "kind": "url", "url": "/" } } ]""");
    }

    [Fact]
    public async Task Published_blocks_name_their_schema_and_links_carry_href()
    {
        var cms = await CreateAsync();
        var about = await PublishPageAsync(cms, "/about-us", "About us", """{ "zones": { "main": [ { "id": "b1", "type": "RichText", "inline": { "body": "Hello" } } ] } }""");
        await PublishPageAsync(cms, "/launch", "Launch", $$"""
            { "zones": { "hero": [ { "id": "b1", "type": "Hero", "inline": { "title": "Fit at 40",
                "cta": { "label": "Meet the team", "kind": "page", "page": { "ref": "{{about}}" }, "anchor": "team", "new_tab": true } } } ] } }
            """);
        var (heroVersion, _) = await CurrentAsync(cms, "Hero");
        var (linkVersion, _) = await CurrentAsync(cms, "Link");

        var page = await cms.LivePageAsync("/launch");
        var block = page["zones"]!["hero"]![0]!;
        Assert.Equal($"Hero@{heroVersion}", block["schema"]!.ToString());
        var cta = block["data"]!["cta"]!;
        Assert.Equal("Link", cta["_component"]!.ToString());
        Assert.Equal("/about-us#team", cta["href"]!.ToString());
        Assert.Equal("/about-us", cta["page"]!["url"]!.ToString());
        Assert.NotNull(page["schema_version"]);

        var manifest = await cms.ManifestAsync();
        Assert.Contains(heroVersion, manifest.Schemas["Hero"]);
        var schemaFile = J(cms.Target.Text(Keys.Schema("demo", "Hero", heroVersion)));
        Assert.Equal("proofcms.schema/1", schemaFile["contract"]!.ToString());
        Assert.Equal(linkVersion, schemaFile["schema"]!["properties"]!["cta"]!["x-component"]!["version"]!.GetValue<int>());
        Assert.DoesNotContain("x-search", schemaFile.ToJsonString());

        var html = cms.Target.Text(Keys.Html("demo", "/launch"));
        Assert.Contains("<a class=\"lc-button\" href=\"/about-us#team\" target=\"_blank\" rel=\"noopener\">Meet the team</a>", html);
    }

    [Fact]
    public void Typed_view_describes_published_data_with_its_schema()
    {
        var schema = J("""
            { "type": "object", "properties": {
                "title": { "type": "string", "x-ui": { "label": "Heading" } },
                "cta": { "x-component": { "key": "Link", "version": 1 }, "type": "object",
                         "properties": { "label": { "type": "string" }, "url": { "type": "string", "x-format": "link" } } } } }
            """);
        var data = J("""{ "title": "Fit at 40", "cta": { "_component": "Link", "label": "Go", "url": "/plans", "href": "/plans" } }""");
        var fields = TypedView.Describe(data, schema);
        Assert.Equal(new TypedField("title", "string", "Heading", "Fit at 40"), fields[0]);
        Assert.Equal("Link", fields[1].Type);
        var inner = Assert.IsAssignableFrom<IReadOnlyList<TypedField>>(fields[1].Value);
        Assert.Contains(inner, f => f is { Name: "url", Format: "link" });
        Assert.Contains(inner, f => f.Name == "href"); // computed at publish, not in the schema
    }
}
