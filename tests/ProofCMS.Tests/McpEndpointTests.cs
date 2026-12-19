using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using ProofCMS.Core;
using ProofCMS.MCP;
using ProofCMS.MCP.Skills;
using ProofCMS.Services;
using ProofCMS.Services.Prompts;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Role endpoints (/author/mcp, ...), their tool lists, and the skills and prompts they serve.</summary>
public class McpEndpointTests
{
    private static IReadOnlySet<Role> Roles(params Role[] r) => new HashSet<Role>(r);
    private static readonly IReadOnlySet<Role> Everyone = Roles(Role.Author, Role.Approver, Role.Developer, Role.Admin, Role.Auditor);

    /// <summary>Tools merged into broader ones; no endpoint or skill may mention them.</summary>
    private static readonly string[] Retired =
    [
        "add_block", "move_block", "remove_block", "promote_block", "detach_block",
        "review_configs", "propose_review_config", "dry_run_review_config", "approve_review_config", "reject_review_config",
        "rollback_review_config", "export_review_config", "list_prompt_templates", "use_prompt_template",
    ];

    [Theory]
    [InlineData("/mcp", "all")]
    [InlineData("/author/mcp", "author")]
    [InlineData("/Approver/mcp", "approver")]
    [InlineData("/developer/mcp", "developer")]
    [InlineData("/admin/mcp", "admin")]
    public void Paths_map_to_endpoints(string path, string key) => Assert.Equal(key, McpEndpoint.ForPath(new PathString(path))?.Key);

    [Theory]
    [InlineData("/public/mcp/demo")]
    [InlineData("/mcpx")]
    [InlineData("/author")]
    [InlineData("/sites/demo/mcp")]
    public void Other_paths_are_not_authenticated_mcp_endpoints(string path) => Assert.Null(McpEndpoint.ForPath(new PathString(path)));

    [Fact]
    public void Role_endpoints_list_only_their_role_tools_and_stay_short()
    {
        var all = ToolCatalog.ToolsFor(McpEndpoint.All, Everyone);
        foreach (var endpoint in McpEndpoint.Roles)
        {
            var tools = ToolCatalog.ToolsFor(endpoint, Everyone);
            Assert.Contains("whoami", tools);
            Assert.True(tools.Count <= 35, $"{endpoint.Path} lists {tools.Count} tools.");
            Assert.True(tools.Count < all.Count);
            Assert.All(tools, t => Assert.True(ToolCatalog.RolesByTool[t].Count == 0 || ToolCatalog.RolesByTool[t].Contains(endpoint.Role!.Value), $"{t} on {endpoint.Path}"));
        }
        Assert.Contains("save_schema_draft", ToolCatalog.ToolsFor(McpEndpoint.Developer, Everyone));
        Assert.DoesNotContain("save_schema_draft", ToolCatalog.ToolsFor(McpEndpoint.Author, Everyone));
        Assert.DoesNotContain("approve", ToolCatalog.ToolsFor(McpEndpoint.Admin, Everyone));
        Assert.Contains("edit_blocks", ToolCatalog.ToolsFor(McpEndpoint.Author, Everyone));
        Assert.Contains("review_config", ToolCatalog.ToolsFor(McpEndpoint.Admin, Everyone));
        Assert.Empty(all.Intersect(Retired));
    }

    [Fact]
    public void A_role_endpoint_lists_nothing_for_someone_without_that_role()
    {
        Assert.Empty(ToolCatalog.ToolsFor(McpEndpoint.Developer, Roles(Role.Author)));
        Assert.NotEmpty(ToolCatalog.ToolsFor(McpEndpoint.Author, Roles(Role.Author)));
        // /mcp keeps the old behaviour: every tool the caller's roles allow.
        var combined = ToolCatalog.ToolsFor(McpEndpoint.All, Roles(Role.Author));
        Assert.Contains("create_page", combined);
        Assert.DoesNotContain("approve", combined);
    }

    [Fact]
    public void Calling_a_hidden_tool_explains_the_role_or_endpoint_needed()
    {
        // Approver on /mcp calls an Author tool: needs the role.
        var reason = ToolCatalog.HiddenReason("edit_blocks", McpEndpoint.All, Roles(Role.Approver));
        Assert.NotNull(reason);
        Assert.Contains("an Author tool", reason);
        Assert.Contains("manage_users", reason);

        // Author + Approver on /approver/mcp calls an Author tool: right role, wrong endpoint.
        reason = ToolCatalog.HiddenReason("edit_blocks", McpEndpoint.Approver, Roles(Role.Author, Role.Approver));
        Assert.NotNull(reason);
        Assert.Contains("/mcp or /author/mcp", reason);

        Assert.Null(ToolCatalog.HiddenReason("edit_blocks", McpEndpoint.All, Roles(Role.Author)));
        Assert.Null(ToolCatalog.HiddenReason("no_such_tool", McpEndpoint.All, Everyone));
    }

