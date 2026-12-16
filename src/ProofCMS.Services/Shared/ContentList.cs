using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;

namespace ProofCMS.Services.Shared;

/// <summary>
/// Where a page stands, as people see it:
/// live (the live version is the latest), edits (live, with a newer draft), draft (never published),
/// pending (in AI review, awaiting approval or approved and waiting to publish), changes (sent back by an approver or the AI Agent).
/// </summary>
public static class ContentStatus
{
    public const string Live = "live", Edits = "edits", Draft = "draft", Pending = "pending", Changes = "changes";
    public static readonly IReadOnlyList<string> All = [Live, Edits, Draft, Pending, Changes];

    public static string Label(string status) => status switch
    {
        Live => "Live",
        Edits => "Live, with edits",
        Pending => "Awaiting approval",
        Changes => "Changes requested",
        _ => "Draft, not live",
    };
}

public sealed record ContentListInput(
    string Site, string? Query = null, string? Schema = null, string? Status = null, string? EditedBy = null, string? Section = null,
    string Sort = "edited", int Skip = 0, int Take = 50);

public sealed record ContentRow(
    string ItemId, string Title, string? Url, string Path, string? Schema, string? SchemaName, string Status, string StatusLabel,
    string? LatestVersionId, string? LiveVersionId, string? EditedBy, string? EditedByName, DateTimeOffset? EditedAt, string Section);

/// <summary>A top-level part of the site: pages under /products are in the "/products" section; pages at the top level are in "".</summary>
public sealed record ContentSection(string Key, string Name, string? Url, int Count);
public sealed record ContentFacet(string Value, string Label, int Count);

public sealed record ContentListResult(
    int Total, int Matched, int Skip, int Take, IReadOnlyList<ContentRow> Rows, IReadOnlyList<ContentSection> Sections,
    IReadOnlyList<ContentFacet> Schemas, IReadOnlyList<ContentFacet> Editors, IReadOnlyList<ContentFacet> Statuses);

/// <summary>
/// list_content: every page on a site with where it stands, for lists like Studio's All content. Filters (words in the title or address,
/// page type, status, who edited it last, section) and sorting run here, so a big site pages through without loading everything in the
/// browser. Counts per section, page type, editor and status describe the matching pages before paging, so filters can show them.
/// </summary>
public sealed class ListContent(CmsContext ctx)
{
    public const int MaxTake = 200;

    public async Task<ContentListResult> ExecuteAsync(CallerContext caller, ContentListInput input, CancellationToken ct = default)
    {
        if (input.Status is { Length: > 0 } st && !ContentStatus.All.Contains(st))
            throw CmsException.Invalid($"Status \"{st}\" isn't known. Use one of: {string.Join(", ", ContentStatus.All)}.");
        if (input.Sort is not ("edited" or "title" or "address"))
            throw CmsException.Invalid($"Sort \"{input.Sort}\" isn't known. Use edited, title or address.");

        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, input.Site, Permission.ReadDrafts, ct);
        var all = (await s.Items.ListDescendantsAsync(site.Id, Paths.WebRoot, ct))
            .Where(i => i.Kind == ItemKind.Page && i.ArchivedAt is null).ToList();
        var folders = (await s.Items.ListChildrenAsync(site.Id, (await s.Items.GetByPathAsync(site.Id, Paths.WebRoot, ct))?.Id ?? "", 0, 500, ct))
            .ToDictionary(i => i.Path, i => i.Name);

        var versions = (await s.Versions.GetManyAsync(all.Select(i => i.LatestVersionId).OfType<string>().Distinct(), ct)).ToDictionary(v => v.Id);
        var schemas = new Dictionary<string, (string Key, string Name)>();
        var users = new Dictionary<string, string>();
        var rows = new List<ContentRow>();
        foreach (var item in all)
        {
            var latest = item.LatestVersionId is { } lv && versions.TryGetValue(lv, out var v) ? v : null;
            if (item.SchemaId is { } sid && !schemas.ContainsKey(sid))
                schemas[sid] = await s.Schemas.GetAsync(sid, ct) is { } sc ? (sc.Key, sc.Name) : (sid, sid);
            var editor = latest?.CreatedBy;
            if (editor is not null && !users.ContainsKey(editor)) users[editor] = await NameAsync(s, editor, ct);
            var schema = item.SchemaId is null ? ((string, string)?)null : schemas[item.SchemaId];
            var status = await StatusAsync(s, item, latest, ct);
            var title = latest is null ? item.Name : PageMeta.Parse(latest.Meta).Title is { Length: > 0 } t ? t : item.Name;
            rows.Add(new ContentRow(item.Id, title, Paths.TreePathToUrl(item.Path), item.Path, schema?.Item1, schema?.Item2, status,
                ContentStatus.Label(status), latest?.Id, item.LiveVersionId, editor, editor is null ? null : users[editor], latest?.UpdatedAt,
                SectionOf(item.Path)));
        }

