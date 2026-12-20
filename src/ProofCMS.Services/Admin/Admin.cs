using System.Text.Json.Nodes;
using Regex = System.Text.RegularExpressions.Regex;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Publishing;
using ProofCMS.Repository;
using ProofCMS.Workflow;

namespace ProofCMS.Services.Admin;

/// <param name="Packages">Built-in packages to install on a new site. Null means the starter package; an empty list means none.</param>
public sealed record SiteInput(string Key, string? Name = null, string[]? Domains = null, string[]? Locales = null, string? DefaultLocale = null, JsonObject? Settings = null,
    string[]? Packages = null);
public sealed record SiteResult(Site Site, IReadOnlyList<Group> Groups);

/// <param name="Waiting">Changes in AI review or waiting for an Approver when the edition changed; they keep the path they started on.</param>
public sealed record EditionResult(string Site, string Edition, string Previous, string Describe, int Waiting);

/// <summary>manage_site: creates a site (with /web and /data roots and default groups) or updates it.</summary>
public sealed class ManageSite(CmsContext ctx)
{
    /// <summary>The package a new site gets unless it asks for others (or none).</summary>
    public const string DefaultPackage = "starter";

    /// <summary>The roles the person who creates a site gets on it, so they can author and build there straight away.
    /// Not Approver: nobody approves their own change, so publishing waits for someone added to the Approvers group.</summary>
    public static readonly Role[] CreatorRoles = [Role.Author, Role.Developer, Role.Admin];

    public async Task<WriteResult<SiteResult>> CreateAsync(CallerContext caller, SiteInput input, WriteOptions opts, CancellationToken ct = default)
    {
        caller.RequireGlobal(Permission.ManageSites);
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_site");
        if (!Regex.IsMatch(input.Key, "^[a-z0-9][a-z0-9-]{1,40}$")) throw CmsException.Invalid($"Site key '{input.Key}' is not valid.", "Use lower-case letters, digits and hyphens.");
        var packages = (input.Packages ?? [DefaultPackage]).Select(p => p.Trim().ToLowerInvariant()).Where(p => p.Length > 0).Distinct().ToList();
        if (packages.FirstOrDefault(p => Packages.PackageLibrary.Files(p) is null) is { } unknown)
            throw CmsException.Invalid($"There's no built-in package called '{unknown}'.",
                $"Built-in packages: {string.Join(", ", Packages.PackageLibrary.Names)}. Leave packages out for the starter package, or send [] for none.");

        var (result, site) = await SaveNewSiteAsync(caller, input, opts, ct);
        if (opts.DryRun || packages.Count == 0)
            return packages.Count == 0 ? result : result with { Summary = $"{result.Summary} It would get the {Names(packages)}." };

        // Packages install after the site is committed, each in its own step; the creator is a Developer there now.
        var developer = caller.WithSiteRoles(site.Id, CreatorRoles);
        var summary = result.Summary;
        foreach (var name in packages)
        {
            try
            {
                var installed = await new Packages.ManagePackages(ctx).InstallAsync(developer, site.Key, name, null, WriteOptions.Default, ct);
                summary += $" Installed the {name} package {installed.Data.Version}.";
            }
            catch (CmsException ex)
            {
                summary += $" The site was created, but installing the {name} package failed: {ex.Message} Install it with manage_packages.";
            }
        }
        return result with { Summary = summary };
    }

    private static string Names(IReadOnlyList<string> packages) =>
        packages.Count == 1 ? $"{packages[0]} package" : $"{string.Join(", ", packages)} packages";

