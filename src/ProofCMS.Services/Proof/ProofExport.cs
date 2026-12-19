using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;

namespace ProofCMS.Services.Proof;

/// <summary>One file of an export: its path in the ZIP and its text.</summary>
public sealed record ProofExportFile(string Name, string Content);

/// <summary>What export_proofs returns: the files, named for the ZIP (or the one record's JSON), and what was exported.</summary>
public sealed record ProofExportResult(string Site, string Title, string FileName, string People, int Records, IReadOnlyList<ProofExportFile> Files);

/// <summary>
/// export_proofs: proof records for an auditor or an archive. One record (JSON, or the data for a print view), or a month, a date range
/// and optionally a section, as the files of a ZIP: one JSON file per record with the exact signed text, an index, the public keys and a
/// note on checking them offline. Names by default; an Admin can export ids in their place when the export leaves the company. The
/// signature covers the text with names, so an ids export carries a copy with ids, plus the hash and signature of the original, and says so.
/// Every export is written to the audit log.
/// </summary>
public sealed class ExportProofs(CmsContext ctx)
{
    public const int MaxRecords = 5000;

    public async Task<ProofExportResult> ExecuteAsync(CallerContext caller, string site, string? record = null, string? month = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null, string? section = null, string people = "names", string format = "zip",
        CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadProof, ct);
        var ids = people switch
        {
            "names" or "" => false,
            "ids" => true,
            _ => throw CmsException.Invalid($"Unknown people option '{people}'.", "Use names (the default) or ids."),
        };
        if (ids && !caller.Has(st.Id, Permission.ManageIdentity))
            throw CmsException.Forbidden("Only an Admin can export ids in place of names.", "Export with names, or ask a site Admin.");
        if (format is not ("zip" or "json" or "print")) throw CmsException.Invalid($"Unknown format '{format}'.", "Use zip, json (one record) or print (one record).");

        var keys = await s.Proofs.ListKeysAsync(ct);
        List<ProofRecord> rows;
        string title, fileName;
        if (record is not null)
        {
            var r = await ProofLookup.FindAsync(s, caller, st, record, ct) ?? throw CmsException.NotFound("Proof record", record, "list_proofs lists them.");
            rows = [r];
            title = r.Number;
            fileName = format == "zip" ? $"{st.Key}-{r.Number}.zip" : $"{r.Number}{(ids ? "-ids" : "")}.json";
        }
        else
        {
            if (format != "zip") throw CmsException.Invalid("Only one record exports as JSON or print.", "Name a record, or export a period as a ZIP.");
            if (month is not null)
            {
                if (!DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
                    throw CmsException.Invalid($"'{month}' isn't a month.", "Write it as 2026-12.");
                from = new DateTimeOffset(m.Year, m.Month, 1, 0, 0, 0, TimeSpan.Zero);
                to = from.Value.AddMonths(1);
                title = m.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            }
            else if (from is null && to is null) throw CmsException.Invalid("Pick what to export.", "Give a record, a month (2026-12), or from and to dates.");
            else title = $"{from?.ToString("yyyy-MM-dd") ?? "the start"} to {to?.ToString("yyyy-MM-dd") ?? "now"}";
            rows = [];
            long? before = null;
            while (rows.Count <= MaxRecords)
            {
                var page = await s.Proofs.ListAsync(new ProofQuery(st.Id, From: from, To: to, BeforeSeq: before, Take: 200), ct);
                rows.AddRange(page);
                if (page.Count < 200) break;
                before = page[^1].Seq;
            }
            if (rows.Count > MaxRecords) throw CmsException.Invalid($"More than {MaxRecords} records in {title}.", "Export a shorter period, or one section.");
            if (section is { Length: > 0 })
            {
                var prefix = section.TrimEnd('/');
                rows = rows.Where(r => PathOf(r) is { } p && (p == prefix || p.StartsWith(prefix + "/", StringComparison.Ordinal))).ToList();
                title += $", {prefix}";
            }
            rows.Reverse(); // oldest first, the order of the chain
            fileName = $"{st.Key}-proof-{(month ?? $"{from:yyyyMMdd}-{to:yyyyMMdd}")}{(section is { Length: > 0 } ? "-" + section.Trim('/').Replace('/', '-') : "")}{(ids ? "-ids" : "")}.zip";
        }

        var files = new List<ProofExportFile>();
        foreach (var r in rows) files.Add(new($"records/{r.Number}.json", RecordFile(r, ids)));
        if (format == "zip")
        {
            var used = rows.Select(r => r.KeyId).ToHashSet();
            var keyList = new JsonArray(keys.Where(k => used.Contains(k.Id)).Select(k => (JsonNode)new JsonObject
            {
                ["key_id"] = k.Id, ["algorithm"] = ProofFormat.Algorithm, ["curve"] = "P-256", ["public_key"] = k.PublicKey,
                ["created_at"] = k.CreatedAt.ToString("O"), ["retired_at"] = k.RetiredAt?.ToString("O"),
            }).ToArray());
            files.Add(new("keys.json", keyList.ToJsonString(ProofFormat.Write)));
            files.Add(new("index.csv", Index(rows, ids)));
            files.Add(new("README.txt", Readme(st, title, rows.Count, ids)));
        }

        var what = format switch
        {
            "print" => $"printed {title}",
            "json" => $"exported {title} as JSON",
            _ => $"exported proof records for {title} ({rows.Count}, ZIP)",
        };
        await Audit.WriteAsync(s, ctx, caller, "export_proofs", what + (ids ? " with ids in place of names" : ""), st.Id, ct: ct);
        await s.CommitAsync(ct);
        return new ProofExportResult(st.Key, title, fileName, ids ? "ids" : "names", rows.Count, files);
    }

