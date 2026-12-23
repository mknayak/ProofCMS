using System.Text.Json;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// What happens to an import after it ran: list and read batches, submit their drafts in the order their links need, and
// undo them. Each works from the batch's stored report, so it needs only the batch id.
// ------------------------------------------------------------------------------------------------------------------

/// <summary>A batch in a list: what it was, when, and where it stands.</summary>
public sealed record ImportBatchSummary(string BatchId, string Name, string? Source, string Status, DateTimeOffset At, string Summary, int Created);

public sealed class ImportBatches(CmsContext ctx)
{
    public async Task<IReadOnlyList<ImportBatchSummary>> ListAsync(CallerContext caller, string siteKey, int take = 20, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, siteKey, Permission.ReadDrafts, ct);
        return (await s.Imports.ListAsync(site.Id, Math.Clamp(take, 1, 100), ct)).Select(b =>
        {
            var r = ImportReport.FromJson(b.Report);
            return new ImportBatchSummary(b.Id, b.Name, b.Source, b.Status, b.CreatedAt, r.Summary(), r.Count("created"));
        }).ToList();
    }

    /// <summary>The import's report, as stored.</summary>
    public async Task<ImportReport> GetAsync(CallerContext caller, string batchId, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var (_, _, report) = await LoadAsync(s, caller, batchId, Permission.ReadDrafts, ct);
        return report;
    }

    internal static async Task<(ImportBatch Batch, Site Site, ImportReport Report)> LoadAsync(IStoreSession s, CallerContext caller, string batchId,
        Permission p, CancellationToken ct)
    {
        var batch = await s.Imports.GetAsync(batchId, ct)
            ?? throw CmsException.NotFound("Import", batchId, "import_package with action list shows a site's imports.");
        var site = await Load.SiteAsync(s, caller, batch.SiteId, p, ct);
        return (batch, site, ImportReport.FromJson(batch.Report));
    }
}

/// <summary>
/// Takes an import back: archives the items it created that nobody has published or changed since, and frees their URLs so
/// the import can run again. Anything published, edited, or linked from content added later stays, and the report says why.
/// </summary>
public sealed class ImportUndo(CmsContext ctx)
{
    public async Task<ImportReport> ExecuteAsync(CallerContext caller, string batchId, bool dryRun, bool force = false, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var (batch, site, imported) = await ImportBatches.LoadAsync(s, caller, batchId, Permission.EditContent, ct);
        var report = new ImportReport { BatchId = batch.Id, Name = imported.Name, Action = "undo", DryRun = dryRun, At = ctx.Clock.UtcNow, Source = imported.Source, Site = site.Key };
        var created = imported.Entries.Where(e => e.Outcome == "created" && e.ItemId is not null).ToList();

        // Last made first: posts before the images and series they point at, child pages before their parents. An item that
        // something else from the batch still links to or sits under waits for the next pass, until a pass removes nothing.
        var waiting = new List<(ImportEntry Entry, ImportEntry Source, Item Item, ItemVersion? Latest)>();
        foreach (var e in Enumerable.Reverse(created))
        {
            var entry = new ImportEntry { Key = e.Key, Kind = e.Kind, Schema = e.Schema, Title = e.Title, Url = e.Url, Path = e.Path, ItemId = e.ItemId, SourceId = e.SourceId, SourceStatus = e.SourceStatus };
            report.Entries.Add(entry);
            var item = await s.Items.GetAsync(e.ItemId!, ct);
            if (item is null || item.SiteId != site.Id) { Keep(entry, "it isn't on this site"); continue; }
            if (item.ArchivedAt is not null) { Keep(entry, "it was already removed"); continue; }
            if (item.LiveVersionId is not null) { Keep(entry, "it has been published since the import"); continue; }
            var latest = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
            if (!force && (latest is null || latest.VersionNo != 1 || latest.State != VersionState.Draft || latest.ContentHash != e.ContentHash))
            {
                Keep(entry, "someone has changed or submitted it since the import (undo with force removes it anyway)");
                continue;
            }
            waiting.Add((entry, e, item, latest));
        }

        for (var progress = true; progress && waiting.Count > 0;)
        {
            progress = false;
            foreach (var w in waiting.ToList())
            {
                if (await LinkedFromAsync(s, w.Item, ct) is not null) continue;
                var children = await s.Items.ListChildrenAsync(site.Id, w.Item.Id, 0, 50, ct);
                if (children.Any(c => c.ArchivedAt is null)) continue;

                foreach (var r in await s.Routes.ListForItemAsync(w.Item.Id, ct))
                    if (r.Kind == RouteKind.Canonical) await s.Routes.DeleteAsync(site.Id, r.Locale, r.Path, ct);
                w.Item.ArchivedAt = ctx.Clock.UtcNow;
                w.Item.Path = $"/archive/{imported.BatchId}/{w.Item.Id}";
                await s.Items.UpdateAsync(w.Item, ct);
                if (w.Latest is not null)
                    await s.Outbox.EnqueueAsync(OutboxKinds.VersionSaved, JsonSerializer.Serialize(new { version_id = w.Latest.Id, item_id = w.Item.Id, site_id = site.Id }), ct);
                await Audit.WriteAsync(s, ctx, caller, "import_undo", $"Removed imported draft {w.Source.Url ?? w.Source.Path} (batch {imported.BatchId}).", site.Id, w.Item.Id, ct: ct);
                w.Entry.Outcome = dryRun ? "would_remove" : "removed";
                waiting.Remove(w);
                progress = true;
            }
        }
        foreach (var w in waiting)
        {
            var from = await LinkedFromAsync(s, w.Item, ct);
            var child = (await s.Items.ListChildrenAsync(site.Id, w.Item.Id, 0, 50, ct)).FirstOrDefault(c => c.ArchivedAt is null);
            Keep(w.Entry, from is not null ? $"{from} links to it" : $"{child?.Path} sits under it");
        }
        if (!dryRun)
        {
            batch.Status = report.Count("kept") == 0 ? "undone" : "partly undone";
            batch.UpdatedAt = ctx.Clock.UtcNow;
            await s.Imports.UpdateAsync(batch, ct);
            await Audit.WriteAsync(s, ctx, caller, "import_undo", report.Summary(), site.Id, ct: ct);
            await s.CommitAsync(ct);
        }
        return report;
    }