    private async Task<(WriteResult<SiteResult> Result, Site Site)> SaveNewSiteAsync(CallerContext caller, SiteInput input, WriteOptions opts, CancellationToken ct)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        if (await s.Sites.GetByKeyAsync(input.Key, ct) is not null) throw CmsException.Conflict($"Site '{input.Key}' already exists.");
        var now = ctx.Clock.UtcNow;
        var locales = input.Locales is { Length: > 0 } l ? l : ["en"];
        var site = new Site
        {
            Key = input.Key, Name = input.Name ?? input.Key, Domains = input.Domains ?? [], Locales = locales,
            DefaultLocale = input.DefaultLocale ?? locales[0], Settings = (input.Settings ?? new JsonObject()).ToJsonString(), CreatedAt = now,
        };
        CheckRedirects(Json.ParseObject(site.Settings));
        CheckEdition(Json.ParseObject(site.Settings));
        await s.Sites.AddAsync(site, ct);
        var web = new Item { SiteId = site.Id, Kind = ItemKind.Folder, Slug = "web", Path = Paths.WebRoot, Name = "Web", CreatedBy = caller.UserId, CreatedAt = now };
        var data = new Item { SiteId = site.Id, Kind = ItemKind.Folder, Slug = "data", Path = Paths.DataRoot, Name = "Data", CreatedBy = caller.UserId, CreatedAt = now };
        await s.Items.AddAsync(web, ct);
        await s.Items.AddAsync(data, ct);
        await Channels.ChannelStore.EnsureWebAsync(s, site, now, ct);
        var groups = new List<Group>();
        foreach (var (role, label) in new[] { (Role.Author, "Authors"), (Role.Approver, "Approvers"), (Role.Developer, "Developers"), (Role.Admin, "Admins"), (Role.Auditor, "Auditors") })
        {
            var g = new Group { SiteId = site.Id, Name = $"{site.Name} {label}", Roles = [role], MemberIds = CreatorRoles.Contains(role) ? [caller.UserId] : [] };
            await s.Identity.AddGroupAsync(g, ct);
            groups.Add(g);
        }
        var summary = $"Created site {site.Key} with /web and /data and groups {string.Join(", ", groups.Select(g => g.Name))}. " +
                      $"You're in its Authors, Developers and Admins groups. Add someone to {site.Name} Approvers to publish, since nobody approves their own change.";
        await Audit.WriteAsync(s, ctx, caller, "manage_site", summary, site.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return (new WriteResult<SiteResult>(summary, opts.DryRun, new SiteResult(site, groups)), site);
    }

    public async Task<WriteResult<SiteResult>> UpdateAsync(CallerContext caller, SiteInput input, WriteOptions opts, CancellationToken ct = default)
    {
        var (result, publishRedirects) = await SaveAsync(caller, input, opts, ct);
        if (!publishRedirects) return result;
        // A published site gets the new list at once: a publish with no pages rewrites only the manifest and redirects.
        // It runs after the settings are committed and the store session is closed, since publishing opens its own.
        var job = await ctx.Publisher.PublishAsync(new PublishRequest(result.Data.Site.Id, [], false, caller.UserId), ct);
        var summary = result.Summary + (job.Status == PublishJobStatus.Succeeded
            ? " The redirects are live."
            : $" Saved, but putting the redirects live failed: {job.Error}. They go live with the next publish.");
        return result with { Summary = summary };
    }

