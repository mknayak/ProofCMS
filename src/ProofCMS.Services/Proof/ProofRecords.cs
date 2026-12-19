using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services.Review;
using ProofCMS.Workflow;

namespace ProofCMS.Services.Proof;

/// <summary>
/// Proof records: when a version goes live, ProofCMS freezes what went live, what it was asked to do, who or what wrote it, the
/// review and its claims and sources, and who or what let it through, as one JSON document (format proofcms.proof/1). Each record
/// names the site's previous record by hash and is signed with the deployment's key (ES256), so a gap or a later edit shows when
/// verified. Later events about a live version (unpublish, spot check) are added as records too, never as edits.
/// Records never hold prompts or conversations.
/// </summary>
public static class ProofFormat
{
    public const string Name = "proofcms.proof/1";
    public const string Algorithm = "ES256";

    public static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    public static readonly JsonSerializerOptions Write = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

/// <summary>The deployment's signing key. Made on first use; the private half is encrypted with the host's secret protector.</summary>
internal static class ProofKeys
{
    public static async Task<(ProofKey Key, ECDsa Signer)> ActiveAsync(CmsContext ctx, IStoreSession s, CancellationToken ct)
    {
        var key = await s.Proofs.GetActiveKeyAsync(ct);
        if (key is null)
        {
            await s.Proofs.LockAsync("key", ct);
            key = await s.Proofs.GetActiveKeyAsync(ct);
        }
        if (key is null)
        {
            using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var now = ctx.Clock.UtcNow;
            key = new ProofKey
            {
                Id = $"{now:yyyy-MM-dd}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2))}",
                PublicKey = Convert.ToBase64String(fresh.ExportSubjectPublicKeyInfo()),
                PrivateKeyProtected = ctx.Secrets.Protect(fresh.ExportPkcs8PrivateKey()),
                CreatedAt = now,
            };
            await s.Proofs.AddKeyAsync(key, ct);
        }
        var signer = ECDsa.Create();
        signer.ImportPkcs8PrivateKey(ctx.Secrets.Unprotect(key.PrivateKeyProtected), out _);
        return (key, signer);
    }

    public static bool Verify(ProofKey key, string body, string signature)
    {
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.PublicKey), out _);
            return ec.VerifyData(Encoding.UTF8.GetBytes(body), Convert.FromBase64String(signature), HashAlgorithmName.SHA256);
        }
        catch (FormatException) { return false; }
        catch (CryptographicException) { return false; }
    }
}

/// <summary>Assembles, chains, signs and stores proof records.</summary>
public static class ProofRecorder
{
    public const string Published = "published", RolledBack = "rolled_back", Unpublished = "unpublished", SpotCheck = "spot_check";

    /// <summary>
    /// Records each version a publish job made live. Called after the job, so the record names the job and snapshot.
    /// A failure here never undoes the publish: the version shows up as missing a record, and rebuild_proofs fills it.
    /// </summary>
    public static async Task RecordJobAsync(CmsContext ctx, PublishJob job, string kind = Published, CancellationToken ct = default)
    {
        foreach (var versionId in job.VersionIds)
        {
            try
            {
                await using var s = await ctx.Store.OpenAsync(ct);
                await s.Proofs.LockAsync(job.SiteId, ct);
                if ((await s.Proofs.ListForVersionAsync(versionId, ct)).Any(r => r.Kind == kind && JobOf(r) == job.Id)) continue;
                var version = await s.Versions.GetAsync(versionId, ct);
                if (version is null) continue;
                var item = await s.Items.GetAsync(version.ItemId, ct);
                if (item is null) continue;
                var body = await ProofAssembler.ForVersionAsync(ctx, s, item, version, job, kind, rebuilt: false, ct);
                await AppendAsync(ctx, s, item.SiteId, kind, item.Id, version.Id, null, body, rebuilt: false, ct);
                await s.CommitAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await NoteFailureAsync(ctx, job.SiteId, versionId, ex, ct);
            }
        }
    }

