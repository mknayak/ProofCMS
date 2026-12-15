using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ProofCMS.Core;
using ProofCMS.MCP.Apps;
using ProofCMS.MCP.Tools;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Shared;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>open_block_editor, open_item_editor and the ui://proofcms/editor app view (MCP Apps).</summary>
public class EditorAppTests
{
    [Fact]
    public async Task Block_editor_returns_the_component_schema_data_variants_and_how_to_save()
    {
        var cms = await CreateAsync();
        var view = await new OpenBlockEditor(cms.Ctx).ExecuteAsync(cms.Admin, new OpenBlockEditorInput("/", "b1", "demo"));

        Assert.Equal("block", view.Editor);
        Assert.Equal(new EditorBlock("b1", "hero", 0, "Hero", null), view.Block);
        Assert.Equal("Content, by conversation", view.Data["title"]!.ToString());
        Assert.NotNull(view.Schema["properties"]!["title"]);
        Assert.NotNull(view.Schema["properties"]!["cta"]!["properties"]); // nested Link component resolved
        Assert.NotEmpty(view.Variants);
        Assert.Equal("edit_blocks", view.Save.Tool);
        Assert.Equal("inline", view.Save.DataArgument);
        Assert.Equal("update", view.Save.Args["action"]!.ToString());
        Assert.Equal("b1", view.Save.Args["block_id"]!.ToString());
        Assert.Equal(view.Item.Id, view.Save.Args["item"]!.ToString());

        // What the editor sends back is exactly what edit_blocks update accepts.
        var data = (JsonObject)view.Data.DeepClone();
        data["title"] = "Edited in the chat";
        await new UpdateBlock(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateBlockInput(view.Save.Args["item"]!.ToString(), "b1", data, view.Variants[^1], "demo"), WriteOptions.Default);
        var again = await new OpenBlockEditor(cms.Ctx).ExecuteAsync(cms.Admin, new OpenBlockEditorInput("/", "b1", "demo"));
        Assert.Equal("Edited in the chat", again.Data["title"]!.ToString());
        Assert.Equal(view.Variants[^1], again.Block!.Variant);
        Assert.Equal("draft", again.Version!.State.ToString().ToLowerInvariant());
    }

    [Fact]
    public async Task Shared_blocks_point_to_their_item_and_unknown_blocks_are_not_found()
    {
        var cms = await CreateAsync();
        var shared = await Assert.ThrowsAsync<CmsException>(() => new OpenBlockEditor(cms.Ctx).ExecuteAsync(cms.Admin, new OpenBlockEditorInput("/", "b3", "demo")));
        Assert.Contains("shared item", shared.Message);
        Assert.Contains("open_item_editor", shared.Fix);
        await Assert.ThrowsAnyAsync<CmsException>(() => new OpenBlockEditor(cms.Ctx).ExecuteAsync(cms.Admin, new OpenBlockEditorInput("/", "nope", "demo")));
    }

    [Fact]
    public async Task Item_editor_covers_a_shared_item_and_a_pages_own_fields_without_zones()
    {
        var cms = await CreateAsync();
        var fields = (await new GetItem(cms.Ctx).ExecuteAsync(cms.Admin, "/", "demo", includeFields: true)).Fields!;
        var quoteId = fields["zones"]!["main"]!.AsArray().OfType<JsonObject>().Single(b => b["id"]!.ToString() == "b3")["ref"]!.ToString();

        var quote = await new OpenItemEditor(cms.Ctx).ExecuteAsync(cms.Admin, new OpenItemEditorInput(quoteId, "demo"));
        Assert.Equal("item", quote.Editor);
        Assert.Equal("Priya Raman", quote.Data["author"]!.ToString());
        Assert.Equal("update_draft", quote.Save.Tool);
        Assert.Equal("fields", quote.Save.DataArgument);
        Assert.Equal("merge_patch", quote.Save.Mode);
        Assert.Null(quote.Block);

        var page = await new OpenItemEditor(cms.Ctx).ExecuteAsync(cms.Admin, new OpenItemEditorInput("/", "demo"));
        Assert.Null(page.Data["zones"]);
        Assert.Null(page.Schema["properties"]?["zones"]);
        Assert.DoesNotContain(page.Schema["required"]?.AsArray() ?? [], n => n?.ToString() == "zones");
        Assert.Contains("open_block_editor", page.Summary);
    }

    [Fact]
    public void Editor_tools_link_to_the_app_view()
    {
        foreach (var name in new[] { "OpenBlockEditor", "OpenItemEditor" })
        {
            var method = typeof(AuthorTools).GetMethod(name)!;
            var meta = method.GetCustomAttributes<McpMetaAttribute>().ToDictionary(m => m.Name);
            Assert.Equal(AppServer.EditorUri, JsonNode.Parse(meta["ui"].JsonValue!)!["resourceUri"]!.ToString());
            Assert.True(method.GetCustomAttribute<McpServerToolAttribute>()!.ReadOnly);
            // As tools/list sends it: _meta.ui.resourceUri, and the older flat key for hosts that still read it.
            var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool;
            Assert.Equal(AppServer.EditorUri, tool.Meta!["ui"]!["resourceUri"]!.ToString());
            Assert.Equal(AppServer.EditorUri, tool.Meta!["ui/resourceUri"]!.ToString());
        }
    }

    [Fact]
    public async Task The_app_view_is_one_html_file_served_as_a_ui_resource_next_to_the_skills()
    {
        Assert.StartsWith("<!DOCTYPE html>", AppServer.Html);
        Assert.Contains("<script type=\"module\">", AppServer.Html);
        Assert.DoesNotContain(" src=\"", AppServer.Html.Split("<script type=\"module\">")[0]); // nothing loaded from elsewhere
        var content = Assert.IsType<TextResourceContents>(Assert.Single(AppServer.Read().Contents));
        Assert.Equal("text/html;profile=mcp-app", content.MimeType);
        Assert.Equal(AppServer.EditorUri, content.Uri);

        var options = new McpServerOptions();
        options.Handlers.ListResourcesHandler = (_, _) => ValueTask.FromResult(new ListResourcesResult { Resources = [new Resource { Uri = "skill://author/x/SKILL.md", Name = "x" }] });
        AppServer.Configure(options);
        var listed = await options.Handlers.ListResourcesHandler!(null!, default);
        Assert.Equal([AppServer.EditorUri, "skill://author/x/SKILL.md"], listed.Resources.Select(r => r.Uri));
    }
}