    private async Task<(WriteResult<SiteResult> Result, bool PublishRedirects)> SaveAsync(CallerContext caller, SiteInput input, WriteOptions opts, CancellationToken ct)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, input.Key, Permission.ManageSites, ct);
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_site");
        if (input.Name is not null) site.Name = input.Name;
        if (input.Domains is not null) site.Domains = input.Domains;
        if (input.Locales is { Length: > 0 }) site.Locales = input.Locales;
        if (input.DefaultLocale is not null)
        {
            if (!site.Locales.Contains(input.DefaultLocale)) throw CmsException.Invalid("default_locale must be one of the site's locales.");
            site.DefaultLocale = input.DefaultLocale;
        }
        var before = SiteRedirects.Parse(Json.ParseObject(site.Settings)["redirects"]).Entries;
        if (input.Settings is not null) site.Settings = JsonMerge.Apply(Json.ParseObject(site.Settings), input.Settings).ToJsonString();
        CheckEdition(Json.ParseObject(site.Settings));
        var after = CheckRedirects(Json.ParseObject(site.Settings));
        var redirectsChanged = !before.SequenceEqual(after);
        await s.Sites.UpdateAsync(site, ct);
        var summary = $"Updated site {site.Key}.";
        if (redirectsChanged) summary += " " + await DescribeRedirectsAsync(s, site, before, after, ct);
        await Audit.WriteAsync(s, ctx, caller, "manage_site", summary, site.Id, ct: ct);
        var groups = await s.Identity.ListGroupsAsync(site.Id, ct);
        var live = await s.Publishing.GetLiveSnapshotAsync(site.Id, ct) is not null;
        if (opts.DryRun) return (new WriteResult<SiteResult>(summary, true, new SiteResult(site, groups)), false);
        await s.CommitAsync(ct);
        if (redirectsChanged && !live) summary += " They go live with the site's first publish.";
        return (new WriteResult<SiteResult>(summary, false, new SiteResult(site, groups)), redirectsChanged && live);
    }

    /// <summary>
    /// edition: switches a site between Lite (publishes on submit, AI review is advice) and Proof (workflow rules and approvals).
    /// Content, history and proof records stay as they are. Changes already in AI review or waiting for an Approver keep the path
    /// they started on; the summary counts them so an Admin can approve or withdraw them.
    /// </summary>
    public async Task<WriteResult<EditionResult>> SetEditionAsync(CallerContext caller, string key, string edition, WriteOptions opts, CancellationToken ct = default)
    {
        if (!Editions.TryParse(edition, out var to))
            throw CmsException.Invalid($"'{edition}' isn't an edition.", "Use lite or proof.");
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, key, Permission.ManageSites, ct);
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_site");
        var from = Editions.Of(site.Settings);
        var waiting = (await s.Versions.QueryAsync(new VersionQuery(site.Id, [VersionState.InReview, VersionState.PendingApproval], Take: 500), ct)).Count;
        var result = new EditionResult(site.Key, Editions.Name(to), Editions.Name(from), Editions.Describe(to), waiting);
        if (from == to)
            return new WriteResult<EditionResult>($"Site {site.Key} is already on the {Editions.Name(to)} edition.", opts.DryRun, result);

        var settings = Json.ParseObject(site.Settings);
        settings["edition"] = Editions.Name(to);
        site.Settings = settings.ToJsonString();
        await s.Sites.UpdateAsync(site, ct);
        var summary = $"Switched site {site.Key} from {Editions.Name(from)} to {Editions.Name(to)}. {Editions.Describe(to)}. No content, history or proof record changed.";
        if (waiting > 0)
            summary += $" {waiting} change{(waiting == 1 ? "" : "s")} already in review or waiting for an Approver keep{(waiting == 1 ? "s" : "")} the path {(waiting == 1 ? "it" : "they")} started on; approve or withdraw {(waiting == 1 ? "it" : "them")} in Reviews.";
        if (to == Edition.Proof && (await s.Identity.ListGroupsAsync(site.Id, ct)) is var groups
            && !groups.Any(g => g.Roles.Contains(Role.Approver) && g.MemberIds.Length > 0))
            summary += " Nobody is in a group with the Approver role yet, so pages that need a person will wait: add someone with manage_groups.";
        await Audit.WriteAsync(s, ctx, caller, "manage_site", summary, site.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<EditionResult>(opts.DryRun ? "Would switch: " + summary : summary, opts.DryRun, result);
    }

    /// <summary>Refuses an edition that isn't lite or proof, so a typo can't silently leave a site on the default.</summary>
    private static void CheckEdition(JsonObject settings)
    {
        if (settings["edition"] is { } e && !Editions.TryParse(e.ToString(), out _))
            throw CmsException.Invalid($"settings.edition '{e}' isn't an edition.", "Use lite or proof, or manage_site action=edition.");
    }

    /// <summary>Refuses a settings.redirects list with problems, naming each one.</summary>
    private static IReadOnlyList<SiteRedirects.Entry> CheckRedirects(JsonObject settings)
    {
        var (entries, problems) = SiteRedirects.Parse(settings["redirects"]);
        if (problems.Count > 0)
            throw CmsException.Invalid($"settings.redirects has {problems.Count} problem(s): {problems[0]}",
                "Fix the entries listed in details and send them again; an entry set to null removes it.", problems.Take(50).ToList());
        return entries;
    }

    private static async Task<string> DescribeRedirectsAsync(IStoreSession s, Site site, IReadOnlyList<SiteRedirects.Entry> before,
        IReadOnlyList<SiteRedirects.Entry> after, CancellationToken ct)
    {
        var old = before.ToDictionary(e => e.From, StringComparer.Ordinal);
        var added = after.Count(e => !old.ContainsKey(e.From));
        var changed = after.Count(e => old.TryGetValue(e.From, out var o) && o != e);
        var removed = before.Count - (after.Count - added);
        var text = $"Redirects: {after.Count} in the list ({added} added, {changed} changed, {removed} removed).";
        // Pages that exist at a listed address are served instead of the redirect.
        var pages = (await s.Routes.ListAsync(site.Id, RouteKind.Canonical, ct)).Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
        var shadowed = after.Where(e => pages.Contains(e.From)).Select(e => e.From).ToList();
        if (shadowed.Count > 0)
            text += $" {shadowed.Count} of them are addresses of pages, which win while they're live: {string.Join(", ", shadowed.Take(5))}{(shadowed.Count > 5 ? ", …" : "")}.";
        return text;
    }
}