    private static void Keep(ImportEntry entry, string why)
    {
        entry.Outcome = "kept";
        entry.Notes.Add(why);
    }

    /// <summary>The path of a current page or item that links to this one, if any.</summary>
    private static async Task<string?> LinkedFromAsync(IStoreSession s, Item item, CancellationToken ct)
    {
        foreach (var r in await s.References.ListToItemAsync(item.Id, ct))
        {
            if (r.FromItemId == item.Id) continue;
            var from = await s.Items.GetAsync(r.FromItemId, ct);
            if (from is null || from.ArchivedAt is not null) continue;
            if (r.FromVersionId == from.LatestVersionId || r.FromVersionId == from.LiveVersionId) return from.Path;
        }
        return null;
    }
}

/// <summary>
/// Submits an import's drafts in the order they were made, which puts everything an item links to before it. On a Lite site each one
/// publishes as it is submitted; on a Proof site each goes into review or to an Approver, who approves them in the same order (a page
/// can't go live before what it links to). With onlyPublishedBefore it submits only what was live on the old site.
/// </summary>
public sealed class ImportSubmit(CmsContext ctx)
{
    public async Task<ImportReport> ExecuteAsync(CallerContext caller, string batchId, string? note = null, bool onlyPublishedBefore = false,
        CancellationToken ct = default)
    {
        ImportBatch batch;
        ImportReport imported;
        string siteKey;
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            (batch, var site, imported) = await ImportBatches.LoadAsync(s, caller, batchId, Permission.SubmitForApproval, ct);
            siteKey = site.Key;
        }
        var report = new ImportReport { BatchId = batch.Id, Name = imported.Name, Action = "submit", At = ctx.Clock.UtcNow, Source = imported.Source, Site = siteKey };
        var ordered = imported.Entries.Where(e => e.Outcome == "created" && e.ItemId is not null).ToList();
        // What was a draft on the old site stays a draft. An item that links to one of those can't go live yet; the report says which.
        if (onlyPublishedBefore)
            ordered = ordered.Where(e => e.SourceStatus is null || e.SourceStatus.Equals("published", StringComparison.OrdinalIgnoreCase)).ToList();
        var submit = new Authoring.SubmitForApproval(ctx);
        foreach (var e in ordered)
        {
            var entry = new ImportEntry { Key = e.Key, Kind = e.Kind, Schema = e.Schema, Title = e.Title, Url = e.Url, Path = e.Path, ItemId = e.ItemId, SourceStatus = e.SourceStatus };
            report.Entries.Add(entry);
            try
            {
                var result = await submit.ExecuteAsync(caller, new Authoring.SubmitInput(e.ItemId!, note ?? $"Imported from {imported.Source ?? "another site"} (batch {batch.Id})."),
                    WriteOptions.Default, ct);
                entry.Outcome = result.Summary.StartsWith("Published", StringComparison.Ordinal) ? "published" : "submitted";
                if (result.Summary.Contains("failed", StringComparison.OrdinalIgnoreCase)) entry.Notes.Add(result.Summary);
            }
            catch (CmsException x) when (x.Code == ErrorCode.Conflict)
            {
                entry.Outcome = "kept";
                entry.Notes.Add("it isn't a draft any more, so it was left as it is");
            }
            catch (CmsException x)
            {
                entry.Outcome = "failed";
                entry.Notes.Add(x.Message);
                entry.Notes.AddRange(x.Details.Take(5));
            }
        }
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            if (await s.Imports.GetAsync(batch.Id, ct) is { } b && b.Status == "imported")
            {
                b.Status = "submitted";
                b.UpdatedAt = ctx.Clock.UtcNow;
                await s.Imports.UpdateAsync(b, ct);
                await s.CommitAsync(ct);
            }
        }
        return report;
    }
}
