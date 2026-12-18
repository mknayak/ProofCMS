using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services.Shared;

namespace ProofCMS.Services.Authoring;

/// <summary>
/// The screens of the ProofCMS MCP app (ui://proofcms/editor) beyond the block and item editor: the content tree, one page with
/// its blocks and Publish, and a new page form. open_content_tree (with new_page_under for the form) and open_page return these
/// views. Hosts that show MCP apps draw the screen from it, and the screen loads the rest through the same tools as the signed-in
/// person. Hosts without apps get the view as JSON plus a Summary that says which tools do the same work, so nothing here is only
/// reachable through the UI.
/// </summary>
public static class AppViewKinds
{
    public const string Tree = "tree";
    public const string Page = "page";
    public const string NewPage = "new_page";
}

/// <summary>What the caller may do on the site: the screens hide buttons the server would refuse anyway.</summary>
public sealed record AppAccess(bool Edit, bool Submit, bool Approve, bool Publish)
{
    public static AppAccess For(CallerContext caller, string siteId) => new(
        caller.Has(siteId, Permission.EditContent), caller.Has(siteId, Permission.SubmitForApproval),
        caller.Has(siteId, Permission.Approve), caller.Has(siteId, Permission.Publish));
}

/// <summary>A site the caller can open in the tree.</summary>
public sealed record AppSite(string Key, string Name);

public sealed record ContentTreeView(string View, string Site, string SiteName, string Path, TreeNode Tree, IReadOnlyList<AppSite> Sites, AppAccess Can, string Summary);

public sealed record PageView(string View, string Site, ItemSummary Item, VersionSummary? Latest, VersionSummary? Live, AppAccess Can, string Summary);

public sealed record PageTypeOption(string Key, string Name);

public sealed record NewPageView(string View, string Site, string Parent, IReadOnlyList<PageTypeOption> PageTypes, AppAccess Can, string Summary);

public sealed record OpenContentTreeInput(string? Site = null, string? Path = null, int Depth = 2);
public sealed record OpenPageInput(string Item, string? Site = null);
public sealed record OpenNewPageInput(string? Site, string? Parent = null);

internal static class AppSites
{
    /// <summary>The sites the caller can read drafts on; with no site named and exactly one such site, that one.</summary>
    public static async Task<(Site Site, IReadOnlyList<AppSite> All)> PickAsync(IStoreSession s, CallerContext caller, string? site, CancellationToken ct)
    {
        var readable = (await s.Sites.ListAsync(ct)).Where(x => caller.Has(x.Id, Permission.ReadDrafts)).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        var all = readable.Select(x => new AppSite(x.Key, x.Name)).ToList();
        if (!string.IsNullOrWhiteSpace(site)) return (await Load.SiteAsync(s, caller, site, Permission.ReadDrafts, ct), all);
        return readable.Count switch
        {
            1 => (readable[0], all),
            0 => throw CmsException.Forbidden("You can't see drafts on any site.", "Ask an Admin to add you to a site's Authors group."),
            _ => throw CmsException.Invalid("Which site? You work on more than one.", $"Pass site: one of {string.Join(", ", all.Select(x => x.Key))}."),
        };
    }
}

/// <summary>open_content_tree: the site's pages (or reusable items) as a tree, two levels open, each with where it stands.</summary>
public sealed class OpenContentTree(CmsContext ctx)
{
    public async Task<ContentTreeView> ExecuteAsync(CallerContext caller, OpenContentTreeInput input, CancellationToken ct = default)
    {
        Site site;
        IReadOnlyList<AppSite> sites;
        await using (var s = await ctx.Store.OpenAsync(ct))
            (site, sites) = await AppSites.PickAsync(s, caller, input.Site, ct);
        var path = string.IsNullOrWhiteSpace(input.Path) || input.Path == "/" ? Paths.WebRoot : input.Path.Trim();
        var tree = await new BrowseHierarchy(ctx).ExecuteAsync(caller, site.Key, path, Math.Clamp(input.Depth, 1, 4), 0, 200, ct);
        var count = Count(tree) - 1;
        var where = tree.Item.Url ?? tree.Item.Path;
        return new ContentTreeView(AppViewKinds.Tree, site.Key, site.Name, tree.Item.Path, tree, sites, AppAccess.For(caller, site.Id),
            $"Opened the content tree of {site.Name} at {where} ({count} {(count == 1 ? "entry" : "entries")} shown). The author can open a page, " +
            "or start a new page under any page, from there. Without the app: browse_hierarchy lists the same tree, get_item opens a page and propose_page then create_page add one.");
    }

