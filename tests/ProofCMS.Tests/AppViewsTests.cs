using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using ProofCMS.Core;
using ProofCMS.MCP;
using ProofCMS.MCP.Apps;
using ProofCMS.MCP.Tools;
using ProofCMS.Identity;
using ProofCMS.Services.Authoring;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>open_content_tree (and its new page form) and open_page: the app's screens beyond the form editor.</summary>
public class AppViewsTests
{
    [Fact]
    public async Task Content_tree_opens_the_only_site_with_pages_states_and_what_the_author_may_do()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("ana@demo.local");

        var view = await new OpenContentTree(cms.Ctx).ExecuteAsync(author, new OpenContentTreeInput());

        Assert.Equal("tree", view.View);
        Assert.Equal("demo", view.Site);
        Assert.Equal(Paths.WebRoot, view.Path);
        Assert.Contains(view.Tree.Children!, n => n.Item.Url == "/");
        Assert.Equal(["demo"], view.Sites.Select(s => s.Key));
        Assert.Equal(new AppAccess(Edit: true, Submit: true, Approve: false, Publish: false), view.Can);
        Assert.Contains("browse_hierarchy", view.Summary); // hosts without apps still know where to go
    }

    [Fact]
    public async Task Approvers_see_the_tree_and_pages_but_cannot_edit()
    {
        var cms = await CreateAsync();
        var tree = await new OpenContentTree(cms.Ctx).ExecuteAsync(cms.Approver, new OpenContentTreeInput("demo"));
        Assert.False(tree.Can.Edit);
        Assert.True(tree.Can.Approve);

        var page = await new OpenPage(cms.Ctx).ExecuteAsync(cms.Approver, new OpenPageInput("/", "demo"));
        Assert.False(page.Can.Edit);
        await Assert.ThrowsAsync<CmsException>(() => new OpenNewPage(cms.Ctx).ExecuteAsync(cms.Approver, new OpenNewPageInput("demo")));
    }

    [Fact]
    public async Task Page_screen_returns_the_page_and_its_state_and_refuses_items_that_are_not_pages()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("ana@demo.local");

        var page = await new OpenPage(cms.Ctx).ExecuteAsync(author, new OpenPageInput("/", "demo"));
        Assert.Equal("page", page.View);
        Assert.Equal("/", page.Item.Url);
        Assert.NotNull(page.Latest);
        Assert.True(page.Can.Edit && page.Can.Submit);
        Assert.Contains("submit_for_approval", page.Summary);

        var quote = (await new Services.Shared.BrowseHierarchy(cms.Ctx).ExecuteAsync(author, "demo", Paths.DataRoot, 2))
            .Children!.SelectMany(c => c.Children ?? []).First(c => c.Item.Kind == "content");
        var notPage = await Assert.ThrowsAsync<CmsException>(() => new OpenPage(cms.Ctx).ExecuteAsync(author, new OpenPageInput(quote.Item.Id, "demo")));
        Assert.Contains("open_item_editor", notPage.Fix);
    }

    [Fact]
    public async Task New_page_form_lists_active_page_types_under_the_parent()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("ana@demo.local");

        var form = await new OpenNewPage(cms.Ctx).ExecuteAsync(author, new OpenNewPageInput(null));
        Assert.Equal("new_page", form.View);
        Assert.Equal("/", form.Parent);
        Assert.Contains(form.PageTypes, t => t.Key == "LandingPage");

        await Assert.ThrowsAsync<CmsException>(() => new OpenNewPage(cms.Ctx).ExecuteAsync(author, new OpenNewPageInput("demo", Paths.DataRoot)));
    }

    [Fact]
    public async Task Views_serialize_with_the_names_the_app_reads()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("ana@demo.local");
        var tree = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(await new OpenContentTree(cms.Ctx).ExecuteAsync(author, new OpenContentTreeInput()), Json.Options))!;
        Assert.Equal("tree", tree["view"]!.ToString());
        Assert.True(tree["can"]!["edit"]!.GetValue<bool>());
        Assert.NotNull(tree["tree"]!["item"]!["path"]);
        Assert.NotNull(tree["tree"]!["childCount"]);
        var page = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(await new OpenPage(cms.Ctx).ExecuteAsync(author, new OpenPageInput("/", "demo")), Json.Options))!;
        Assert.Equal("page", page["view"]!.ToString());
        Assert.NotNull(page["item"]!["id"]);
        var form = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(await new OpenNewPage(cms.Ctx).ExecuteAsync(author, new OpenNewPageInput("demo")), Json.Options))!;
        Assert.Equal("new_page", form["view"]!.ToString());
        Assert.NotNull(form["pageTypes"]![0]!["key"]);
    }

    [Theory]
    [InlineData(typeof(SharedTools), "OpenContentTree")]
    [InlineData(typeof(SharedTools), "OpenPage")]
    public void Screen_tools_link_to_the_app_and_are_read_only(Type type, string name)
    {
        var method = type.GetMethod(name)!;
        Assert.True(method.GetCustomAttribute<McpServerToolAttribute>()!.ReadOnly);
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool;
        Assert.Equal(AppServer.EditorUri, tool.Meta!["ui"]!["resourceUri"]!.ToString());
        Assert.Equal(AppServer.EditorUri, tool.Meta!["ui/resourceUri"]!.ToString());
    }

    [Fact]
    public void Tree_and_page_screens_are_on_the_author_and_approver_endpoints_only()
    {
        foreach (var name in new[] { "OpenContentTree", "OpenPage" })
            Assert.Equal([Role.Author, Role.Approver], typeof(SharedTools).GetMethod(name)!.GetCustomAttribute<ShownOnAttribute>()!.Endpoints);
    }
}
