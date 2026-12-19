using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services.Proof;
using ProofCMS.Services.Review;

namespace ProofCMS.Services.Admin;

// ------------------------------------------------------------------------------------------------------------------
// What a site Admin sees in Studio's Admin area: the people and their roles, the AI agents that wrote content and what they
// may do, and the review model. Read-only views; changes go through manage_groups, manage_users and set_review_policy.
// ------------------------------------------------------------------------------------------------------------------

/// <summary>A role on the site, and the group that grants it (so Studio can add or remove someone).</summary>
public sealed record PersonRole(string Role, string? GroupId, string? GroupName, bool Global, DateTimeOffset? Until);

public sealed record SitePerson(string UserId, string Name, string Email, bool Active, IReadOnlyList<PersonRole> Roles, string SignIn, bool InviteAccepted);

/// <summary>The site's role groups (one per role where the site has it), for "Give this role" in Studio.</summary>
public sealed record RoleGroup(string Role, string GroupId, string GroupName);

public sealed record SitePeopleView(string Site, IReadOnlyList<SitePerson> People, IReadOnlyList<RoleGroup> RoleGroups);

/// <summary>site_people (site Admin): everyone with a role on the site, how they sign in, and which group gives each role.</summary>
public sealed class SitePeople(CmsContext ctx)
{
    public async Task<SitePeopleView> ExecuteAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ManageIdentity, ct);
        var groups = (await s.Identity.ListGroupsAsync(st.Id, ct)).Concat(await s.Identity.ListGroupsAsync(null, ct)).DistinctBy(g => g.Id).ToList();
        var now = ctx.Clock.UtcNow;
        var roles = new Dictionary<string, List<PersonRole>>();
        foreach (var g in groups)
            foreach (var id in g.MemberIds)
            {
                DateTimeOffset? until = g.MemberUntil.TryGetValue(id, out var u) ? u : null;
                if (until is { } end && end <= now) continue; // access through this group has ended
                if (!roles.TryGetValue(id, out var list)) roles[id] = list = [];
                foreach (var r in g.Roles.Where(r => r != Role.Visitor))
                    list.Add(new PersonRole(Shape.Enum(r), g.Id, g.Name, g.SiteId is null, until));
            }
        var people = new List<SitePerson>();
        foreach (var (id, list) in roles)
        {
            var user = await s.Identity.GetUserAsync(id, ct);
            if (user is null || list.Count == 0) continue;
            var passkeys = (await s.Auth.ListPasskeysAsync(id, ct)).Count;
            var totp = await s.Auth.GetTotpAsync(id, ct);
            var signIn = passkeys > 0 ? passkeys == 1 ? "Passkey" : $"{passkeys} passkeys" : totp is not null ? "Authenticator app" : "Not set up yet";
            people.Add(new SitePerson(id, user.Name.Length > 0 ? user.Name : user.Email, user.Email, user.Active,
                list.OrderBy(r => Array.IndexOf(RoleOrder, r.Role)).ToList(), signIn, user.EmailVerifiedAt is not null || passkeys > 0 || totp is not null));
        }
        // One group per role on this site: the one with that role alone, else the first that grants it.
        var roleGroups = new List<RoleGroup>();
        foreach (var r in RoleOrder)
        {
            var siteGroups = groups.Where(g => g.SiteId == st.Id && g.Roles.Any(x => Shape.Enum(x) == r)).ToList();
            var g = siteGroups.FirstOrDefault(x => x.Roles.Length == 1) ?? siteGroups.FirstOrDefault();
            if (g is not null) roleGroups.Add(new RoleGroup(r, g.Id, g.Name));
        }
        return new SitePeopleView(st.Key, people.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(), roleGroups);
    }

    private static readonly string[] RoleOrder = ["admin", "approver", "author", "developer", "auditor"];
}

public sealed record AgentRow(string Name, string Kind, string MayDo, int Changes, int People, DateTimeOffset? LastSeen);

public sealed record AiAgentsView(string Site, DateTimeOffset From, IReadOnlyList<AgentRow> Agents, string Note);

/// <summary>
/// ai_agents (site Admin): the AI clients that changed content on the site this month (from the audit log), who used them, and what they
/// may do; plus ProofCMS's own review agent and publisher. AI clients act as the person signed in, so they get that person's role.
/// </summary>
public sealed class AiAgents(CmsContext ctx)
{
    private static readonly HashSet<string> Changes =
        ["update_draft", "edit_blocks", "create_page", "create_item", "set_seo", "set_brief", "move_page", "submit_for_approval", "upload_media", "propose_content", "propose_page"];

    public async Task<AiAgentsView> ExecuteAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ManageIdentity, ct);
        var now = ctx.Clock.UtcNow;
        var from = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var rows = (await s.Audit.QueryAsync(new AuditQuery(null, st.Id, null, null, 5000), ct)).Where(a => a.At >= from).ToList();
        var agents = rows.Where(a => ProofTrust.IsAiClient(a.Agent) && a.UserId != ReviewActors.AiAgentUserId && a.Agent != "proof" && Changes.Contains(a.Action))
            .GroupBy(a => a.Agent!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AgentRow(g.Key, "client",
                "Drafts and runs checks as the person signed in, with that person's role. It can't approve on its own: approving needs that person to confirm with their passkey or authenticator app.",
                g.Count(), g.Select(a => a.UserId).Distinct().Count(), g.Max(a => a.At)))
            .OrderByDescending(a => a.Changes).ToList();
        var reviews = rows.Count(a => a.UserId == ReviewActors.AiAgentUserId);
        var published = (await s.Proofs.ListAsync(new ProofQuery(st.Id, Kind: ProofRecorder.Published, From: from, Take: 200), ct)).Count;
        agents.Add(new AgentRow(ReviewActors.AiAgentName, "review",
            "Reviews drafts against the brief, brand and policy, and publishes only where a workflow rule allows it. Takes no prompts from authors.",
            reviews, 0, rows.Where(a => a.UserId == ReviewActors.AiAgentUserId).Select(a => (DateTimeOffset?)a.At).Max()));
        agents.Add(new AgentRow("ProofCMS publisher", "publisher", "Publishes what a person approved or a rule allowed. Not an agent and takes no prompts.",
            published, 0, null));
        return new AiAgentsView(st.Key, from, agents,
            "Any MCP client can connect with OAuth. It signs in as a person, starts with that person's role, and every change it makes is in the audit log under its name.");
    }
}
