using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services.Proof;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Proof report, step 4: exports for auditors and archives, and the proof.recorded webhook.</summary>
public class ProofExportTests
{
    [Fact]
    public async Task A_month_exports_as_files_that_check_offline_and_the_export_is_audited()
    {
        var cms = await CreateAsync();
        var month = cms.Clock.UtcNow.ToString("yyyy-MM");

        var export = await new ExportProofs(cms.Ctx).ExecuteAsync(cms.Approver, "demo", month: month);

        Assert.True(export.Records > 0);
        Assert.EndsWith($"-proof-{month}.zip", export.FileName);
        var names = export.Files.Select(f => f.Name).ToList();
        Assert.Contains("keys.json", names);
        Assert.Contains("index.csv", names);
        Assert.Contains("README.txt", names);
        await using var s = await cms.Store.OpenAsync();
        var keys = await s.Proofs.ListKeysAsync();
        foreach (var f in export.Files.Where(f => f.Name.StartsWith("records/")))
        {
            var o = JsonNode.Parse(f.Content)!.AsObject();
            var text = o["signed_text"]!.GetValue<string>();
            Assert.Equal(o["hash"]!.GetValue<string>(), ProofFormat.Hash(text));
            var key = keys.Single(k => k.Id == o["key_id"]!.GetValue<string>());
            // Checked the way an auditor would, with only the public key.
            using var ec = System.Security.Cryptography.ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.PublicKey), out _);
            Assert.True(ec.VerifyData(System.Text.Encoding.UTF8.GetBytes(text), Convert.FromBase64String(o["signature"]!.GetValue<string>()),
                System.Security.Cryptography.HashAlgorithmName.SHA256));
        }
        Assert.StartsWith("record,recorded_at,kind", export.Files.Single(f => f.Name == "index.csv").Content);
        var audit = await s.Audit.QueryAsync(new ProofCMS.Repository.AuditQuery(null, null, null, null, 20));
        Assert.Contains(audit, a => a.Action == "export_proofs" && a.Summary!.Contains("ZIP"));
    }

    [Fact]
    public async Task Ids_in_place_of_names_are_for_admins_and_say_the_signature_covers_the_names()
    {
        var cms = await CreateAsync();

        await Assert.ThrowsAsync<CmsException>(() => new ExportProofs(cms.Ctx).ExecuteAsync(cms.Approver, "demo", record: "PR-0001", people: "ids", format: "json"));
        var export = await new ExportProofs(cms.Ctx).ExecuteAsync(cms.Admin, "demo", record: "PR-0003", people: "ids", format: "json");

        var file = JsonNode.Parse(Assert.Single(export.Files).Content)!.AsObject();
        Assert.Null(file["signed_text"]);
        var copy = file["record_with_ids"]!.ToJsonString();
        var writer = file["record_with_ids"]!["who_wrote_it"]!["writers"]![0]!;
        Assert.Equal(writer["user_id"]!.GetValue<string>(), writer["name"]!.GetValue<string>());
        Assert.DoesNotContain("\"name\":\"Admin\"", copy);
        Assert.Contains("can't be checked", file["note"]!.GetValue<string>());
    }

    [Fact]
    public void A_copy_with_ids_swaps_every_named_person_and_nothing_else()
    {
        var body = J("""
            { "site": { "id": "site_1", "name": "Demo" }, "decision": { "approvals": [ { "user_id": "usr_1", "name": "Jordan Lim" } ] },
              "what": { "user_id": "usr_2", "by": "Dana Koh", "note": "fine" } }
            """);

        var ids = ExportProofs.WithIds(body);

        Assert.Equal("Demo", ids["site"]!["name"]!.GetValue<string>());
        Assert.Equal("usr_1", ids["decision"]!["approvals"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("usr_2", ids["what"]!["by"]!.GetValue<string>());
    }

    [Fact]
    public async Task Each_new_record_goes_to_proof_recorded_webhooks_with_its_signed_text()
    {
        var cms = await CreateAsync();
        string siteId;
        await using (var s = await cms.Store.OpenAsync())
        {
            siteId = (await s.Sites.GetByKeyAsync("demo"))!.Id;
            await s.Webhooks.AddAsync(new Webhook { SiteId = siteId, Url = "https://archive.example/proof", Events = [WebhookEvents.ProofRecorded], CreatedAt = cms.Clock.UtcNow });
            await s.CommitAsync();
        }
        await new ProofCMS.Services.Review.Unpublish(cms.Ctx).ExecuteAsync(cms.Approver, new ProofCMS.Services.Review.UnpublishInput("/", "Taking it down.", "demo"), ProofCMS.Services.WriteOptions.Default);

        await using var s2 = await cms.Store.OpenAsync();
        var hook = Assert.Single(await s2.Webhooks.ListAsync(siteId));
        var delivery = Assert.Single(await s2.Webhooks.ListDeliveriesAsync(hook.Id));
        var payload = JsonNode.Parse(delivery.Payload)!;
        Assert.Equal(WebhookEvents.ProofRecorded, payload["event"]!.GetValue<string>());
        var data = payload["data"]!;
        Assert.Equal("unpublished", data["kind"]!.GetValue<string>());
        Assert.Equal(data["hash"]!.GetValue<string>(), ProofFormat.Hash(data["body"]!.GetValue<string>()));
    }
}
