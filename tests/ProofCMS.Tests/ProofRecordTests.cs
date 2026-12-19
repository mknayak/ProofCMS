using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Proof;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Proof report, step 2: every version that goes live gets a frozen, chained, signed record.</summary>
public class ProofRecordTests
{
    private static readonly JsonObject Brief = J("""
        { "audience": "Developers evaluating ProofCMS", "purpose": "Understand what ProofCMS is and try it",
          "key_points": ["Content by conversation", "Open source"], "call_to_action": "Start the tutorial" }
        """);

    private static async Task<(TestCms Cms, CallerContext Author, string VersionId)> SubmittedAsync(bool aiReview = false)
    {
        var cms = await CreateAsync();
        cms.Ctx.ReviewModel = new FakeReviewModel();
        await new SetReviewPolicy(cms.Ctx).ExecuteAsync(cms.Admin, new SetReviewPolicyInput("demo",
            J($$"""{ "enabled": {{(aiReview ? "true" : "false")}}, "spot_check_rate": 0 }""")), WriteOptions.Default);
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var draft = await new UpdateDraft(cms.Ctx).ExecuteAsync(author, new UpdateDraftInput("/", Description: "ProofCMS: content by conversation, open source.", Site: "demo"), WriteOptions.Default);
        await new SetBrief(cms.Ctx).ExecuteAsync(author, new SetBriefInput("/", Brief, "demo"), WriteOptions.Default);
        cms.Clock.Advance(TimeSpan.FromMinutes(1));
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput("/", Site: "demo"), WriteOptions.Default);
        return (cms, author, draft.Data.Id);
    }

    private static async Task<CallerContext> ApproverWithPasskeyAsync(TestCms cms)
    {
        await using var s = await cms.Store.OpenAsync();
        var user = await s.Identity.GetUserByEmailAsync("approver@demo.local") ?? throw new InvalidOperationException();
        return CallerFactory.Build(user, await s.Identity.ListGroupsForUserAsync(user.Id), "Studio", authMethod: "passkey",
            stepUpAt: cms.Clock.UtcNow, stepUpMethod: "passkey");
    }

    [Fact]
    public async Task An_approved_page_goes_live_with_a_signed_record_of_who_approved_it_and_how()
    {
        var (cms, _, versionId) = await SubmittedAsync();
        await new Approve(cms.Ctx).ExecuteAsync(await ApproverWithPasskeyAsync(cms), new ApproveInput(versionId, "Clear and accurate.", PublishNow: true), WriteOptions.Default);

        var proof = await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", "/");

        Assert.True(proof.Integrity.Verified, proof.Integrity.Problem);
        Assert.Equal("published", proof.Summary.Kind);
        Assert.Equal("people", proof.Summary.Approval);
        Assert.Equal("Approved by 1 of 1 person, with passkey", proof.Record["summary"]!.GetValue<string>());
        Assert.Equal(ProofFormat.Name, proof.Record["format"]!.GetValue<string>());
        var live = proof.Record["what_went_live"]!;
        Assert.Equal(versionId, live["version_id"]!.GetValue<string>());
        Assert.NotNull(live["publish_job"]!["snapshot_id"]);
        Assert.NotNull(live["replaced"]); // the demo's first version went live at bootstrap
        Assert.Equal("Understand what ProofCMS is and try it", proof.Record["what_was_asked"]!["purpose"]!.GetValue<string>());
        Assert.Contains("writer", proof.Record["who_wrote_it"]!["writers"]![0]!["name"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        var approval = proof.Record["decision"]!["approvals"]![0]!;
        Assert.Equal(("passkey", "Clear and accurate."), (approval["confirmed_with"]!.GetValue<string>(), approval["comment"]!.GetValue<string>()));
        // The record is exactly what was signed.
        Assert.Equal(proof.Integrity.Hash, ProofFormat.Hash(proof.Body));
        Assert.Contains("\"chain\":{\"seq\":", proof.Body);
    }

    [Fact]
    public async Task A_page_the_AI_published_on_its_own_names_the_rule_the_scores_and_the_claims_sources()
    {
        var (cms, author, versionId) = await SubmittedAsync(aiReview: true);
        var run = Assert.Single(await new AgentReviewer(cms.Ctx).RunPendingAsync());
        Assert.True(run.Published);

        var proof = await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", versionId);

        Assert.Equal("auto", proof.Summary.Approval);
        Assert.StartsWith("Published on its own", proof.Record["summary"]!.GetValue<string>());
        Assert.Equal(4, proof.Record["review"]!["dimensions"]!.AsArray().Count);
        Assert.NotNull(proof.Record["claims"]!.AsArray());
        Assert.Empty(proof.Record["decision"]!["approvals"]!.AsArray());

        // A spot check is added to the chain as its own record, pointing at the one it is about.
        await new RecordSpotCheck(cms.Ctx).ExecuteAsync(cms.Approver, new SpotCheckInput(run.RunId, "agree"), WriteOptions.Default);
        var again = await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", versionId);
        var later = Assert.Single(again.Later);
        Assert.Equal(("spot_check", proof.Summary.Record), (later.Kind, later.About));
        Assert.Equal(proof.Body, again.Body); // the record itself never changes
        Assert.True((await new VerifyProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Ok);
    }

    [Fact]
    public async Task The_chain_links_every_record_and_verifies_with_the_published_key()
    {
        var (cms, _, versionId) = await SubmittedAsync();
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(versionId, PublishNow: true), WriteOptions.Default);
        await new Unpublish(cms.Ctx).ExecuteAsync(cms.Approver, new UnpublishInput("/", "Taking it down for a moment.", "demo"), WriteOptions.Default);

        var list = await new ListProofs(cms.Ctx).ExecuteAsync(cms.Approver, "demo");
        Assert.Equal("unpublished", list.Records[0].Kind);
        Assert.Equal(Enumerable.Range(1, list.Records.Count).Select(i => (long)i).Reverse(), list.Records.Select(r => r.Seq));

        var verified = await new VerifyProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo");
        Assert.True(verified.Ok, verified.Summary);
        Assert.Equal(list.Records.Count, verified.Checked);

        // Anyone can check a record with the published public key alone.
        var key = Assert.Single(await new ProofPublicKeys(cms.Ctx).ExecuteAsync());
        var record = await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", list.Records[1].Record);
        using var ec = System.Security.Cryptography.ECDsa.Create();
        ec.ImportFromPem(key.Pem);
        Assert.True(ec.VerifyData(System.Text.Encoding.UTF8.GetBytes(record.Body), Convert.FromBase64String(record.Integrity.Signature),
            System.Security.Cryptography.HashAlgorithmName.SHA256));
        Assert.Equal(key.KeyId, record.Record["signing"]!["key_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Changing_one_stored_record_makes_verification_fail_and_name_it()
    {
        var (cms, _, versionId) = await SubmittedAsync();
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(versionId, PublishNow: true), WriteOptions.Default);
        var target = (await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", "/")).Summary;

        // What a direct database edit would do (the real table refuses it; the chain catches it anyway).
        var stored = cms.Store.State.Proofs[target.Id];
        stored.Body = stored.Body.Replace("\"people\"", "\"auto\"");

        var verified = await new VerifyProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo");
        Assert.False(verified.Ok);
        Assert.Equal(target.Record, verified.Problems[0].Record);
        Assert.Contains("changed after it was signed", verified.Problems[0].Problem);
        Assert.False((await new GetProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo", target.Record)).Integrity.Verified);
    }

    [Fact]
    public async Task Removing_a_record_shows_as_a_gap()
    {
        var (cms, _, versionId) = await SubmittedAsync();
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(versionId, PublishNow: true), WriteOptions.Default);
        var first = (await new ListProofs(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Records.Single(r => r.Seq == 1);
        cms.Store.State.Proofs.Remove(first.Id);

        var verified = await new VerifyProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo");
        Assert.False(verified.Ok);
        Assert.Contains("missing", verified.Problems[0].Problem);
    }

    [Fact]
    public async Task Pages_that_went_live_without_a_record_get_one_marked_rebuilt()
    {
        var cms = await CreateAsync();
        var before = (await new ListProofs(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Records.Count;
        Assert.True(before > 0); // the demo site's own pages were published with records at bootstrap
        foreach (var id in cms.Store.State.Proofs.Keys.ToList()) cms.Store.State.Proofs.Remove(id);

        var result = await new ProofBackfill(cms.Ctx).RunAsync();

        var rebuilt = Assert.Single(result, r => r.Site == "demo");
        Assert.Equal(before, rebuilt.Rebuilt);
        var proofs = (await new ListProofs(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Records;
        Assert.All(proofs, p => Assert.True(p.Rebuilt));
        Assert.All(proofs, p => Assert.EndsWith("(rebuilt after the fact from stored history)", p.Summary));
        Assert.True((await new VerifyProof(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Ok);
        Assert.Equal(0, (await new ProofBackfill(cms.Ctx).RunAsync()).Single(r => r.Site == "demo").Rebuilt);
    }

    [Theory]
    [InlineData("Key fact: Pro costs S$19", true, "Price list", "key_fact")]
    [InlineData("Claim: open source", true, "Product facts", "source")]
    [InlineData("Claim: SOLID has five principles", true, "General knowledge", "general_knowledge")]
    [InlineData("Claim: up to 40% faster", false, null, "not_traced")]
    public void Each_claim_says_what_backed_it(string name, bool passed, string? source, string backedBy)
    {
        var check = new JsonObject { ["name"] = name, ["passed"] = passed, ["source"] = source, ["quote"] = "words", ["evidence"] = "why" };
        var claim = ProofClaims.From(check, name);
        Assert.Equal(backedBy, claim["backed_by"]!.GetValue<string>());
        Assert.Equal(name[(name.IndexOf(':') + 1)..].Trim(), claim["claim"]!.GetValue<string>());
    }

    [Fact]
    public async Task Authors_read_proof_records_and_developers_cannot()
    {
        var (cms, author, _) = await SubmittedAsync();
        Assert.NotEmpty((await new ListProofs(cms.Ctx).ExecuteAsync(author, "demo")).Records);

        await new ProofCMS.Services.Admin.ManageUsers(cms.Ctx).InviteAsync(cms.Admin, "dev@demo.local", "Dev", WriteOptions.Default);
        var developers = (await new ProofCMS.Services.Admin.ManageGroups(cms.Ctx).ListAsync(cms.Admin, "demo")).Single(g => g.Roles.SequenceEqual([Role.Developer]));
        await new ProofCMS.Services.Admin.ManageGroups(cms.Ctx).UpdateAsync(cms.Admin, developers.Id, ["dev@demo.local"], null, null, WriteOptions.Default);
        var dev = await cms.CallerAsync("dev@demo.local");
        Assert.Equal(ErrorCode.Forbidden, (await Assert.ThrowsAsync<CmsException>(() => new ListProofs(cms.Ctx).ExecuteAsync(dev, "demo"))).Code);
    }
}