public sealed record SectionInput(string Site, string ParentPath, string Slug, string Name);

/// <summary>create_section: creates a folder that authors can publish pages under (/web/...) or organise data in (/data/...).</summary>
public sealed class CreateSection(CmsContext ctx)
{
    public async Task<WriteResult<ItemSummary>> ExecuteAsync(CallerContext caller, SectionInput input, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, input.Site, Permission.CreateSections, ct);
        if (!Paths.IsValidSlug(input.Slug)) throw CmsException.Invalid($"Slug '{input.Slug}' is not valid.", $"Try '{Paths.Slugify(input.Slug)}'.");
        var parentPath = input.ParentPath is Paths.WebRoot or Paths.DataRoot || input.ParentPath.StartsWith(Paths.WebRoot + "/") || input.ParentPath.StartsWith(Paths.DataRoot + "/")
            ? input.ParentPath : Paths.UrlToTreePath(input.ParentPath);
        if (parentPath == $"{Paths.WebRoot}/{Paths.HomeSlug}") parentPath = Paths.WebRoot;
        var parent = await s.Items.GetByPathAsync(site.Id, parentPath, ct) ?? throw CmsException.NotFound("Parent", input.ParentPath);
        var path = $"{parent.Path}/{input.Slug}";
        if (await s.Items.GetByPathAsync(site.Id, path, ct) is not null) throw CmsException.Conflict($"{path} already exists.");
        var folder = new Item { SiteId = site.Id, Kind = ItemKind.Folder, ParentId = parent.Id, Slug = input.Slug, Path = path, Name = input.Name, CreatedBy = caller.UserId, CreatedAt = ctx.Clock.UtcNow };
        await s.Items.AddAsync(folder, ct);
        var summary = $"Created section {Paths.TreePathToUrl(path) ?? path}.";
        await Audit.WriteAsync(s, ctx, caller, "create_section", summary, site.Id, folder.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<ItemSummary>(summary, opts.DryRun, await Shape.ItemAsync(s, folder, ct, site));
    }
}

/// <summary>manage_users: invite, deactivate, list. Deactivation revokes the user's API keys immediately.</summary>
public sealed class ManageUsers(CmsContext ctx)
{
    public async Task<IReadOnlyList<User>> ListAsync(CallerContext caller, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        RequireAnyAdmin(caller, await s.Sites.ListAsync(ct));
        return await s.Identity.ListUsersAsync(ct);
    }