    [Fact]
    public void Every_role_has_skills_with_valid_frontmatter()
    {
        foreach (var endpoint in McpEndpoint.Roles)
            Assert.NotEmpty(SkillCatalog.For(endpoint, Everyone));
        foreach (var skill in SkillCatalog.All)
        {
            Assert.Equal(skill.Name, skill.Frontmatter["name"]);
            Assert.EndsWith($"/{skill.Name}/SKILL.md", skill.Uri);
            Assert.StartsWith("skill://", skill.Uri);
            Assert.Contains(skill.Files, f => f.Uri == skill.Uri);
            Assert.InRange(skill.Description.Length, 20, 1024);
            Assert.Matches("^sha256:[0-9a-f]{64}$", skill.Files[0].Digest);
        }
        Assert.Equal(SkillCatalog.All.Count, SkillCatalog.All.Select(s => s.Name).Distinct().Count());
    }

    [Fact]
    public void Skills_only_name_tools_their_endpoint_lists()
    {
        var known = ToolCatalog.RolesByTool.Keys.ToHashSet();
        foreach (var skill in SkillCatalog.All)
        {
            var endpoint = McpEndpoint.Roles.Single(e => e.Role == skill.Role);
            var listed = ToolCatalog.ToolsFor(endpoint, Everyone).ToHashSet();
            foreach (Match m in Regex.Matches(skill.Body, "`([a-z_]+)`"))
            {
                var word = m.Groups[1].Value;
                Assert.DoesNotContain(word, Retired);
                if (known.Contains(word)) Assert.True(listed.Contains(word), $"Skill {skill.Path} mentions {word}, which {endpoint.Path} doesn't list.");
            }
        }
    }

    [Fact]
    public void Skills_are_scoped_to_endpoint_and_roles()
    {
        Assert.All(SkillCatalog.For(McpEndpoint.Author, Everyone), s => Assert.Equal(Role.Author, s.Role));
        Assert.Empty(SkillCatalog.For(McpEndpoint.Developer, Roles(Role.Author)));
        Assert.Null(SkillCatalog.File(McpEndpoint.Author, Everyone, "skill://developer/channels/SKILL.md"));
        Assert.NotNull(SkillCatalog.File(McpEndpoint.Developer, Everyone, "skill://developer/channels/SKILL.md"));
        // /mcp serves the skills of every role the caller holds.
        var combined = SkillCatalog.For(McpEndpoint.All, Roles(Role.Author, Role.Developer)).Select(s => s.Role).Distinct().Order();
        Assert.Equal([Role.Author, Role.Developer], combined);
    }

    [Fact]
    public void Instructions_point_at_the_endpoint_skills()
    {
        var text = McpEndpoint.Developer.Instructions(Everyone);
        Assert.Contains("skill://developer/schemas-and-components/SKILL.md", text);
        Assert.DoesNotContain("skill://author/", text);

        var author = McpEndpoint.Author.Instructions(Roles(Role.Author));
        Assert.Contains("search_components", author);
        Assert.Contains("edit_blocks", author);
        Assert.Contains("Never use the public read-only endpoint", author);
    }

    [Fact]
    public void Frontmatter_must_be_flat_and_closed()
    {
        var (front, body) = SkillCatalog.ParseFrontmatter("---\nname: x\ndescription: \"Does x: well\"\n---\n# X\n", "t");
        Assert.Equal("Does x: well", front["description"]);
        Assert.StartsWith("# X", body);
        Assert.Throws<InvalidOperationException>(() => SkillCatalog.ParseFrontmatter("---\nname: x\nmetadata:\n  a: b\n---\n", "t"));
        Assert.Throws<InvalidOperationException>(() => SkillCatalog.ParseFrontmatter("# no frontmatter", "t"));
    }

    [Fact]
    public async Task Prompt_menu_lists_built_in_and_site_templates_for_the_role()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("menu@demo.local");
        await new ManagePromptTemplates(cms.Ctx).UpsertAsync(cms.Admin, new PromptInput("demo", "launch-page", "Product launch page",
            "Create a launch page for {product} on {site}.", ["author"], Starter: true), WriteOptions.Default);

        var menu = await new ListPromptMenu(cms.Ctx).ExecuteAsync(author, Role.Author);
        Assert.Contains(menu, e => e.Name == "create-page" && e.Site is null);
        Assert.Contains(menu, e => e.Name == "demo.launch-page" && e.Site == "demo" && e.Prompt.Placeholders.Contains("product"));
        Assert.DoesNotContain(menu, e => e.Name == "review-queue");

        Assert.Contains(await new ListPromptMenu(cms.Ctx).ExecuteAsync(cms.Approver, Role.Approver), e => e.Name == "review-queue");
        Assert.DoesNotContain(await new ListPromptMenu(cms.Ctx).ExecuteAsync(cms.Approver, Role.Approver), e => e.Name == "create-page");
        // Template names and skill names never collide, so both show up as prompts.
        Assert.Empty(SkillCatalog.All.Select(s => s.Name).Intersect(PromptCatalog.BuiltIns.Select(b => b.Key)));
    }
}
