using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;

namespace ProofCMS.Services.Proof;

public sealed record ProofSummary(string Id, string Record, long Seq, string Kind, string Title, string? Approval, string? ItemId, string? VersionId,
    int? Version, string? Url, string Summary, DateTimeOffset RecordedAt, bool Rebuilt, string? About)
{
    public static ProofSummary From(ProofRecord r)
    {
        var body = Json.ParseObject(r.Body);
        var live = body["what_went_live"] as JsonObject;
        var summary = body["summary"]?.GetValue<string>() ?? Describe(body);
        return new(r.Id, r.Number, r.Seq, r.Kind, r.Title, r.Approval, r.ItemId, r.VersionId,
            live?["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null,
            live?["url"]?.GetValue<string>() ?? body["item"]?["url"]?.GetValue<string>(), summary, r.CreatedAt, r.Rebuilt,
            body["about"]?["record"]?.GetValue<string>());
    }

    private static string Describe(JsonObject body) => body["kind"]?.GetValue<string>() switch
    {
        ProofRecorder.Unpublished => $"Taken down by {body["what"]?["by"]?.GetValue<string>() ?? "someone"}",
        ProofRecorder.SpotCheck => $"Spot check by {body["what"]?["by"]?.GetValue<string>() ?? "someone"}: {body["what"]?["verdict"]?.GetValue<string>()}",
        var k => k ?? "",
    };
}

public sealed record ProofIntegrity(string Hash, string? PreviousHash, string KeyId, string Algorithm, string Signature, bool Verified, string? Problem);

/// <summary>A record as stored (record is the exact signed text, parsed), its integrity, and later events about it.</summary>
public sealed record ProofView(ProofSummary Summary, JsonObject Record, string Body, ProofIntegrity Integrity, IReadOnlyList<ProofSummary> Later);

public sealed record ProofList(string Site, IReadOnlyList<ProofSummary> Records, long? Next);

public sealed record ProofProblem(string Record, string Problem);
public sealed record ProofVerification(string Site, bool Ok, int Checked, IReadOnlyList<string> Keys, IReadOnlyList<ProofProblem> Problems, string Summary);

public sealed record ProofPublicKey(string KeyId, string Algorithm, string Curve, string PublicKey, string Pem, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>get_proof: one record, by number (PR-0042), id, version, or a page (its live version's newest record).</summary>
public sealed class GetProof(CmsContext ctx)
{
    public async Task<ProofView> ExecuteAsync(CallerContext caller, string site, string reference, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadProof, ct);
        var record = await ProofLookup.FindAsync(s, caller, st, reference, ct)
                     ?? throw CmsException.NotFound("Proof record", reference, "list_proofs lists them. Pages that went live before proof records existed need rebuild_proofs.");
        var keys = await s.Proofs.ListKeysAsync(ct);
        var previous = record.Seq > 1 ? await s.Proofs.GetBySeqAsync(st.Id, record.Seq - 1, ct) : null;
        var problem = ProofCheck.One(record, previous, keys);
        var later = record.VersionId is null ? [] : (await s.Proofs.ListForVersionAsync(record.VersionId, ct))
            .Where(r => r.AboutRecordId == record.Id).Select(ProofSummary.From).ToList();
        return new ProofView(ProofSummary.From(record), Json.ParseObject(record.Body), record.Body,
            new ProofIntegrity(record.Hash, record.PrevHash, record.KeyId, ProofFormat.Algorithm, record.Signature, problem is null, problem), later);
    }
}

/// <summary>list_proofs: a site's records, newest first, with filters.</summary>
public sealed class ListProofs(CmsContext ctx)
{
    public async Task<ProofList> ExecuteAsync(CallerContext caller, string site, string? kind = null, string? approval = null, string? item = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, long? before = null, int take = 50, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadProof, ct);
        string? itemId = null;
        if (item is not null) itemId = (await Load.ItemAsync(s, caller, item, Permission.ReadProof, ct, st.Key)).Id;
        take = Math.Clamp(take, 1, 200);
        var rows = await s.Proofs.ListAsync(new ProofQuery(st.Id, itemId, kind, approval, from, to, before, take), ct);
        return new ProofList(st.Key, rows.Select(ProofSummary.From).ToList(), rows.Count == take ? rows[^1].Seq : null);
    }
}

/// <summary>verify_proof: checks one record (hash, signature, link to the one before) or a site's whole chain.</summary>
public sealed class VerifyProof(CmsContext ctx)
{
    public async Task<ProofVerification> ExecuteAsync(CallerContext caller, string site, string? record = null, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadProof, ct);
        var keys = await s.Proofs.ListKeysAsync(ct);
        var problems = new List<ProofProblem>();
        var used = new SortedSet<string>();
        var count = 0;
        if (record is not null)
        {
            var r = await ProofLookup.FindAsync(s, caller, st, record, ct) ?? throw CmsException.NotFound("Proof record", record);
            var previous = r.Seq > 1 ? await s.Proofs.GetBySeqAsync(st.Id, r.Seq - 1, ct) : null;
            if (ProofCheck.One(r, previous, keys) is { } p) problems.Add(new(r.Number, p));
            used.Add(r.KeyId);
            count = 1;
        }
        else
        {
            ProofRecord? previous = null;
            long next = 1;
            while (true)
            {
                var page = await s.Proofs.ListChainAsync(st.Id, next, 500, ct);
                if (page.Count == 0) break;
                foreach (var r in page)
                {
                    if (r.Seq != (previous?.Seq ?? 0) + 1)
                        problems.Add(new(r.Number, $"Records {(previous is null ? "PR-0001" : $"PR-{previous.Seq + 1:0000}")} to PR-{r.Seq - 1:0000} are missing from the chain."));
                    if (ProofCheck.One(r, previous?.Seq == r.Seq - 1 ? previous : null, keys, checkLink: previous?.Seq == r.Seq - 1 || r.Seq == 1) is { } p)
                        problems.Add(new(r.Number, p));
                    used.Add(r.KeyId);
                    previous = r;
                    count++;
                }
                next = page[^1].Seq + 1;
            }
        }
        var ok = problems.Count == 0;
        var summary = ok
            ? count == 0 ? "No proof records yet." : $"{count} record{(count == 1 ? "" : "s")} checked: every hash, signature and link is intact."
            : $"{problems.Count} problem{(problems.Count == 1 ? "" : "s")} in {count} record{(count == 1 ? "" : "s")}: {problems[0].Record}: {problems[0].Problem}";
        return new ProofVerification(st.Key, ok, count, used.ToList(), problems, summary);
    }
}