    public async Task<WriteResult<User>> InviteAsync(CallerContext caller, string email, string name, WriteOptions opts, CancellationToken ct = default)
    {
        User user;
        string summary;
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            RequireAnyAdmin(caller, await s.Sites.ListAsync(ct));
            if (!Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) throw CmsException.Invalid($"'{email}' is not an email address.");
            if (await s.Identity.GetUserByEmailAsync(email, ct) is { } existing)
                return new WriteResult<User>($"{email} already has an account.", opts.DryRun, existing);
            if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_users");
            user = new User { Email = email.Trim(), Name = name.Trim(), CreatedAt = ctx.Clock.UtcNow };
            await s.Identity.AddUserAsync(user, ct);
            summary = $"Invited {user.Email}: they'll get an email to set up a passkey or authenticator app. Add them to a group with manage_groups.";
            await Audit.WriteAsync(s, ctx, caller, "manage_users", $"Invited {user.Email}.", ct: ct);
            if (opts.DryRun) return new WriteResult<User>(summary, true, user);
            await s.CommitAsync(ct);
        }
        // Outside the transaction: the invite has its own.
        await ctx.Invites.SendInviteAsync(user.Id, caller.Email, ct);
        return new WriteResult<User>(summary, false, user);
    }

    public async Task<WriteResult<User>> SetActiveAsync(CallerContext caller, string email, bool active, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        RequireAnyAdmin(caller, await s.Sites.ListAsync(ct));
        var user = await s.Identity.GetUserByEmailAsync(email, ct) ?? throw CmsException.NotFound("User", email);
        if (user.Id == caller.UserId && !active) throw CmsException.Invalid("You can't deactivate yourself.");
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_users");
        user.Active = active;
        await s.Identity.UpdateUserAsync(user, ct);
        if (!active)
            foreach (var k in (await s.Identity.ListApiKeysAsync(user.Id, ct)).Where(k => k.RevokedAt is null))
            {
                k.RevokedAt = ctx.Clock.UtcNow;
                await s.Identity.UpdateApiKeyAsync(k, ct);
            }
        if (!active) await s.Auth.RevokeUserAsync(user.Id, ctx.Clock.UtcNow, ct);
        var summary = $"{(active ? "Reactivated" : "Deactivated")} {user.Email}{(active ? "" : "; their sign-ins and keys are revoked")}.";
        await Audit.WriteAsync(s, ctx, caller, "manage_users", summary, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<User>(summary, opts.DryRun, user);
    }

    /// <summary>reset_2fa: for someone who lost their passkey and authenticator. Needs a reason; the user is emailed.</summary>
    public async Task<WriteResult<string>> ResetSignInAsync(CallerContext caller, string email, string reason, WriteOptions opts, CancellationToken ct = default)
    {
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            RequireAnyAdmin(caller, await s.Sites.ListAsync(ct));
            _ = await s.Identity.GetUserByEmailAsync(email, ct) ?? throw CmsException.NotFound("User", email);
        }
        if (string.IsNullOrWhiteSpace(reason)) throw CmsException.Invalid("A sign-in reset needs a reason.");
        var summary = $"Reset sign-in for {email}: passkeys, authenticator and recovery codes removed, sessions ended, new invite emailed.";
        if (opts.DryRun) return new WriteResult<string>("Would reset sign-in for " + email + ".", true, email);
        ctx.RequireStepUp(caller, "reset_2fa");
        await ctx.Invites.ResetAsync(caller, email, reason, ct);
        return new WriteResult<string>(summary, false, email);
    }

    internal static void RequireAnyAdmin(CallerContext caller, IEnumerable<Site> sites)
    {
        if (caller.HasGlobal(Permission.ManageIdentity)) return;
        if (sites.Any(st => caller.Has(st.Id, Permission.ManageIdentity))) return;
        throw CmsException.Forbidden("Managing users needs the Admin role.");
    }
}

/// <summary>manage_groups: site-specific groups grant roles. Site admins manage their site's groups; global groups need a global admin.</summary>
public sealed class ManageGroups(CmsContext ctx)
{
    public async Task<IReadOnlyList<Group>> ListAsync(CallerContext caller, string? site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        if (site is null) { caller.RequireGlobal(Permission.ManageIdentity); return await s.Identity.ListGroupsAsync(null, ct); }
        var st = await Load.SiteAsync(s, caller, site, Permission.ManageIdentity, ct);
        return await s.Identity.ListGroupsAsync(st.Id, ct);
    }

