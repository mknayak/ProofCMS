using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services;
using ProofCMS.Services.ChangeSets;
using ProofCMS.Services.Proof;
using ProofCMS.Services.Review;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>"Change something everywhere": one change in many items, decided and published as one.</summary>
public class ChangeSetTests
{
    private static async Task<CallerContext> ApproverAsync(TestCms cms)
    {
        await using var s = await cms.Store.OpenAsync();
        var user = await s.Identity.GetUserByEmailAsync("approver@demo.local") ?? throw new InvalidOperationException();
        return CallerFactory.Build(user, await s.Identity.ListGroupsForUserAsync(user.Id), "Studio", authMethod: "passkey", stepUpAt: cms.Clock.UtcNow, stepUpMethod: "passkey");
    }

    [Fact]
    public void A_rename_that_adds_words_skips_places_already_renamed()
    {
        const string text = "AI for .NET is new. AI for .NET Developers is the full name.";
        Assert.Equal(1, ChangeText.Count(text, "AI for .NET", "AI for .NET Developers", StringComparison.Ordinal));
        Assert.Equal("AI for .NET Developers is new. AI for .NET Developers is the full name.",
            ChangeText.Apply(text, "AI for .NET", "AI for .NET Developers", StringComparison.Ordinal));
    }

    [Fact]
    public void Ids_and_references_are_never_changed()
    {
        var fields = JsonNode.Parse("""{ "zones": { "main": [ { "id": "Acme", "type": "Acme", "data": { "heading": "Acme rocks" } } ] } }""");
        ChangeText.ReplaceAll(fields, "Acme", "Globex", StringComparison.Ordinal);
        Assert.Equal("""{"zones":{"main":[{"id":"Acme","type":"Acme","data":{"heading":"Globex rocks"}}]}}""", fields!.ToJsonString());
        Assert.Contains(ChangeText.Strings(fields), x => x.Where == "main › block 1 › heading");
    }

    [Fact]
    public async Task Found_places_go_to_a_person_as_one_set_and_publish_in_one_job_with_proof()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await new ProofCMS.Services.Authoring.UpdateDraft(cms.Ctx).ExecuteAsync(author, new ProofCMS.Services.Authoring.UpdateDraftInput("/data/testimonial/acme-testimonial",
            J("""{ "quote": "We moved our whole site to ProofCMS in a week." }"""), Site: "demo"), WriteOptions.Default);
        var found = await new FindEverywhere(cms.Ctx).ExecuteAsync(author, "demo", "ProofCMS", "ProofCMS Cloud");
        Assert.Equal(2, found.Places);
        Assert.Equal("ready", found.Found.Single(p => p.Path == "/web/index").Status);
        Assert.Equal("draft", found.Found.Single(p => p.Path == "/data/testimonial/acme-testimonial").Status); // its unsent edit goes with it
        Assert.All(found.Found, p => Assert.Contains("ProofCMS Cloud", p.After));

        var created = await new CreateChangeSet(cms.Ctx).ExecuteAsync(author,
            new ChangeSetInput("demo", "ProofCMS", "ProofCMS Cloud", found.Found.Select(p => p.ItemId).ToList(), Note: "Product rename"), WriteOptions.Default);
        var set = created.Data;
        Assert.Equal("pending", set.Status);
        Assert.All(set.Items, i => Assert.Equal("pending_approval", i.State)); // straight to a person, no AI review

        // A version in the set can't be approved on its own.
        var approver = await ApproverAsync(cms);
        var ex = await Assert.ThrowsAsync<CmsException>(() => new Approve(cms.Ctx).ExecuteAsync(approver, new ApproveInput(set.Items[0].VersionId, PublishNow: true), WriteOptions.Default));
        Assert.Contains("change set", ex.Message);

        var decided = await new DecideChangeSet(cms.Ctx).ExecuteAsync(approver, set.Id, "approve", "All correct.", WriteOptions.Default);
        Assert.Equal("published", decided.Data.Status);
        Assert.NotNull(decided.Data.PublishJobId);
        Assert.All(decided.Data.Items, i => Assert.Equal("published", i.State));

        // Every item went live in the same job, and each proof record says it came in the set.
        var proofs = new List<ProofView>();
        foreach (var i in decided.Data.Items) proofs.Add(await new GetProof(cms.Ctx).ExecuteAsync(approver, "demo", i.VersionId));
        Assert.Single(proofs.Select(p => p.Record["what_went_live"]!["publish_job"]!["id"]!.GetValue<string>()).Distinct());
        Assert.All(proofs, p => Assert.Equal(set.Id, p.Record["change_set"]!["id"]!.GetValue<string>()));
        var again = await new FindEverywhere(cms.Ctx).ExecuteAsync(author, "demo", "ProofCMS", "ProofCMS Cloud");
        Assert.Equal(0, again.Places);
    }

    [Fact]
    public async Task A_set_is_sent_back_or_withdrawn_whole()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var found = await new FindEverywhere(cms.Ctx).ExecuteAsync(author, "demo", "ProofCMS", "ProofCMS Cloud");
        var ids = found.Found.Select(p => p.ItemId).ToList();
        var set = (await new CreateChangeSet(cms.Ctx).ExecuteAsync(author, new ChangeSetInput("demo", "ProofCMS", "ProofCMS Cloud", ids), WriteOptions.Default)).Data;

        // While it waits, those places can't go in another set.
        var busy = await new FindEverywhere(cms.Ctx).ExecuteAsync(author, "demo", "ProofCMS", "ProofCMS Cloud");
        Assert.All(busy.Found, p => Assert.Equal("in_review", p.Status));
        await Assert.ThrowsAsync<CmsException>(() => new ProofCMS.Services.Authoring.WithdrawSubmission(cms.Ctx).ExecuteAsync(author, set.Items[0].VersionId, WriteOptions.Default, "demo"));

        var approver = await ApproverAsync(cms);
        await Assert.ThrowsAsync<CmsException>(() => new DecideChangeSet(cms.Ctx).ExecuteAsync(approver, set.Id, "send_back", null, WriteOptions.Default));
        var back = await new DecideChangeSet(cms.Ctx).ExecuteAsync(approver, set.Id, "send_back", "Keep the old name on the home page.", WriteOptions.Default);
        Assert.Equal("sent_back", back.Data.Status);
        Assert.All(back.Data.Items, i => Assert.Equal("draft", i.State));

        // The author can send another change from the returned draft, and withdraw it.
        var next = await new FindEverywhere(cms.Ctx).ExecuteAsync(author, "demo", "Read about us", "About us");
        var set2 = (await new CreateChangeSet(cms.Ctx).ExecuteAsync(author, new ChangeSetInput("demo", "Read about us", "About us",
            next.Found.Select(p => p.ItemId).ToList()), WriteOptions.Default)).Data;
        var withdrawn = await new DecideChangeSet(cms.Ctx).ExecuteAsync(author, set2.Id, "withdraw", null, WriteOptions.Default);
        Assert.Equal("withdrawn", withdrawn.Data.Status);
    }
}
