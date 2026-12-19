using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Studio's Admin area: people and roles, and AI agents.</summary>
public class SiteAdminViewTests
{
    [Fact]
    public async Task People_lists_each_role_with_its_group_end_date_and_how_they_sign_in()
    {
        var cms = await CreateAsync();
        await new ManageUsers(cms.Ctx).InviteAsync(cms.Admin, "dana@audit.example", "Dana Koh", WriteOptions.Default);
        var auditors = (await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "demo")).Single(g => g.Roles.SequenceEqual([Role.Auditor]));
        var until = cms.Clock.UtcNow.AddDays(90);
        await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, auditors.Id, ["dana@audit.example"], null, null, WriteOptions.Default, until: until);

        var view = await new SitePeople(cms.Ctx).ExecuteAsync(cms.Admin, "demo");

        var dana = view.People.Single(p => p.Email == "dana@audit.example");
        var role = Assert.Single(dana.Roles);
        Assert.Equal(("auditor", auditors.Id, until), (role.Role, role.GroupId, role.Until));
        Assert.Equal("Not set up yet", dana.SignIn);
        Assert.False(dana.InviteAccepted);
        Assert.Contains(view.RoleGroups, g => g.Role == "auditor" && g.GroupId == auditors.Id);
        Assert.Contains(view.RoleGroups, g => g.Role == "approver");
        Assert.Contains(view.People, p => p.Roles.Any(r => r.Role == "approver"));
    }

    [Fact]
    public async Task People_is_for_site_admins()
    {
        var cms = await CreateAsync();
        await Assert.ThrowsAsync<CmsException>(() => new SitePeople(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
    }

    [Fact]
    public async Task Ai_agents_counts_this_months_changes_by_client_and_names_what_they_may_do()
    {
        var cms = await CreateAsync();
        await cms.NewAuthorAsync("writer@demo.local");
        CallerContext viaClaude;
        await using (var s = await cms.Store.OpenAsync())
        {
            var user = (await s.Identity.GetUserByEmailAsync("writer@demo.local"))!;
            viaClaude = CallerFactory.System(user, await s.Identity.ListGroupsForUserAsync(user.Id), "claude-code");
        }
        await new UpdateDraft(cms.Ctx).ExecuteAsync(viaClaude, new UpdateDraftInput("/", Description: "Edited by an AI client.", Site: "demo"), WriteOptions.Default);
        await new UpdateDraft(cms.Ctx).ExecuteAsync(viaClaude, new UpdateDraftInput("/", Description: "Edited again.", Site: "demo"), WriteOptions.Default);

        var view = await new AiAgents(cms.Ctx).ExecuteAsync(cms.Admin, "demo");

        var claude = view.Agents.Single(a => a.Name == "claude-code");
        Assert.Equal((2, 1), (claude.Changes, claude.People));
        Assert.Contains("can't approve on its own", claude.MayDo);
        Assert.Contains(view.Agents, a => a.Kind == "review");
        Assert.Contains(view.Agents, a => a.Kind == "publisher");
        Assert.DoesNotContain(view.Agents, a => a.Name is "test" or "bootstrap" or "Studio");
    }
}