/// <summary>proof_keys: the public keys that sign proof records, for checking them without ProofCMS.</summary>
public sealed class ProofPublicKeys(CmsContext ctx)
{
    public async Task<IReadOnlyList<ProofPublicKey>> ExecuteAsync(CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        return (await s.Proofs.ListKeysAsync(ct)).Select(k => new ProofPublicKey(k.Id, ProofFormat.Algorithm, "P-256", k.PublicKey,
            $"-----BEGIN PUBLIC KEY-----\n{string.Join("\n", k.PublicKey.Chunk(64).Select(c => new string(c)))}\n-----END PUBLIC KEY-----\n",
            k.CreatedAt, k.RetiredAt)).ToList();
    }
}

public sealed record RebuildProofsResult(string Site, int Rebuilt, int AlreadyRecorded, IReadOnlyList<string> Records);

/// <summary>
/// Adds records for versions that are live but have none, because they went live before proof records existed or a record failed
/// to write. Built from stored history and marked "rebuilt after the fact". The Worker runs it when it starts and every hour.
/// </summary>
public sealed class ProofBackfill(CmsContext ctx)
{
    public async Task<IReadOnlyList<RebuildProofsResult>> RunAsync(CancellationToken ct = default)
    {
        List<Site> sites;
        await using (var s = await ctx.Store.OpenAsync(ct)) sites = (await s.Sites.ListAsync(ct)).ToList();
        var results = new List<RebuildProofsResult>();
        foreach (var site in sites) results.Add(await RunAsync(site.Id, ct));
        return results;
    }

