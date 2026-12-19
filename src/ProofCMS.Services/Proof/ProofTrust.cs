using System.Globalization;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;

namespace ProofCMS.Services.Proof;

public sealed record TrustWeek(string Week, DateTimeOffset From, int Auto, int People);
public sealed record TrustDisagreement(string Record, string? About, string Title, string? Note, string By, DateTimeOffset At);
public sealed record TrustWriter(string Who, bool Ai, int Count);

/// <summary>How far to trust the AI on a site: read from proof records (and the audit log for send-backs), never from the AI itself.</summary>
public sealed record TrustReport(string Site, int Days, DateTimeOffset From, int WentLive, int OnTheirOwn, int ByPeople, int SentBack,
    int SpotChecks, int Disagreed, double? DisagreeRate, IReadOnlyList<TrustWeek> Weeks, IReadOnlyList<TrustDisagreement> Disagreements,
    IReadOnlyList<TrustWriter> Writers, string Summary);

/// <summary>proof_trust: the numbers behind "how far to trust the AI", from a site's proof records over the last N days.</summary>
public sealed class ProofTrust(CmsContext ctx)
{
    public async Task<TrustReport> ExecuteAsync(CallerContext caller, string site, int days = 30, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 7, 365);
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadProof, ct);
        var now = ctx.Clock.UtcNow;
        var from = now.AddDays(-days);

        var records = new List<ProofRecord>();
        long? before = null;
        while (true)
        {
            var page = await s.Proofs.ListAsync(new ProofQuery(st.Id, From: from, BeforeSeq: before, Take: 500), ct);
            records.AddRange(page);
            if (page.Count < 500) break;
            before = page[^1].Seq;
        }

        var live = records.Where(r => r.Kind is ProofRecorder.Published or ProofRecorder.RolledBack && !r.Rebuilt).ToList();
        var spots = records.Where(r => r.Kind == ProofRecorder.SpotCheck).Select(r => (Record: r, Body: Json.ParseObject(r.Body))).ToList();
        var disagreed = spots.Where(x => x.Body["what"]?["verdict"]?.GetValue<string>() == "disagree").ToList();
        var sentBack = (await s.Audit.QueryAsync(new AuditQuery(SiteId: st.Id, Take: 5000), ct)).Count(a => a.Action == "reject" && a.At >= from);

        // Weeks start on Monday; the oldest partial week is included so the bars add up to the totals.
        var weeks = new List<TrustWeek>();
        var start = Monday(from);
        for (var w = start; w <= now; w = w.AddDays(7))
        {
            var inWeek = live.Where(r => r.CreatedAt >= w && r.CreatedAt < w.AddDays(7)).ToList();
            weeks.Add(new TrustWeek($"{w:MMM d}", w, inWeek.Count(r => r.Approval == "auto"), inWeek.Count(r => r.Approval != "auto")));
        }

        var titles = new Dictionary<string, string>();
        foreach (var r in records.Where(r => r.Kind is ProofRecorder.Published or ProofRecorder.RolledBack)) titles[r.Id] = r.Title;
        var list = new List<TrustDisagreement>();
        foreach (var (r, body) in disagreed.OrderByDescending(x => x.Record.Seq).Take(20))
        {
            var aboutId = body["about"]?["record_id"]?.GetValue<string>();
            var title = aboutId is not null && titles.TryGetValue(aboutId, out var t) ? t
                : aboutId is not null && await s.Proofs.GetAsync(aboutId, ct) is { } a ? a.Title : r.Title;
            list.Add(new TrustDisagreement(r.Number, body["about"]?["record"]?.GetValue<string>(), title, body["what"]?["note"]?.GetValue<string>(),
                body["what"]?["by"]?.GetValue<string>() ?? "someone", r.CreatedAt));
        }

        // Who wrote what went live: an AI client when one was used, otherwise the person.
        var writers = new Dictionary<(string, bool), int>();
        foreach (var r in live)
        {
            var body = Json.ParseObject(r.Body);
            var seen = new HashSet<(string, bool)>();
            foreach (var w in (body["who_wrote_it"]?["writers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var client = w["ai_client"]?.GetValue<string>();
                var key = IsAiClient(client) ? (client!, true) : (w["name"]?.GetValue<string>() ?? "Someone", false);
                if (seen.Add(key)) writers[key] = writers.GetValueOrDefault(key) + 1;
            }
        }

        var onOwn = live.Count(r => r.Approval == "auto");
        var rate = spots.Count == 0 ? (double?)null : Math.Round(100.0 * disagreed.Count / spots.Count, 1);
        var summary = live.Count == 0
            ? $"Nothing went live on {st.Key} in the last {days} days."
            : $"{live.Count} change{(live.Count == 1 ? "" : "s")} went live in the last {days} days; {onOwn} published on their own ({Math.Round(100.0 * onOwn / live.Count)}%)." +
              (spots.Count == 0 ? " No spot checks yet." : $" People disagreed with the AI in {disagreed.Count} of {spots.Count} spot checks.");
        return new TrustReport(st.Key, days, from, live.Count, onOwn, live.Count - onOwn, sentBack, spots.Count, disagreed.Count, rate, weeks, list,
            writers.OrderByDescending(kv => kv.Value).Select(kv => new TrustWriter(kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList(), summary);
    }

    /// <summary>The names AI clients and the review agent use. Studio, the CLI and seed scripts are how people work, not AI.</summary>
    private static bool IsAiClient(string? client) =>
        client is { Length: > 0 } c && !c.Equals("Studio", StringComparison.OrdinalIgnoreCase) && !c.Equals("bootstrap", StringComparison.OrdinalIgnoreCase)
        && !c.Equals("browser", StringComparison.OrdinalIgnoreCase) && !c.Equals("scheduler", StringComparison.OrdinalIgnoreCase) && !c.Equals("test", StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset Monday(DateTimeOffset t)
    {
        var d = new DateTimeOffset(t.Date, TimeSpan.Zero);
        var diff = ((int)d.DayOfWeek + 6) % 7;
        return d.AddDays(-diff);
    }
}
