using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Schema;

namespace ProofCMS.Services.Library;

// ------------------------------------------------------------------------------------------------------------------
// Studio's Media and Forms screens: every image and file with where it's used and whether its alt text is written, and
// every form with how many people sent it. Read-only; uploads go through upload_media, answers through list_form_submissions.
// ------------------------------------------------------------------------------------------------------------------

/// <param name="PreviewUrl">Where Studio can show the file: the public URL, or a short-lived signed link to the uploaded original.</param>
public sealed record MediaEntry(string ItemId, string Path, string Name, string Schema, string State, string? Alt, bool AltMissing, string? Url,
    int? Width, int? Height, int UsedOnCount, IReadOnlyList<string> UsedOn, string? PreviewUrl = null);

public sealed record MediaLibraryView(string Site, IReadOnlyList<MediaEntry> Media, int AltMissing, string Summary);

/// <summary>media_library: every image and file on a site, where it's used, and whether its alt text is written.</summary>
public sealed class MediaLibrary(CmsContext ctx)
{
    public async Task<MediaLibraryView> ExecuteAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadDrafts, ct);
        var all = await s.Items.ListDescendantsAsync(st.Id, "", ct);
        var byId = all.ToDictionary(i => i.Id);
        var schemaKeys = new Dictionary<string, string>();
        var list = new List<MediaEntry>();
        foreach (var item in all.Where(i => i.Kind == ItemKind.Media && i.ArchivedAt is null).OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            var v = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
            if (v is null) continue;
            var f = Json.ParseObject(v.Fields);
            var schema = item.SchemaId is null ? "" : schemaKeys.TryGetValue(item.SchemaId, out var k) ? k
                : schemaKeys[item.SchemaId] = (await s.Schemas.GetAsync(item.SchemaId, ct))?.Key ?? "";
            var alt = f["alt"] is JsonValue a && a.TryGetValue<string>(out var at) && at.Trim().Length > 0 ? at.Trim() : null;
            var isImage = schema.Equals("Image", StringComparison.OrdinalIgnoreCase) || f.ContainsKey("width") || f.ContainsKey("alt");
            // Where it's used: the live pages and shared items that point at it now.
            var users = (await s.References.ListToItemAsync(item.Id, ct))
                .Where(r => byId.TryGetValue(r.FromItemId, out var from) && from.LiveVersionId == r.FromVersionId)
                .Select(r => byId[r.FromItemId].Name).Distinct().ToList();
            var raw = f["url"] is JsonValue u && u.TryGetValue<string>(out var us) ? us : null;
            var url = raw is not null && (raw.StartsWith("https://") || raw.StartsWith("http://")) ? raw : null;
            var preview = url ?? (MediaRef.TryParse(raw, out var file) ? ctx.Preview.MediaUrlFor(st.Key, file, ctx.Clock.UtcNow) : null);
            list.Add(new MediaEntry(item.Id, item.Path, item.Name, schema, item.LiveVersionId == v.Id ? "live" : Shape.State(v.State), alt, isImage && alt is null, url,
                f["width"] is JsonValue w && w.TryGetValue<int>(out var wi) ? wi : null, f["height"] is JsonValue h && h.TryGetValue<int>(out var hi) ? hi : null,
                users.Count, users.Take(5).ToList(), preview));
        }
        var missing = list.Count(m => m.AltMissing);
        var summary = list.Count == 0 ? "No images or files on this site yet."
            : (list.Count == 1 ? "1 image or file" : $"{list.Count} images and files") +
              (missing == 0 ? "; every image has alt text." : $"; {missing} image{(missing == 1 ? " has" : "s have")} no alt text, so screen reader users get nothing there.");
        return new MediaLibraryView(st.Key, list, missing, summary);
    }
}

public sealed record FormEntry(string ItemId, string? BlockId, string Title, string Path, string Where, bool Live, int? ThisWeek, int? Total);

public sealed record FormsView(string Site, IReadOnlyList<FormEntry> Forms, bool CanReadEntries, string Summary);

/// <summary>forms_overview: every form on a site (shared Form items and Form blocks on pages) and, for those who may read answers, how many came in.</summary>
public sealed class FormsOverview(CmsContext ctx)
{
    public async Task<FormsView> ExecuteAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadDrafts, ct);
        var canRead = caller.Has(st.Id, Permission.ReadFormSubmissions);
        var formKeys = new HashSet<string>(StringComparer.Ordinal);
        var keyById = new Dictionary<string, string>();
        foreach (var sc in await s.Schemas.ListAsync(st.Id, null, ct))
        {
            keyById[sc.Id] = sc.Key;
            var sv = sc.CurrentVersionId is null ? null : await s.Schemas.GetVersionAsync(sc.CurrentVersionId, ct);
            if (sv is not null && Forms.IsForm(SchemaDocument.Parse(sv.Json))) formKeys.Add(sc.Key);
        }
        var now = ctx.Clock.UtcNow;
        var forms = new List<FormEntry>();
        foreach (var item in (await s.Items.ListDescendantsAsync(st.Id, "", ct)).Where(i => i.ArchivedAt is null).OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            var v = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
            if (v is null) continue;
            var fields = Json.ParseObject(v.Fields);
            if (item.Kind == ItemKind.Content && item.SchemaId is not null && keyById.TryGetValue(item.SchemaId, out var key) && formKeys.Contains(key))
                forms.Add(await EntryAsync(s, st, item, null, Str(fields, "title") ?? item.Name, item.Path, "Shared form", canRead, now, ct));
            else if (item.Kind == ItemKind.Page && fields["zones"] is JsonObject zones)
                foreach (var (zone, blocks) in zones)
                    foreach (var b in (blocks as JsonArray ?? []).OfType<JsonObject>())
                        if (b["type"]?.ToString() is { } t && formKeys.Contains(t) && b["id"]?.ToString() is { } bid)
                            forms.Add(await EntryAsync(s, st, item, bid, Str(b["inline"] as JsonObject, "title") ?? $"Form on {item.Name}", item.Path, $"On {item.Name}, {zone}",
                                canRead, now, ct));
        }
        if (canRead && forms.Count > 0)
            await Audit.WriteAsync(s, ctx, caller, "forms_overview", $"Counted form answers for {forms.Count} form(s).", st.Id, ct: ct);
        await s.CommitAsync(ct);
        var week = forms.Sum(f => f.ThisWeek ?? 0);
        var summary = forms.Count == 0 ? "No forms on this site yet."
            : $"{forms.Count} form{(forms.Count == 1 ? "" : "s")}" + (canRead ? $"; {week} answer{(week == 1 ? "" : "s")} in the last 7 days." : ". Answers are personal data, so only Approvers and Admins can read them.");
        return new FormsView(st.Key, forms, canRead, summary);
    }

    private static async Task<FormEntry> EntryAsync(IStoreSession s, Site st, Item item, string? blockId, string title, string path, string where, bool canRead,
        DateTimeOffset now, CancellationToken ct)
    {
        int? week = null, total = null;
        if (canRead)
        {
            var rows = await s.FormSubmissions.QueryAsync(new FormSubmissionQuery(st.Id, item.Id, blockId, null, 500), ct);
            total = rows.Count;
            week = rows.Count(r => r.CreatedAt >= now.AddDays(-7));
        }
        return new FormEntry(item.Id, blockId, title, path, where, item.LiveVersionId is not null, week, total);
    }

    private static string? Str(JsonObject? o, string k) => o?[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