    /// <summary>Adds an event about a live version (unpublished, spot_check) to the chain, pointing at that version's record.</summary>
    public static async Task RecordEventAsync(CmsContext ctx, string siteId, string kind, string itemId, string versionId, JsonObject what, CancellationToken ct = default)
    {
        try
        {
            await using var s = await ctx.Store.OpenAsync(ct);
            await s.Proofs.LockAsync(siteId, ct);
            var about = await s.Proofs.GetLatestForVersionAsync(versionId, ct);
            var item = await s.Items.GetAsync(itemId, ct);
            var body = new JsonObject
            {
                ["kind"] = kind,
                ["about"] = about is null ? null : new JsonObject { ["record"] = about.Number, ["record_id"] = about.Id },
                ["item"] = new JsonObject { ["id"] = itemId, ["path"] = item?.Path, ["url"] = item is null ? null : Paths.TreePathToUrl(item.Path) },
                ["version"] = new JsonObject { ["id"] = versionId },
                ["what"] = what,
            };
            await AppendAsync(ctx, s, siteId, kind, itemId, versionId, about?.Id, body, rebuilt: false, ct);
            await s.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await NoteFailureAsync(ctx, siteId, versionId, ex, ct);
        }
    }

    /// <summary>Adds the next link to the site's chain. The caller holds the site's proof lock and commits.</summary>
    internal static async Task<ProofRecord> AppendAsync(CmsContext ctx, IStoreSession s, string siteId, string kind, string? itemId, string? versionId,
        string? aboutId, JsonObject content, bool rebuilt, CancellationToken ct)
    {
        var site = await s.Sites.GetAsync(siteId, ct) ?? throw CmsException.NotFound("Site", siteId);
        var last = await s.Proofs.GetLastAsync(siteId, ct);
        var (key, signer) = await ProofKeys.ActiveAsync(ctx, s, ct);
        using var _ = signer;
        var now = ctx.Clock.UtcNow;
        var record = new ProofRecord
        {
            SiteId = siteId, Seq = (last?.Seq ?? 0) + 1, Kind = kind, ItemId = itemId, VersionId = versionId, AboutRecordId = aboutId,
            Rebuilt = rebuilt, CreatedAt = now, KeyId = key.Id, PrevHash = last?.Hash,
            Approval = content["decision"]?["path"]?.GetValue<string>(),
            Title = content["what_went_live"]?["title"]?.GetValue<string>() ?? content["item"]?["path"]?.GetValue<string>() ?? "",
        };
        // Envelope first, so every record reads the same way; the content follows.
        var body = new JsonObject
        {
            ["format"] = ProofFormat.Name,
            ["record"] = record.Number,
            ["id"] = record.Id,
            ["site"] = new JsonObject { ["id"] = site.Id, ["key"] = site.Key, ["name"] = site.Name },
            ["recorded_at"] = now.ToString("O"),
            ["rebuilt"] = rebuilt,
            ["chain"] = new JsonObject
            {
                ["seq"] = record.Seq,
                ["previous"] = last is null ? null : new JsonObject { ["record"] = last.Number, ["id"] = last.Id, ["hash"] = last.Hash },
            },
            ["signing"] = new JsonObject { ["key_id"] = key.Id, ["alg"] = ProofFormat.Algorithm },
        };
        foreach (var (k, v) in content.ToList())
        {
            content.Remove(k);
            body[k] = v;
        }
        record.Body = body.ToJsonString(ProofFormat.Write);
        record.Hash = ProofFormat.Hash(record.Body);
        record.Signature = Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(record.Body), HashAlgorithmName.SHA256));
        await s.Proofs.AddAsync(record, ct);
        // Same transaction as the record (the outbox), so an archive never gets a record that wasn't kept, or misses one that was.
        await Webhooks.WebhookQueue.EnqueueAsync(s, ctx.Clock, siteId, WebhookEvents.ProofRecorded, new JsonObject
        {
            ["record"] = record.Number, ["id"] = record.Id, ["seq"] = record.Seq, ["kind"] = record.Kind, ["approval"] = record.Approval,
            ["title"] = record.Title, ["item_id"] = record.ItemId, ["version_id"] = record.VersionId, ["recorded_at"] = now.ToString("O"),
            ["rebuilt"] = rebuilt, ["hash"] = record.Hash, ["previous_hash"] = record.PrevHash, ["key_id"] = key.Id,
            ["algorithm"] = ProofFormat.Algorithm, ["signature"] = record.Signature, ["body"] = record.Body,
        }, ct);
        return record;
    }

    internal static string? JobOf(ProofRecord r) =>
        JsonNode.Parse(r.Body)?["what_went_live"]?["publish_job"]?["id"]?.GetValue<string>();

    private static async Task NoteFailureAsync(CmsContext ctx, string siteId, string versionId, Exception ex, CancellationToken ct)
    {
        try
        {
            await using var s = await ctx.Store.OpenAsync(ct);
            await s.Audit.AddAsync(new AuditEntry { At = ctx.Clock.UtcNow, UserId = "system", Agent = "proof", Action = "proof_record", SiteId = siteId,
                VersionId = versionId, Outcome = "error", Flagged = true, Summary = $"Couldn't write the proof record: {ex.Message}. Run rebuild_proofs to add it." }, ct);
            await s.CommitAsync(ct);
        }
        catch (Exception) { /* the audit note is best effort */ }
    }
}