    public async Task<WriteResult<Group>> CreateAsync(CallerContext caller, string? site, string name, IReadOnlyList<string> roles, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        string? siteId = null;
        if (site is null) caller.RequireGlobal(Permission.ManageIdentity);
        else siteId = (await Load.SiteAsync(s, caller, site, Permission.ManageIdentity, ct)).Id;
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_groups");
        var g = new Group { SiteId = siteId, Name = name, Roles = ParseRoles(roles) };
        if (g.Roles.Contains(Role.Admin) && siteId is null && !caller.HasGlobal(Permission.ManageIdentity)) throw CmsException.Forbidden("Only a global admin can create global admin groups.");
        await s.Identity.AddGroupAsync(g, ct);
        var summary = $"Created group {name} with roles {string.Join(", ", g.Roles)}.";
        await Audit.WriteAsync(s, ctx, caller, "manage_groups", summary, siteId, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<Group>(summary, opts.DryRun, g);
    }

    public async Task<WriteResult<Group>> UpdateAsync(CallerContext caller, string groupId, IReadOnlyList<string>? addMembers, IReadOnlyList<string>? removeMembers,
        IReadOnlyList<string>? roles, WriteOptions opts, CancellationToken ct = default, DateTimeOffset? until = null)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var g = await s.Identity.GetGroupAsync(groupId, ct) ?? throw CmsException.NotFound("Group", groupId);
        if (until is { } ends && ends <= ctx.Clock.UtcNow) throw CmsException.Invalid("until is in the past.", "Give the date their access should end, e.g. 2027-03-31.");
        if (until is not null && (addMembers ?? []).Count == 0) throw CmsException.Invalid("until applies to the people in add_members.", "Pass add_members with it.");
        if (g.SiteId is null) caller.RequireGlobal(Permission.ManageIdentity); else caller.Require(g.SiteId, Permission.ManageIdentity);
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_groups");
        var members = g.MemberIds.ToHashSet();
        foreach (var email in addMembers ?? [])
        {
            var id = (await s.Identity.GetUserByEmailAsync(email, ct) ?? throw CmsException.NotFound("User", email, "Invite them first with manage_users.")).Id;
            members.Add(id);
            if (until is { } end) g.MemberUntil[id] = end.ToUniversalTime(); else g.MemberUntil.Remove(id);
        }
        foreach (var email in removeMembers ?? [])
            if (await s.Identity.GetUserByEmailAsync(email, ct) is { } u) { members.Remove(u.Id); g.MemberUntil.Remove(u.Id); }
        g.MemberIds = members.Order().ToArray();
        foreach (var gone in g.MemberUntil.Keys.Where(k => !members.Contains(k)).ToList()) g.MemberUntil.Remove(gone);
        if (roles is not null) g.Roles = ParseRoles(roles);
        await s.Identity.UpdateGroupAsync(g, ct);
        var summary = $"Updated group {g.Name}: {g.MemberIds.Length} member(s), roles {string.Join(", ", g.Roles)}" +
                      (until is { } u2 ? $"; access for {string.Join(", ", addMembers!)} ends {u2.ToUniversalTime():yyyy-MM-dd HH:mm} UTC." : ".");
        await Audit.WriteAsync(s, ctx, caller, "manage_groups", summary, g.SiteId, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<Group>(summary, opts.DryRun, g);
    }

    private static Role[] ParseRoles(IEnumerable<string> roles) =>
        roles.Select(r => Enum.TryParse<Role>(r, true, out var role) ? role : throw CmsException.Invalid($"Unknown role '{r}'.", "Roles: visitor, author, approver, developer, admin, auditor."))
             .Distinct().ToArray();
}

public sealed record IssuedKey(string KeyId, string Token, string Note);

/// <summary>manage_api_keys: personal keys for MCP clients and service keys for CI/Worker. The token is shown once.</summary>
public sealed class ManageApiKeys(CmsContext ctx)
{
    /// <param name="kind">"service" (CI, Worker, delivery: one site, at most 90 days, can't publish) or "personal" (only where the host allows personal keys).</param>
    public async Task<WriteResult<IssuedKey>> IssueAsync(CallerContext caller, string email, string name, string? site, int days, WriteOptions opts,
        string kind = "service", CancellationToken ct = default)
    {
        var service = kind switch
        {
            "service" => true,
            "personal" => false,
            _ => throw CmsException.Invalid($"Unknown key kind '{kind}'.", "Use 'service' or 'personal'."),
        };
        if (!service && !ctx.Options.AllowPersonalApiKeys)
            throw CmsException.Invalid("Personal API keys are turned off.", "People connect MCP clients with OAuth sign-in; issue a service key for CI or the Worker.");
        if (service && site is null) throw CmsException.Invalid("A service key must be limited to one site.", "Pass site.");
        if (service && days > ctx.Options.ServiceKeyMaxDays)
            throw CmsException.Invalid($"Service keys last at most {ctx.Options.ServiceKeyMaxDays} days.", "Rotate the key before it expires.");
        await using var s = await ctx.Store.OpenAsync(ct);
        var user = await s.Identity.GetUserByEmailAsync(email, ct) ?? throw CmsException.NotFound("User", email);
        string? siteId = null;
        if (site is not null) siteId = (await Load.SiteAsync(s, site, ct)).Id;
        var selfService = user.Id == caller.UserId && !service;
        if (!selfService)
        {
            if (siteId is null) caller.RequireGlobal(Permission.ManageIdentity); else caller.Require(siteId, Permission.ManageIdentity);
        }
        if (caller.IsServiceKey) throw CmsException.Forbidden("A service key can't issue keys.");
        if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_api_keys");
        if (!user.Active) throw CmsException.Conflict($"{email} is deactivated.");
        var (token, prefix, hash) = ApiKeyTokens.Generate();
        var key = new ApiKey
        {
            UserId = user.Id, Name = name, Prefix = prefix, SecretHash = hash, SiteId = siteId, CreatedAt = ctx.Clock.UtcNow,
            Kind = service ? ApiKeyKind.Service : ApiKeyKind.Personal,
            ExpiresAt = ctx.Clock.UtcNow.AddDays(Math.Clamp(days, 1, service ? ctx.Options.ServiceKeyMaxDays : 365)),
        };
        await s.Identity.AddApiKeyAsync(key, ct);
        var summary = $"Issued {kind} key '{name}' for {email}{(siteId is null ? "" : $" (site {site} only)")}, expires {key.ExpiresAt:yyyy-MM-dd}.";
        await Audit.WriteAsync(s, ctx, caller, "manage_api_keys", summary, siteId, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<IssuedKey>(summary, opts.DryRun, new IssuedKey(key.Id, opts.DryRun ? "(dry run: no key issued)" : token,
            "Store this token now; it can't be shown again. Use it as 'Authorization: Bearer <token>'."));
    }

    public async Task<IReadOnlyList<object>> ListAsync(CallerContext caller, string? email, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        string? userId = caller.UserId;
        if (email is not null)
        {
            var user = await s.Identity.GetUserByEmailAsync(email, ct) ?? throw CmsException.NotFound("User", email);
            if (user.Id != caller.UserId) ManageUsers.RequireAnyAdmin(caller, await s.Sites.ListAsync(ct));
            userId = user.Id;
        }
        return (await s.Identity.ListApiKeysAsync(userId, ct))
            .Select(k => (object)new { k.Id, k.Name, kind = k.Kind == ApiKeyKind.Service ? "service" : "personal", prefix = k.Prefix, k.SiteId, k.CreatedAt, k.ExpiresAt, k.RevokedAt, k.LastUsedAt }).ToList();
    }

    public async Task<WriteResult<string>> RevokeAsync(CallerContext caller, string keyId, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var key = (await s.Identity.ListApiKeysAsync(null, ct)).FirstOrDefault(k => k.Id == keyId) ?? throw CmsException.NotFound("API key", keyId);
        if (key.UserId != caller.UserId) ManageUsers.RequireAnyAdmin(caller, await s.Sites.ListAsync(ct));
        key.RevokedAt = ctx.Clock.UtcNow;
        await s.Identity.UpdateApiKeyAsync(key, ct);
        await Audit.WriteAsync(s, ctx, caller, "manage_api_keys", $"Revoked key {key.Name}.", key.SiteId, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<string>($"Revoked key '{key.Name}'.", opts.DryRun, key.Id);
    }
}

/// <summary>audit_log: searches all activity by user, agent, site or item. Admins see all; others see their own sites.</summary>
public sealed class AuditLog(CmsContext ctx)
{
    public async Task<IReadOnlyList<AuditEntry>> ExecuteAsync(CallerContext caller, string? site, string? userEmail, string? item, string? agent, int take, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        string? siteId = null;
        if (site is not null) siteId = (await Load.SiteAsync(s, caller, site, Permission.ViewAudit, ct)).Id;
        else caller.RequireGlobal(Permission.ManageIdentity);
        string? userId = null;
        if (userEmail is not null) userId = (await s.Identity.GetUserByEmailAsync(userEmail, ct))?.Id ?? throw CmsException.NotFound("User", userEmail);
        var isAdmin = siteId is null || caller.Has(siteId, Permission.ManageIdentity) || caller.Has(siteId, Permission.Approve) || caller.Has(siteId, Permission.ManageSchemas)
                      || caller.Has(siteId, Permission.ReadProof); // Auditors see every entry on their site
        if (!isAdmin) userId = caller.UserId; // authors see only their own actions
        var rows = await s.Audit.QueryAsync(new AuditQuery(userId, siteId, item, agent, Math.Clamp(take, 1, 500)), ct);
        var names = new Dictionary<string, string>();
        foreach (var r in rows)
        {
            if (!names.TryGetValue(r.UserId, out var n))
                names[r.UserId] = n = r.UserId switch
                {
                    ReviewActors.AiAgentUserId => ReviewActors.AiAgentName,
                    "system" or "scheduler" => "ProofCMS",
                    _ => (await s.Identity.GetUserAsync(r.UserId, ct))?.Name is { Length: > 0 } name ? name : r.UserId,
                };
            r.UserName = n;
        }
        return rows;
    }
}
