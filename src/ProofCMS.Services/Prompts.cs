using System.Text.RegularExpressions;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;

namespace ProofCMS.Services.Prompts;

public sealed record PromptInfo(string Id, string Key, string Title, string Body, bool Starter, string Scope, IReadOnlyList<string> Placeholders, IReadOnlyList<string> Roles);

/// <summary>
/// Site and built-in prompt templates are configuration managed by Admins. Usage is a counter only:
/// no prompt text from users and no user ids are stored.
/// </summary>
public static partial class PromptCatalog
{
    public static readonly PromptTemplate[] BuiltIns =
    [
        new() { Id = "prm_builtin_create_page", Key = "create-page", Title = "Create a page", Starter = true, Sort = 10, Roles = [Role.Author],
            Body = "I want to create a new page on {site}. Ask me what it is for, then propose the URL, title, description and layout with propose_page. Search for existing content I can reuse before writing anything new. Show me the plan before you create it." },
        new() { Id = "prm_builtin_update_page", Key = "update-page", Title = "Update an existing page", Starter = true, Sort = 20, Roles = [Role.Author],
            Body = "I want to update an existing page on {site}. Ask which page (or search for it), show me its current blocks, then make the change I describe as a draft and show me the preview." },
        new() { Id = "prm_builtin_find_reuse", Key = "find-reuse", Title = "Find content to reuse", Sort = 30, Roles = [Role.Author],
            Body = "Search {site} for content about: {topic}. Show where each result is used and whether I can edit or reuse it." },
        new() { Id = "prm_builtin_fix_checks", Key = "fix-checks", Title = "Fix check findings", Sort = 40, Roles = [Role.Author],
            Body = "Run check_draft on my latest draft of {item} and fix every finding you can. Tell me which ones need my decision." },
        new() { Id = "prm_builtin_my_work", Key = "resume-work", Title = "Resume my work", Starter = true, Sort = 50, Roles = [Role.Author],
            Body = "Show my drafts, pending submissions and rejections on {site} (my_work). For rejected items, summarise the approver's comments and propose fixes." },
        new() { Id = "prm_builtin_review_queue", Key = "review-queue", Title = "Review my queue", Starter = true, Sort = 10, Roles = [Role.Approver],
            Body = "Show my approval queue on {site}, highest risk first. For each submission summarise what changed, the check results and which live pages are affected. Do not approve anything until I say so." },
    ];

    public static async Task EnsureBuiltInsAsync(IStore store, CancellationToken ct = default)
    {
        await using var s = await store.OpenAsync(ct);
        var existing = (await s.Prompts.ListAsync(null, ct)).Where(p => p.SiteId is null).Select(p => p.Key).ToHashSet();
        foreach (var p in BuiltIns.Where(b => !existing.Contains(b.Key))) await s.Prompts.AddAsync(p.Clone(), ct);
        await s.CommitAsync(ct);
    }

    public static IReadOnlyList<string> Placeholders(string body) =>
        PlaceholderRegex().Matches(body).Select(m => m.Groups[1].Value).Distinct().ToList();

    public static string Render(string body, IReadOnlyDictionary<string, string> args) =>
        PlaceholderRegex().Replace(body, m => args.TryGetValue(m.Groups[1].Value, out var v) && !string.IsNullOrWhiteSpace(v) ? v : m.Value);

    internal static bool VisibleTo(PromptTemplate p, CallerContext caller, string? siteId)
    {
        if (!p.Active) return false;
        if (p.Roles.Length == 0) return true;
        var roles = siteId is null ? caller.AllRoles() : caller.RolesFor(siteId);
        return p.Roles.Any(roles.Contains);
    }

    internal static PromptInfo Info(PromptTemplate p) =>
        new(p.Id, p.Key, p.Title, p.Body, p.Starter, p.SiteId is null ? "built-in" : "site", Placeholders(p.Body),
            p.Roles.Select(r => r.ToString().ToLowerInvariant()).ToList());

    [GeneratedRegex(@"\{([a-z_][a-z0-9_]*)\}")] private static partial Regex PlaceholderRegex();
}

/// <summary>Prompt templates for one site: the starter buttons and common prompts the caller's roles may use.</summary>
public sealed class ListPromptTemplates(CmsContext ctx)
{
    public async Task<IReadOnlyList<PromptInfo>> ExecuteAsync(CallerContext caller, string? site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        string? siteId = site is null ? null : (await Load.SiteAsync(s, caller, site, Permission.ReadPublished, ct)).Id;
        return (await s.Prompts.ListAsync(siteId, ct)).Where(p => PromptCatalog.VisibleTo(p, caller, siteId)).Select(PromptCatalog.Info).ToList();
    }
}

/// <summary>A prompt template offered as an MCP prompt: built-in ones by key, site ones as "{site}.{key}".</summary>
public sealed record PromptMenuEntry(string Name, string? Site, PromptInfo Prompt);