/// <summary>Builds the content of a version's record from what ProofCMS stored along the way. Rules decide the path, never AI.</summary>
internal static class ProofAssembler
{
    public static async Task<JsonObject> ForVersionAsync(CmsContext ctx, IStoreSession s, Item item, ItemVersion version, PublishJob? job,
        string kind, bool rebuilt, CancellationToken ct)
    {
        var events = (await s.Versions.ListEventsAsync(version.Id, ct)).OrderBy(e => e.At).ToList();
        var names = new Dictionary<string, string>();
        async Task<string> NameOf(string userId)
        {
            if (names.TryGetValue(userId, out var n)) return n;
            n = userId switch
            {
                ReviewActors.AiAgentUserId => ReviewActors.AiAgentName,
                "system" or "scheduler" => "ProofCMS",
                _ => (await s.Identity.GetUserAsync(userId, ct))?.Name is { Length: > 0 } name ? name : userId,
            };
            names[userId] = n;
            return n;
        }

        var meta = PageMeta.Parse(version.Meta);
        var wentLive = events.LastOrDefault(e => e.ToState == VersionState.Published);
        var previous = (await s.Proofs.ListAsync(new ProofQuery(item.SiteId, ItemId: item.Id, Take: 20), ct))
            .FirstOrDefault(r => r.Kind is ProofRecorder.Published or ProofRecorder.RolledBack && r.VersionId != version.Id);

        // ---- who wrote it: the people and AI clients that saved this version, then who submitted it
        var audit = (await s.Audit.QueryAsync(new AuditQuery(ItemId: item.Id, Take: 500), ct)).Where(a => a.VersionId == version.Id).ToList();
        var writers = new JsonArray();
        foreach (var g in audit.Where(a => a.Action is "create_item" or "create_page" or "update_draft" or "edit_blocks" or "set_brief" or "set_seo" or "propose_content" or "propose_page")
                     .GroupBy(a => (a.UserId, a.Agent)).OrderBy(g => g.Min(a => a.At)))
            writers.Add(new JsonObject
            {
                ["user_id"] = g.Key.UserId, ["name"] = await NameOf(g.Key.UserId), ["ai_client"] = g.Key.Agent,
                ["first_at"] = g.Min(a => a.At).ToString("O"), ["last_at"] = g.Max(a => a.At).ToString("O"), ["edits"] = g.Count(),
            });
        if (writers.Count == 0)
            writers.Add(new JsonObject { ["user_id"] = version.CreatedBy, ["name"] = await NameOf(version.CreatedBy), ["ai_client"] = events.FirstOrDefault()?.Agent,
                ["first_at"] = version.CreatedAt.ToString("O"), ["last_at"] = version.UpdatedAt.ToString("O") });
        var submitted = events.LastOrDefault(e => e.FromState == VersionState.Draft && e.ToState is VersionState.PendingApproval or VersionState.InReview);

        // ---- the review that applies to exactly this content and brief
        var run = await s.Reviews.GetLatestAsync(version.Id, ct);
        if (run is not null && (run.Status != ReviewStatus.Completed || run.ReviewHash != ReviewHash.For(version))) run = null;
        var scope = Json.ParseObject(run?.Scope);
        var workflow = scope["workflow"] as JsonObject;
        JsonObject? review = null;
        var claims = new JsonArray();
        if (run is not null)
        {
            var dims = JsonNode.Parse(run.Dimensions) as JsonArray ?? [];
            var dimOut = new JsonArray();
            foreach (var d in dims.OfType<JsonObject>())
            {
                var checks = new JsonArray();
                foreach (var c in (d["checks"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    checks.Add(new JsonObject
                    {
                        ["name"] = Str(c, "name"), ["passed"] = Bool(c, "passed"), ["evidence"] = Str(c, "evidence"),
                        ["source"] = Str(c, "source"), ["quote"] = Str(c, "quote"), ["by_code"] = Bool(c, "deterministic"),
                    });
                    if (Str(d, "dimension") == "policy" && Str(c, "name") is { } name && (name.StartsWith("Claim:") || name.StartsWith("Key fact:")))
                        claims.Add(ProofClaims.From(c, name));
                }
                dimOut.Add(new JsonObject
                {
                    ["dimension"] = Str(d, "dimension"), ["passed"] = Bool(d, "passed"), ["score"] = d["score"]?.DeepClone(),
                    ["threshold"] = d["threshold"]?.DeepClone(), ["skipped"] = Bool(d, "skipped"), ["note"] = Str(d, "note"),
                    ["error"] = Str(d, "error"), ["checks"] = checks,
                });
            }
            review = new JsonObject
            {
                ["run_id"] = run.Id, ["outcome"] = Shape(run.Outcome), ["reason"] = run.Reason, ["model"] = run.Model,
                ["finished_at"] = run.FinishedAt?.ToString("O"), ["content_and_brief_hash"] = run.ReviewHash,
                ["rules_and_standards"] = Json.ParseObject(run.Standards), ["skipped"] = scope["skipped"]?.DeepClone(),
                ["dimensions"] = dimOut,
            };
        }

        // ---- the decision: approvals since the last submission, or the AI Agent under a rule
        var since = submitted?.At ?? DateTimeOffset.MinValue;
        var approvals = new JsonArray();
        foreach (var e in events.Where(e => e.At >= since && e.FromState == VersionState.PendingApproval && e.ToState is VersionState.Approved or VersionState.PendingApproval
                                            && e.ActorUserId != ReviewActors.AiAgentUserId))
            approvals.Add(new JsonObject
            {
                ["user_id"] = e.ActorUserId, ["name"] = await NameOf(e.ActorUserId), ["at"] = e.At.ToString("O"), ["comment"] = e.Comment,
                ["ai_client"] = e.Agent, ["signed_in_with"] = e.AuthMethod, ["confirmed_with"] = e.StepUpMethod, ["confirmed_at"] = e.StepUpAt?.ToString("O"),
            });
        var auto = events.LastOrDefault(e => e.ToState == VersionState.Approved && e.ActorUserId == ReviewActors.AiAgentUserId);
        var path = auto is not null && approvals.Count == 0 ? "auto" : approvals.Count > 0 ? "people" : null;
        var required = workflow?["required_approvals"] is JsonValue rv && rv.TryGetValue<int>(out var r) ? r
            : workflow?["approvals"] is JsonValue av && av.TryGetValue<int>(out var a) ? a : Math.Max(1, approvals.Count);
        var className = workflow?["name"]?.GetValue<string>();
        var decision = new JsonObject
        {
            ["path"] = path,
            ["rule"] = className,
            ["rule_says"] = workflow?["path"]?.DeepClone(),
            ["bar"] = workflow?["bar"]?.DeepClone(),
            ["approvals_required"] = path == "people" ? required : null,
            ["approvals"] = approvals,
            ["published_by"] = wentLive is null ? null : new JsonObject
            {
                ["user_id"] = wentLive.ActorUserId, ["name"] = await NameOf(wentLive.ActorUserId), ["at"] = wentLive.At.ToString("O"),
                ["ai_client"] = wentLive.Agent, ["confirmed_with"] = wentLive.StepUpMethod,
            },
        };

        var url = Paths.TreePathToUrl(item.Path) ?? meta.Url;
        var title = meta.Title ?? item.Name;
        var summary = path switch
        {
            "auto" => $"Published on its own under the {className ?? "site's"} rule after passing the review",
            "people" => $"Approved by {approvals.Count} of {required} {(required == 1 ? "person" : "people")}" +
                        (approvals.OfType<JsonObject>().All(x => x["confirmed_with"]?.GetValue<string>() is "passkey") ? ", with passkey" : ""),
            _ => "Went live without a recorded approval",
        };
        if (kind == ProofRecorder.RolledBack) summary = $"Rolled back to this version. First: {summary.ToLowerInvariant()}";
        if (rebuilt) summary += " (rebuilt after the fact from stored history)";

        var content = new JsonObject
        {
            ["kind"] = kind,
            ["summary"] = summary,
            ["what_went_live"] = new JsonObject
            {
                ["item_id"] = item.Id, ["path"] = item.Path, ["url"] = url, ["title"] = title, ["kind"] = item.Kind.ToString().ToLowerInvariant(),
                ["version_id"] = version.Id, ["version"] = version.VersionNo, ["locale"] = version.Locale, ["content_hash"] = version.ContentHash,
                ["live_since"] = wentLive?.At.ToString("O"),
                ["publish_job"] = job is null ? null : new JsonObject
                {
                    ["id"] = job.Id, ["snapshot_id"] = job.SnapshotId, ["status"] = job.Status.ToString().ToLowerInvariant(), ["finished_at"] = job.FinishedAt?.ToString("O"),
                },
                ["replaced"] = previous is null ? null : new JsonObject { ["record"] = previous.Number, ["record_id"] = previous.Id, ["version_id"] = previous.VersionId },
            },
            ["what_was_asked"] = AskedFor(version.Brief),
            ["who_wrote_it"] = new JsonObject
            {
                ["writers"] = writers,
                ["submitted"] = submitted is null ? null : new JsonObject
                {
                    ["user_id"] = submitted.ActorUserId, ["name"] = await NameOf(submitted.ActorUserId), ["at"] = submitted.At.ToString("O"),
                    ["ai_client"] = submitted.Agent, ["note"] = submitted.Comment,
                },
            },
            ["claims"] = claims,
            ["review"] = review,
            ["decision"] = decision,
        };
        // Sent as part of a change set: the record says so, so a reader knows the other pages went live with it.
        if (await s.ChangeSets.GetForVersionAsync(version.Id, ct) is { } set)
            content["change_set"] = new JsonObject
            {
                ["id"] = set.Id, ["title"] = set.Title, ["find"] = set.Find, ["replace"] = set.Replace, ["items"] = set.VersionIds.Length,
                ["publish_job_id"] = set.PublishJobId,
            };
        return content;
    }

    /// <summary>The brief as stored, without the computed IsEmpty flag that older versions saved with it.</summary>
    private static JsonObject AskedFor(string? brief)
    {
        var o = Json.ParseObject(brief);
        o.Remove("IsEmpty");
        return o;
    }

    private static string Shape(ReviewOutcome o) => JsonNamingPolicy.SnakeCaseLower.ConvertName(o.ToString());
    private static string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static bool Bool(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}

/// <summary>How each factual claim in a record was backed.</summary>
public static class ProofClaims
{
    /// <summary>A claim and what backed it, in the four kinds the report names.</summary>
    public static JsonObject From(JsonObject c, string name)
    {
        var passed = Bool(c, "passed");
        var source = Str(c, "source");
        var keyFact = name.StartsWith("Key fact:");
        var backed = !passed ? "not_traced"
            : keyFact ? "key_fact"
            : source is null || source.Equals("General knowledge", StringComparison.OrdinalIgnoreCase) ? "general_knowledge"
            : "source";
        return new JsonObject
        {
            ["claim"] = name[(name.IndexOf(':') + 1)..].Trim(), ["backed_by"] = backed, ["source"] = source,
            ["quote"] = Str(c, "quote"), ["evidence"] = Str(c, "evidence"),
        };
    }

    private static string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static bool Bool(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
