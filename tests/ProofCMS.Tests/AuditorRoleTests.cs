using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.MCP;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Proof;
using ProofCMS.Services.Review;
using ProofCMS.Services.Shared;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>The Auditor role: read-only proof records and audit log on one site, optionally until a set date.</summary>
public class AuditorRoleTests
{
    private static async Task<(TestCms Cms, Group Auditors)> WithAuditorAsync(DateTimeOffset? until = null)
    {
        var cms = await CreateAsync();
        await new ManageUsers(cms.Ctx).InviteAsync(cms.Admin, "dana@audit.example", "Dana Koh", WriteOptions.Default);
        var auditors = (await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "demo")).Single(g => g.Roles.Contains(Role.Auditor));
        var updated = await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, auditors.Id, ["dana@audit.example"], null, null, WriteOptions.Default, until: until);
        return (cms, updated.Data);
    }

    private static async Task<CallerContext> AuditorAtAsync(TestCms cms, DateTimeOffset now)
    {
        await using var s = await cms.Store.OpenAsync();
        var user = await s.Identity.GetUserByEmailAsync("dana@audit.example") ?? throw new InvalidOperationException();
        return CallerFactory.Build(user, await s.Identity.ListGroupsForUserAsync(user.Id), "Studio", authMethod: "passkey", now: now);
    }

    [Fact]
    public async Task Every_site_has_an_Auditors_group()
    {
        var cms = await CreateAsync();
        var auditors = (await new ManageGroups(cms.Ctx).ListAsync(cms.Admin, "demo")).Single(g => g.Roles.Contains(Role.Auditor));
        Assert.Equal("ProofCMS Demo Auditors", auditors.Name);
        Assert.Empty(auditors.MemberIds);
    }

    [Fact]
    public async Task An_auditor_reads_and_verifies_proofs_and_the_whole_audit_log_but_nothing_else()
    {
        var (cms, _) = await WithAuditorAsync();
        var dana = await AuditorAtAsync(cms, cms.Clock.UtcNow);

        var proofs = await new ListProofs(cms.Ctx).ExecuteAsync(dana, "demo");
        Assert.NotEmpty(proofs.Records);
        Assert.True((await new VerifyProof(cms.Ctx).ExecuteAsync(dana, "demo")).Ok);
        Assert.NotNull(await new GetProof(cms.Ctx).ExecuteAsync(dana, "demo", proofs.Records[0].Record));

        var audit = await new AuditLog(cms.Ctx).ExecuteAsync(dana, "demo", null, null, null, 100);
        Assert.Contains(audit, a => a.UserId != dana.UserId);

        Assert.Equal(ErrorCode.Forbidden, (await Assert.ThrowsAsync<CmsException>(() => new GetItem(cms.Ctx).ExecuteAsync(dana, "/", "demo"))).Code);
        Assert.Equal(ErrorCode.Forbidden, (await Assert.ThrowsAsync<CmsException>(() => new ApprovalQueue(cms.Ctx).ExecuteAsync(dana, "demo"))).Code);
    }

    [Fact]
    public async Task Access_through_the_group_ends_on_its_date()
    {
        var ends = new DateTimeOffset(2027, 3, 31, 16, 0, 0, TimeSpan.Zero);
        var (cms, auditors) = await WithAuditorAsync(ends);
        Assert.Equal(ends, Assert.Single(auditors.MemberUntil).Value);

        var before = await AuditorAtAsync(cms, ends.AddDays(-1));
        Assert.Contains(Role.Auditor, before.RolesFor((await ListSites(cms)).Single()));
        var site = Assert.Single((await new WhoAmI(cms.Ctx).ExecuteAsync(before)).Sites);
        Assert.Equal(["auditor"], site.Roles);
        Assert.Equal(ends, site.Until);

        var after = await AuditorAtAsync(cms, ends);
        Assert.Empty((await new WhoAmI(cms.Ctx).ExecuteAsync(after)).Sites);
        Assert.Equal(ErrorCode.Forbidden, (await Assert.ThrowsAsync<CmsException>(() => new ListProofs(cms.Ctx).ExecuteAsync(after, "demo"))).Code);

        // Adding them again without a date makes it open-ended; a date in the past is refused.
        var open = await new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, auditors.Id, ["dana@audit.example"], null, null, WriteOptions.Default);
        Assert.Empty(open.Data.MemberUntil);
        await Assert.ThrowsAsync<CmsException>(() =>
            new ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, auditors.Id, ["dana@audit.example"], null, null, WriteOptions.Default, until: cms.Clock.UtcNow.AddDays(-1)));
    }

    [Fact]
    public void The_auditor_endpoint_lists_proof_and_audit_tools_only()
    {
        var tools = ToolCatalog.ToolsFor(McpEndpoint.Auditor, new HashSet<Role> { Role.Auditor });
        Assert.Contains("get_proof", tools);
        Assert.Contains("verify_proof", tools);
        Assert.Contains("audit_log", tools);
        Assert.Contains("whoami", tools);
        Assert.DoesNotContain("get_item", tools);
        Assert.DoesNotContain("approve", tools);
        Assert.True(tools.Count <= 8, string.Join(", ", tools));
    }

    private static async Task<IReadOnlyList<string>> ListSites(TestCms cms)
    {
        await using var s = await cms.Store.OpenAsync();
        return (await s.Sites.ListAsync()).Select(x => x.Id).ToList();
    }
}