        var q = input.Query?.Trim();
        var matching = rows.Where(r =>
            (string.IsNullOrEmpty(q) || r.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || (r.Url ?? "").Contains(q, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(input.Schema) || string.Equals(r.Schema, input.Schema, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(input.Status) || r.Status == input.Status)
            && (string.IsNullOrEmpty(input.EditedBy) || r.EditedBy == input.EditedBy || string.Equals(r.EditedByName, input.EditedBy, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(input.Section) || r.Section == NormalizeSection(input.Section))).ToList();
        matching = input.Sort switch
        {
            "title" => matching.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Url, StringComparer.Ordinal).ToList(),
            "address" => matching.OrderBy(r => r.Url ?? r.Path, StringComparer.Ordinal).ToList(),
            _ => matching.OrderByDescending(r => r.EditedAt ?? DateTimeOffset.MinValue).ThenBy(r => r.Url, StringComparer.Ordinal).ToList(),
        };

        var sections = matching.GroupBy(r => r.Section).Select(g => new ContentSection(g.Key,
                g.Key == "" ? "Top level" : folders.TryGetValue(Paths.WebRoot + g.Key, out var n) ? n : g.Key.TrimStart('/'),
                g.Key == "" ? "/" : g.Key, g.Count()))
            .OrderBy(x => x.Key == "" ? 0 : 1).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        IReadOnlyList<ContentFacet> Facet(Func<ContentRow, string?> value, Func<ContentRow, string?> label) =>
            matching.Where(r => value(r) is not null).GroupBy(value).Select(g => new ContentFacet(g.Key!, label(g.First()) ?? g.Key!, g.Count()))
                .OrderBy(f => f.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        var statuses = ContentStatus.All.Select(x => new ContentFacet(x, ContentStatus.Label(x), matching.Count(r => r.Status == x))).Where(f => f.Count > 0).ToList();

        var skip = Math.Max(0, input.Skip);
        var take = Math.Clamp(input.Take, 1, MaxTake);
        return new ContentListResult(rows.Count, matching.Count, skip, take, matching.Skip(skip).Take(take).ToList(), sections,
            Facet(r => r.Schema, r => r.SchemaName), Facet(r => r.EditedBy, r => r.EditedByName), statuses);
    }

    /// <summary>"/products" for /web/products/cloud-x; "" for a page at the top level (/web/about, the home page).</summary>
    public static string SectionOf(string treePath)
    {
        var rest = treePath.Length > Paths.WebRoot.Length ? treePath[(Paths.WebRoot.Length + 1)..] : "";
        var slash = rest.IndexOf('/');
        return slash < 0 ? "" : "/" + rest[..slash];
    }

    private static string NormalizeSection(string section)
    {
        var x = section.Trim();
        return x is "/" or "top" ? "" : "/" + x.Trim('/').Split('/')[0].ToLowerInvariant();
    }

    private static async Task<string> NameAsync(IStoreSession s, string userId, CancellationToken ct)
    {
        if (userId == ReviewActors.AiAgentUserId) return ReviewActors.AiAgentName;
        var u = await s.Identity.GetUserAsync(userId, ct);
        return u is null ? userId : u.Name is { Length: > 0 } n ? n : u.Email;
    }

    private static async Task<string> StatusAsync(IStoreSession s, Item item, ItemVersion? latest, CancellationToken ct)
    {
        if (latest is null) return item.LiveVersionId is null ? ContentStatus.Draft : ContentStatus.Live;
        if (latest.Id == item.LiveVersionId) return ContentStatus.Live;
        switch (latest.State)
        {
            case VersionState.PendingApproval or VersionState.InReview or VersionState.Approved: return ContentStatus.Pending;
            case VersionState.Returned: return ContentStatus.Changes;
            case VersionState.Published: return ContentStatus.Live;
        }
        // A draft that an approver sent back: its last move was from awaiting approval (or approved) to draft, by someone else.
        var last = (await s.Versions.ListEventsAsync(latest.Id, ct)).LastOrDefault();
        if (last is { FromState: VersionState.PendingApproval or VersionState.Approved, ToState: VersionState.Draft } && last.ActorUserId != latest.CreatedBy)
            return ContentStatus.Changes;
        return item.LiveVersionId is null ? ContentStatus.Draft : ContentStatus.Edits;
    }
}