    public async Task<RebuildProofsResult> RunAsync(string siteId, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await s.Sites.GetAsync(siteId, ct) ?? throw CmsException.NotFound("Site", siteId);
        await s.Proofs.LockAsync(st.Id, ct);
        var missing = new List<(ItemVersion Version, DateTimeOffset At)>();
        var have = 0;
        foreach (var v in await s.Versions.ListLiveAsync(st.Id, null, ct))
        {
            if (await s.Proofs.GetLatestForVersionAsync(v.Id, ct) is not null) { have++; continue; }
            var at = (await s.Versions.ListEventsAsync(v.Id, ct)).LastOrDefault(e => e.ToState == VersionState.Published)?.At ?? v.UpdatedAt;
            missing.Add((v, at));
        }
        if (missing.Count == 0) return new RebuildProofsResult(st.Key, 0, have, []);
        var jobs = await s.Publishing.ListJobsAsync(st.Id, 500, ct);
        var numbers = new List<string>();
        foreach (var (v, _) in missing.OrderBy(m => m.At))
        {
            var item = await s.Items.GetAsync(v.ItemId, ct);
            if (item is null) continue;
            var job = jobs.Where(j => j.VersionIds.Contains(v.Id)).OrderByDescending(j => j.CreatedAt).FirstOrDefault();
            var body = await ProofAssembler.ForVersionAsync(ctx, s, item, v, job, ProofRecorder.Published, rebuilt: true, ct);
            numbers.Add((await ProofRecorder.AppendAsync(ctx, s, st.Id, ProofRecorder.Published, item.Id, v.Id, null, body, rebuilt: true, ct)).Number);
        }
        await s.Audit.AddAsync(new AuditEntry { At = ctx.Clock.UtcNow, UserId = "system", Agent = "proof", Action = "rebuild_proofs", SiteId = st.Id, AuthMethod = "system",
            Summary = $"Rebuilt {numbers.Count} proof record(s) for versions that went live without one ({string.Join(", ", numbers.Take(10))}); each is marked rebuilt after the fact." }, ct);
        await s.CommitAsync(ct);
        return new RebuildProofsResult(st.Key, numbers.Count, have, numbers);
    }
}

internal static class ProofLookup
{
    public static async Task<ProofRecord?> FindAsync(IStoreSession s, CallerContext caller, Site site, string reference, CancellationToken ct)
    {
        var r = reference.Trim();
        if (r.StartsWith("PR-", StringComparison.OrdinalIgnoreCase) && long.TryParse(r[3..], out var seq)) return await s.Proofs.GetBySeqAsync(site.Id, seq, ct);
        if (r.StartsWith("prf_", StringComparison.Ordinal)) return await s.Proofs.GetAsync(r, ct) is { } byId && byId.SiteId == site.Id ? byId : null;
        if (r.StartsWith("ver_", StringComparison.Ordinal))
        {
            var forVersion = await s.Proofs.GetLatestForVersionAsync(r, ct);
            return forVersion?.SiteId == site.Id ? forVersion : null;
        }
        var item = await Load.ItemAsync(s, caller, r, Permission.ReadProof, ct, site.Key);
        if (item.LiveVersionId is { } live && await s.Proofs.GetLatestForVersionAsync(live, ct) is { } current) return current;
        return (await s.Proofs.ListAsync(new ProofQuery(site.Id, ItemId: item.Id, Take: 1), ct)).FirstOrDefault();
    }
}

/// <summary>The checks verify_proof runs on one record. Returns the problem, or null when it is intact.</summary>
public static class ProofCheck
{
    public static string? One(ProofRecord r, ProofRecord? previous, IReadOnlyList<ProofKey> keys, bool checkLink = true)
    {
        if (ProofFormat.Hash(r.Body) != r.Hash) return "Its content doesn't match its hash: the record was changed after it was signed.";
        var key = keys.FirstOrDefault(k => k.Id == r.KeyId);
        if (key is null) return $"It names signing key {r.KeyId}, which this deployment doesn't have.";
        if (!ProofKeys.Verify(key, r.Body, r.Signature)) return $"Its signature doesn't verify with key {r.KeyId}.";
        JsonObject body;
        try { body = Json.ParseObject(r.Body); }
        catch (Exception) { return "Its content isn't valid JSON."; }
        if (body["chain"]?["seq"] is not JsonValue sv || !sv.TryGetValue<long>(out var seq) || seq != r.Seq)
            return "The number inside the record doesn't match its place in the chain.";
        if (body["signing"]?["key_id"]?.GetValue<string>() != r.KeyId) return "The key named inside the record isn't the key that signed it.";
        var prevHash = body["chain"]?["previous"]?["hash"]?.GetValue<string>();
        if (prevHash != r.PrevHash) return "The previous-record hash inside the record doesn't match the one stored with it.";
        if (!checkLink) return null;
        if (r.Seq == 1) return prevHash is null ? null : "It is the first record but names a previous one.";
        if (previous is null) return $"PR-{r.Seq - 1:0000}, the record before it, is missing.";
        if (previous.Hash != prevHash || ProofFormat.Hash(previous.Body) != prevHash)
            return $"Its link to {previous.Number} is broken: {previous.Number} isn't the record it was chained to.";
        return null;
    }
}
