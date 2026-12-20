using System.ComponentModel;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Channels;
using ProofCMS.Services.Prompts;
using ProofCMS.Services.Shared;
using ModelContextProtocol.Server;

namespace ProofCMS.MCP.Tools;

[McpServerToolType, ToolProfile]
public sealed class SharedTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "whoami", ReadOnly = true), Description("Returns the signed-in user, their roles per site, the tools and skills on this endpoint, and the other endpoints they can connect to. Call this first.")]
    public Task<string> WhoAmI() => Read(async c =>
    {
        var me = await new WhoAmI(ctx).ExecuteAsync(c);
        var endpoint = Endpoint;
        var roles = c.AllRoles();
        var skills = Skills.SkillCatalog.For(endpoint, roles).Select(s => new { name = s.Name, uri = s.Uri, description = s.Description }).ToList();
        var endpoints = McpEndpoint.Every.Where(e => e.Role is null || roles.Contains(e.Role.Value)).Select(e => e.Path).ToList();
        return new { me, endpoint = endpoint.Path, tools = ToolCatalog.ToolsFor(endpoint, roles), skills, endpoints };
    });

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "browse_hierarchy", ReadOnly = true), Description("Lists the content tree under a path (/web for pages, /data for reusable items), with each node's kind, URL and state.")]
    public Task<string> BrowseHierarchy(
        [Description("Site key, e.g. 'demo'.")] string site,
        [Description("Tree path or page URL. Default /web.")] string path = Paths.WebRoot,
        [Description("Levels to expand (0-4).")] int depth = 1,
        int skip = 0, int take = 50) =>
        Read(c => new BrowseHierarchy(ctx).ExecuteAsync(c, site, path, depth, skip, take));

    [McpServerTool(Name = "open_content_tree", ReadOnly = true), McpMeta("ui", JsonValue = Apps.AppServer.EditorToolMeta), McpMeta("ui/resourceUri", Apps.AppServer.EditorUri)]
    [ShownOn(Role.Author, Role.Approver)]
    [Description("Opens the site's content tree in ProofCMS's screens, inside the chat where the client shows MCP apps: pages with where each stands (draft, in review, awaiting approval, live), expandable, with buttons to open a page or start a new page under it. Use it when the author wants to see or work through the site's pages by hand. With new_page_under it opens straight to the new page form (page type, title, address) under that page instead; Create there checks the address and makes a draft with create_page, and nothing is published. Returns the tree two levels deep, or the form's page types; clients without apps can read it as text and use browse_hierarchy, or propose_page then create_page.")]
    public Task<string> OpenContentTree(
        [Description("Site key, e.g. 'demo'. Optional when you work on one site.")] string? site = null,
        [Description("Tree path or page URL to start at. Default /web (all pages); /data shows reusable items.")] string? path = null,
        [Description("Levels to expand (1-4). Default 2.")] int depth = 2,
        [Description("Open the new page form under this page URL instead, e.g. /products, or / for the top level. Needs the Author role.")] string? new_page_under = null) =>
        Read(async c => new_page_under is null
            ? (object)await new OpenContentTree(ctx).ExecuteAsync(c, new OpenContentTreeInput(site, path, depth))
            : await new OpenNewPage(ctx).ExecuteAsync(c, new OpenNewPageInput(site, new_page_under)));

    [McpServerTool(Name = "open_page", ReadOnly = true), McpMeta("ui", JsonValue = Apps.AppServer.EditorToolMeta), McpMeta("ui/resourceUri", Apps.AppServer.EditorUri)]
    [ShownOn(Role.Author, Role.Approver)]
    [Description("Opens one page in ProofCMS's page screen, inside the chat where the client shows MCP apps: its title and description, its blocks by zone (add, edit, move, remove), its checks, and Publish, which saves the brief and submits the page for review so the site's AI review and approval rules decide whether it goes live. Every button calls the same tools as the signed-in person (set_seo, edit_blocks, set_brief, submit_for_approval); nothing goes live without those rules. Returns the page's summary and state; clients without apps can use get_item and those tools.")]
    public Task<string> OpenPage([Description("Page id, tree path or URL, e.g. /about.")] string item, string? site = null) =>
        Read(c => new OpenPage(ctx).ExecuteAsync(c, new OpenPageInput(item, site)));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "list_content", ReadOnly = true), Description("Lists a site's pages with where each stands (live, live with edits, draft, awaiting approval, changes requested), its page type, section and who edited it last. Filters, sorting and paging run on the server; counts per section, page type, editor and status come back for the matching pages. Use it to show or find pages by status; use search_content to find words inside content.")]
    public Task<string> ListContent(
        [Description("Site key, e.g. 'demo'.")] string site,
        [Description("Words in the page title or address.")] string? query = null,
        [Description("Page type (schema key), e.g. LandingPage.")] string? schema = null,
        [Description("live, edits, draft, pending or changes.")] string? status = null,
        [Description("User id or name of whoever edited the latest version.")] string? edited_by = null,
        [Description("Top-level section, e.g. /products; \"/\" for pages at the top level.")] string? section = null,
        [Description("edited (newest first, default), title or address.")] string sort = "edited",
        int skip = 0, int take = 50) =>
        Read(c => new ListContent(ctx).ExecuteAsync(c, new ContentListInput(site, query, schema, status, edited_by, section, sort, skip, take)));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "search_content", ReadOnly = true), Description("Searches pages and items you may see (drafts included where allowed). Hits point at the exact field (json_path) and say whether you can edit or reuse them. Use before creating something new.")]
    public Task<string> SearchContent(
        [Description("What to look for: words, an exact \"phrase\", or a code like SKU-2041.")] string query,
        [Description("Limit to one site.")] string? site = null,
        [Description("Limit to one schema key, e.g. Testimonial.")] string? schema = null,
        [Description("draft, in_review, returned, pending_approval, approved, published.")] string? state = null,
        [Description("Path or URL prefix, e.g. /products.")] string? path = null,
        [Description("page, content or media.")] string? kind = null,
        [Description("auto (hybrid: keyword + embeddings, default), keyword (exact terms, codes) or semantic (meaning).")] string mode = "auto",
        int take = 10) =>
        Read(c => new SearchContent(ctx).ExecuteAsync(c, new SearchContentInput(query, site, schema, state, path, kind, mode, take)));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "get_item", ReadOnly = true), Description("Returns an item or page with its latest and live versions. Set include_fields to get the field JSON and the schema outline.")]
    public Task<string> GetItem(
        [Description("Item id (itm_...), tree path (/data/...), or page URL (/about; needs site).")] string item,
        string? site = null,
        [Description("Include field JSON, meta and schema outline.")] bool include_fields = false,
        [Description("Show the live version's fields instead of the latest.")] bool live = false) =>
        Read(c => new GetItem(ctx).ExecuteAsync(c, item, site, include_fields, live));

    [McpServerTool(Name = "list_sites", ReadOnly = true), Description("Lists the sites you can work on: domains, locales, your roles, sign-in policy, edition (lite or proof), and how many schemas each defines or extends from global ones.")]
    public Task<string> ListSites() => Read(c => new ListSites(ctx).ExecuteAsync(c));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "list_schemas", ReadOnly = true), Description("Lists schemas available on a site (page, content, component, media).")]
    public Task<string> ListSchemas(string site, [Description("page, content, component or media.")] string? kind = null) =>
        Read(c => new ListSchemas(ctx).ExecuteAsync(c, site, kind));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "get_schema", ReadOnly = true), Description("Returns a component or page schema's exact fields, required properties, types, limits, nested components and JSON. Use this before constructing inline block data or choosing a page schema; include_json=true gives the full machine-readable JSON Schema.")]
    public Task<string> GetSchema(string site, [Description("Schema key, e.g. LandingPage.")] string key, [Description("Include the raw JSON Schema.")] bool include_json = false) =>
        Read(c => new GetSchema(ctx).ExecuteAsync(c, site, key, include_json));

    [ShownOn(Role.Author, Role.Developer)]
    [McpServerTool(Name = "search_components", ReadOnly = true), Description("Finds registered components and the page zones that allow them. Use this before adding or changing a block; pass a component name or intent, plus page_schema and/or zone when known. Then call get_schema to obtain the exact component fields, required properties and validation rules.")]
    public Task<string> SearchComponents(string site, string? query = null, [Description("Only zones of this page schema.")] string? page_schema = null, string? zone = null) =>
        Read(c => new SearchComponents(ctx).ExecuteAsync(c, site, query, page_schema, zone));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "where_used", ReadOnly = true), Description("Lists pages and items that reference an item, and whether that use is live.")]
    public Task<string> WhereUsed(string item, string? site = null) => Read(c => new WhereUsed(ctx).ExecuteAsync(c, item, site));

    // Shared, not Author-only: approvers re-run the checks during review (links can break after submission),
    // and Studio fills its Checks panel with it. Reading drafts is still checked in the use case.
    [ShownOn(Role.Author, Role.Approver)]
    [McpServerTool(Name = "check_draft", ReadOnly = true), Description("Runs the checks an approver will see: schema validity, links, SEO, accessibility, brand policy. Works on drafts and on versions waiting for approval.")]
    public Task<string> CheckDraft(string item, string? site = null) => Read(c => new ProofCMS.Services.Authoring.CheckDraft(ctx).ExecuteAsync(c, item, site));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "get_preview", ReadOnly = true), Description("Returns a signed preview link (valid 30 minutes) that renders a version with the built-in web channel, including drafts of anything it references.")]
    public Task<string> GetPreview([Description("Item id/path/URL (latest version) or a version id (ver_...).")] string item, string? site = null) =>
        Read(c => new GetPreview(ctx).ExecuteAsync(c, item, site));

    [ShownOn(Role.Author, Role.Approver, Role.Admin)]
    [McpServerTool(Name = "diff_versions", ReadOnly = true), Description("Field-level diff between two versions of the same item.")]
    public Task<string> DiffVersions(string from_version, string to_version) => Read(c => new DiffVersions(ctx).ExecuteAsync(c, from_version, to_version));

    [ShownOn(Role.Author, Role.Approver)]
    [McpServerTool(Name = "find_similar", ReadOnly = true), Description("Finds near-duplicate or reusable items for a text or an existing item, with a similarity score. Call it before creating something new.")]
    public Task<string> FindSimilar([Description("Text of what you are about to create.")] string? text = null,
        [Description("Or an existing item id/path/URL to compare.")] string? item = null, string? site = null, string? schema = null, int take = 5) =>
        Read(c => new FindSimilar(ctx).ExecuteAsync(c, new FindSimilarInput(text, item, site, schema, take)));

    [ShownOn(Role.Developer, Role.Admin)]
    [McpServerTool(Name = "list_channels", ReadOnly = true), Description("Channels that render this site's JSON (web built in), with how each renders every component.")]
    public Task<string> ListChannels(string site) => Read(c => new ListChannels(ctx).ExecuteAsync(c, site));

    [ShownOn(Role.Author, Role.Approver, Role.Developer, Role.Admin)] // not on /auditor/mcp: Auditors don't read drafts
    [McpServerTool(Name = "get_activity", ReadOnly = true), Description("Your own recent actions (audit trail).")]
    public Task<string> GetActivity(int take = 30) => Read(c => new GetActivity(ctx).ExecuteAsync(c, take));
}