    private static string? PathOf(ProofRecord r)
    {
        var body = Json.ParseObject(r.Body);
        return body["what_went_live"]?["path"]?.GetValue<string>() ?? body["item"]?["path"]?.GetValue<string>();
    }

    /// <summary>One record as a file: the exact signed text (or, for ids, a copy with ids), with what's needed to check it.</summary>
    internal static string RecordFile(ProofRecord r, bool ids)
    {
        var o = new JsonObject
        {
            ["record"] = r.Number,
            ["hash"] = r.Hash,
            ["previous_hash"] = r.PrevHash,
            ["key_id"] = r.KeyId,
            ["algorithm"] = ProofFormat.Algorithm,
            ["signature"] = r.Signature,
        };
        if (ids)
        {
            o["note"] = "People are shown by their ProofCMS ids. The hash and signature are of the original record, which has their names, so this copy can't be checked against them; ask the site for the record with names to check it.";
            o["record_with_ids"] = WithIds(Json.ParseObject(r.Body));
        }
        else
        {
            o["note"] = "signed_text is the record exactly as signed. Its SHA-256 is hash, and signature is ES256 (P-256, IEEE P1363, base64) over its UTF-8 bytes, checked with the key in keys.json or /.well-known/proofcms-proof-keys.";
            o["signed_text"] = r.Body;
        }
        return o.ToJsonString(ProofFormat.Write);
    }

    /// <summary>Every object that names a person by user_id gets the id in place of the name.</summary>
    public static JsonObject WithIds(JsonObject body)
    {
        void Walk(JsonNode? n)
        {
            if (n is JsonArray a) { foreach (var x in a) Walk(x); return; }
            if (n is not JsonObject o) return;
            if (o["user_id"]?.GetValue<string>() is { } id)
                foreach (var k in new[] { "name", "by" })
                    if (o.ContainsKey(k)) o[k] = id;
            foreach (var (_, v) in o.ToList()) Walk(v);
        }
        Walk(body);
        return body;
    }

    private static string Index(IEnumerable<ProofRecord> rows, bool ids)
    {
        var sb = new StringBuilder("record,recorded_at,kind,how_approved,title,address,version,people,hash,previous_hash,key_id,rebuilt\n");
        foreach (var r in rows)
        {
            var body = Json.ParseObject(r.Body);
            if (ids) body = WithIds(body);
            var live = body["what_went_live"] as JsonObject;
            var people = new List<string>();
            foreach (var a in body["decision"]?["approvals"] as JsonArray ?? []) if (a?["name"]?.GetValue<string>() is { } n) people.Add(n);
            if (body["decision"]?["published_by"]?["name"]?.GetValue<string>() is { } by && !people.Contains(by)) people.Add(by);
            if (body["what"]?["by"]?.GetValue<string>() is { } whatBy) people.Add(whatBy);
            sb.AppendJoin(',', new[]
            {
                r.Number, r.CreatedAt.ToString("O"), r.Kind, r.Approval ?? "", r.Title, live?["url"]?.GetValue<string>() ?? PathOf(r) ?? "",
                live?["version"]?.ToString() ?? "", string.Join("; ", people), r.Hash, r.PrevHash ?? "", r.KeyId, r.Rebuilt ? "yes" : "no",
            }.Select(Csv)).Append('\n');
        }
        return sb.ToString();
    }

    private static string Csv(string v)
    {
        // A cell that a spreadsheet would run as a formula is kept as text.
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    private static string Readme(Site st, string title, int count, bool ids) => $"""
        Proof records for {st.Name} ({st.Key}): {title}. {count} record{(count == 1 ? "" : "s")}, oldest first.

        records/   One file per record. {(ids
            ? "People are shown by their ProofCMS ids in record_with_ids. hash and signature are of the original record with names, so they can't be checked against this copy."
            : "signed_text is each record exactly as ProofCMS signed it.")}
        index.csv  One line per record: when, what kind, how it was approved, the page, the people, and its hash.
        keys.json  The public keys that signed these records (also at /.well-known/proofcms-proof-keys on the ProofCMS host).

        Checking a record without ProofCMS{(ids ? " (needs the export with names)" : "")}:
        1. SHA-256 of signed_text (UTF-8) is the record's hash.
        2. signature is ES256: ECDSA P-256 with SHA-256, IEEE P1363 format, base64, over the UTF-8 bytes of signed_text. Check it with the
           key in keys.json whose key_id matches.
        3. The chain: each record's previous_hash is the hash of the record before it on the site. A gap in the numbers, or a hash that
           doesn't match, means a record is missing or was changed. A period export starts mid-chain, so its first record links to one
           that isn't in this file.
        """;
}