    private static int Count(TreeNode n) => 1 + (n.Children?.Sum(Count) ?? 0);
}

/// <summary>open_page: one page with its details, blocks and Publish (submit for review). The screen loads fields, checks and review itself.</summary>
public sealed class OpenPage(CmsContext ctx)
{
    public async Task<PageView> ExecuteAsync(CallerContext caller, OpenPageInput input, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var item = await Load.ItemAsync(s, caller, input.Item, Permission.ReadDrafts, ct, input.Site);
        if (item.Kind != ItemKind.Page)
            throw CmsException.Invalid("That item is not a page.", "Use open_item_editor for reusable content and media items.");
        var latest = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
        var live = item.LiveVersionId is null ? null : await s.Versions.GetAsync(item.LiveVersionId, ct);
        var summary = await Shape.ItemAsync(s, item, ct, latest: latest);
        var can = AppAccess.For(caller, item.SiteId);
        var where = summary.Url ?? summary.Path;
        var state = latest is null ? "no version yet" : Shape.StateLabel(latest.State);
        return new PageView(AppViewKinds.Page, summary.Site, summary, latest is null ? null : Shape.Version(latest), live is null ? null : Shape.Version(live), can,
            $"Opened {summary.Name} ({where}, {state}) in the page screen. The author edits its details and blocks there, each saved to the draft, " +
            "and Publish submits it for review, where the site's review rules decide whether it goes live, comes back or waits for an approver. " +
            "Without the app: get_item, set_seo, edit_blocks, set_brief, submit_for_approval and get_review do the same.");
    }
}

/// <summary>open_content_tree with new_page_under: the new page form, with the page types the site allows and the parent the page will live under.</summary>
public sealed class OpenNewPage(CmsContext ctx)
{
    public async Task<NewPageView> ExecuteAsync(CallerContext caller, OpenNewPageInput input, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var (site, _) = await AppSites.PickAsync(s, caller, input.Site, ct);
        var can = AppAccess.For(caller, site.Id);
        if (!can.Edit) throw CmsException.Forbidden($"Creating pages on {site.Key} needs the Author role.", "Ask an Admin to add you to the site's Authors group.");
        var parentPath = string.IsNullOrWhiteSpace(input.Parent) || input.Parent.Trim() == "/" ? Paths.WebRoot : input.Parent.Trim();
        var parent = await Load.ItemAsync(s, caller, parentPath, Permission.ReadDrafts, ct, site.Key);
        if (!parent.Path.StartsWith(Paths.WebRoot, StringComparison.Ordinal))
            throw CmsException.Invalid("A new page lives under another page or the top level, not under reusable content.", "Pass a page URL such as /products, or / for the top level.");
        var parentUrl = Paths.TreePathToUrl(parent.Path) ?? "/";
        var types = new List<PageTypeOption>();
        foreach (var sc in await s.Schemas.ListAsync(site.Id, SchemaKind.Page, ct))
            if (sc.Status == SchemaStatus.Active) types.Add(new PageTypeOption(sc.Key, sc.Name));
        types.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        var none = types.Count == 0 ? " The site has no page types yet, so request_schema asks its developers for one." : "";
        return new NewPageView(AppViewKinds.NewPage, site.Key, parentUrl, types, can,
            $"Opened the new page form on {site.Name}, under {parentUrl}. The author picks a page type, title and address there; " +
            $"Create makes a draft with create_page, which checks the address first. Nothing is published.{none}");
    }
}