/// <summary>
/// Every prompt template the caller may use across their sites, for the MCP prompts list (prompts/list has no site argument).
/// Built-in templates appear once by key; a site's own templates are named "{site}.{key}". roleFilter keeps templates for one role.
/// </summary>
public sealed class ListPromptMenu(CmsContext ctx)
{
    public async Task<IReadOnlyList<PromptMenuEntry>> ExecuteAsync(CallerContext caller, Role? roleFilter = null, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        bool ForRole(PromptTemplate p) => roleFilter is null || p.Roles.Length == 0 || p.Roles.Contains(roleFilter.Value);
        var result = new List<PromptMenuEntry>();
        foreach (var p in (await s.Prompts.ListAsync(null, ct)).Where(p => p.SiteId is null && ForRole(p) && PromptCatalog.VisibleTo(p, caller, null)))
            result.Add(new(p.Key, null, PromptCatalog.Info(p)));
        foreach (var site in await s.Sites.ListAsync(ct))
        {
            if (caller.RolesFor(site.Id).Count == 0) continue;
            foreach (var p in (await s.Prompts.ListAsync(site.Id, ct)).Where(p => p.SiteId == site.Id && ForRole(p) && PromptCatalog.VisibleTo(p, caller, site.Id)))
                result.Add(new($"{site.Key}.{p.Key}", site.Key, PromptCatalog.Info(p)));
        }
        return result;
    }
}

public sealed record UsedPrompt(string Id, string Title, string Text, IReadOnlyList<string> MissingPlaceholders);

/// <summary>Uses a prompt template (MCP prompts/get): fills placeholders and counts the use (counter only).</summary>
public sealed class UsePromptTemplate(CmsContext ctx)
{
    public async Task<UsedPrompt> ExecuteAsync(CallerContext caller, string id, IReadOnlyDictionary<string, string> args, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var p = await s.Prompts.GetAsync(id, ct) ?? throw CmsException.NotFound("Prompt template", id, "The MCP prompts list (prompts/list) shows what is available.");
        if (p.SiteId is not null) caller.Require(p.SiteId, Permission.ReadPublished);
        if (!PromptCatalog.VisibleTo(p, caller, p.SiteId)) throw CmsException.Forbidden("This prompt is not available for your roles.");
        await s.Prompts.IncrementUsageAsync(p.Id, ct);
        await s.CommitAsync(ct);
        var text = PromptCatalog.Render(p.Body, args);
        return new UsedPrompt(p.Id, p.Title, text, PromptCatalog.Placeholders(text));
    }
}

public sealed record PromptInput(string? Site, string Key, string Title, string Body, IReadOnlyList<string>? Roles = null, bool Starter = false, int Sort = 100, bool Active = true);

/// <summary>manage_prompt_templates: site Admins manage their site's templates; global Admins the built-ins.</summary>
public sealed class ManagePromptTemplates(CmsContext ctx)
{
    public async Task<WriteResult<PromptInfo>> UpsertAsync(CallerContext caller, PromptInput input, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        string? siteId = null;
        if (input.Site is null) caller.RequireGlobal(Permission.ManageIdentity);
        else siteId = (await Load.SiteAsync(s, caller, input.Site, Permission.ManageIdentity, ct)).Id;
        if (!Regex.IsMatch(input.Key, "^[a-z0-9][a-z0-9-]{1,40}$")) throw CmsException.Invalid($"Key '{input.Key}' is not valid.", "Use lower-case letters, digits and hyphens.");
        if (string.IsNullOrWhiteSpace(input.Body) || input.Body.Length > 4000) throw CmsException.Invalid("Body must be 1–4000 characters.");
        var roles = (input.Roles ?? []).Select(r => Enum.TryParse<Role>(r, true, out var role) ? role : throw CmsException.Invalid($"Unknown role '{r}'.")).Distinct().ToArray();
        var existing = (await s.Prompts.ListAsync(siteId, ct)).FirstOrDefault(p => p.SiteId == siteId && p.Key == input.Key);
        var p = existing ?? new PromptTemplate { SiteId = siteId, Key = input.Key };
        p.Title = input.Title; p.Body = input.Body; p.Roles = roles; p.Starter = input.Starter; p.Sort = input.Sort; p.Active = input.Active;
        if (existing is null) await s.Prompts.AddAsync(p, ct); else await s.Prompts.UpdateAsync(p, ct);
        var summary = $"{(existing is null ? "Added" : "Updated")} prompt template '{p.Title}'{(p.Active ? "" : " (inactive)")}.";
        await Audit.WriteAsync(s, ctx, caller, "manage_prompt_templates", summary, siteId, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<PromptInfo>(summary, opts.DryRun, PromptCatalog.Info(p));
    }

    public async Task<IReadOnlyList<object>> UsageAsync(CallerContext caller, string? site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        string? siteId = null;
        if (site is null) caller.RequireGlobal(Permission.ManageIdentity);
        else siteId = (await Load.SiteAsync(s, caller, site, Permission.ManageIdentity, ct)).Id;
        return (await s.Prompts.ListAsync(siteId, ct)).OrderByDescending(p => p.UsageCount)
            .Select(p => (object)new { p.Id, p.Key, p.Title, scope = p.SiteId is null ? "built-in" : "site", uses = p.UsageCount, p.Active }).ToList();
    }
}
