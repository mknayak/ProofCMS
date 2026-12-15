using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Shared;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>edit_blocks action=update: what Studio's generated block editor saves.</summary>
public class BlockEditorTests
{
    private static async Task<JsonObject> Block(TestCms cms, string id)
    {
        var fields = (await new GetItem(cms.Ctx).ExecuteAsync(cms.Admin, "/", "demo", includeFields: true)).Fields!;
        return fields["zones"]!.AsObject().SelectMany(z => z.Value!.AsArray()).OfType<JsonObject>().Single(b => b["id"]!.ToString() == id);
    }

    [Fact]
    public async Task Update_replaces_an_inline_blocks_data_and_sets_its_variant()
    {
        var cms = await CreateAsync();
        var result = await new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateBlockInput("/", "b1",
            J("""{ "title": "Edited in Studio", "cta": { "label": "Contact", "kind": "email", "email": "hi@example.com" } }"""), "dark", "demo"), WriteOptions.Default);
        Assert.Contains("content and variant", result.Summary);

        var b1 = await Block(cms, "b1");
        Assert.Equal("Edited in Studio", b1["inline"]!["title"]!.ToString());
        Assert.Null(b1["inline"]!["subtitle"]); // replaced whole, not merged
        Assert.Equal("dark", b1["variant"]!.ToString());

        await new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateBlockInput("/", "b1", Variant: "", Site: "demo"), WriteOptions.Default);
        b1 = await Block(cms, "b1");
        Assert.Null(b1["variant"]);
        Assert.Equal("Edited in Studio", b1["inline"]!["title"]!.ToString());
    }

    [Fact]
    public async Task Update_is_validated_against_the_component_schema_with_paths_the_editor_can_show()
    {
        var cms = await CreateAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin,
            new UpdateBlockInput("/", "b1", J("""{ "subtitle": "No title", "cta": { "label": "Go", "kind": "url" } }"""), "neon", "demo"), WriteOptions.Default));
        Assert.Contains(ex.Details!, d => d.StartsWith("$.zones.hero[0].inline.title:"));
        Assert.Contains(ex.Details!, d => d.StartsWith("$.zones.hero[0].inline.cta.url:"));
        Assert.Contains(ex.Details!, d => d.StartsWith("$.zones.hero[0].variant:"));
        Assert.Equal("Content, by conversation", (await Block(cms, "b1"))["inline"]!["title"]!.ToString()); // nothing saved
    }

    [Fact]
    public async Task Shared_blocks_and_empty_updates_are_refused()
    {
        var cms = await CreateAsync();
        var shared = await Assert.ThrowsAsync<CmsException>(() => new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin,
            new UpdateBlockInput("/", "b3", J("""{ "quote": "x", "author": "y" }"""), Site: "demo"), WriteOptions.Default));
        Assert.Contains("shared item", shared.Message);
        Assert.Contains("detach", shared.Fix);

        await Assert.ThrowsAsync<CmsException>(() => new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin,
            new UpdateBlockInput("/", "b1", Site: "demo"), WriteOptions.Default));
        await Assert.ThrowsAsync<CmsException>(() => new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin,
            new UpdateBlockInput("/", "nope", J("{}"), Site: "demo"), WriteOptions.Default));
    }

    [Fact]
    public async Task Get_schema_returns_nested_components_resolved_for_the_generated_editor()
    {
        // Studio's Edit tab draws a form straight from get_schema's json, so nested components must arrive resolved.
        var cms = await CreateAsync();
        var info = await new GetSchema(cms.Ctx).ExecuteAsync(cms.Admin, "demo", "Hero", includeJson: true);
        var cta = info.Json!["properties"]!["cta"]!.AsObject();
        Assert.Equal("object", cta["type"]?.ToString());
        Assert.NotNull(cta["properties"]?["label"]);
        Assert.NotNull(cta["properties"]?["url"]?["x-when"]);
        Assert.Equal(3, info.Json!["x-variants"]!.AsArray().Count);
    }
}
