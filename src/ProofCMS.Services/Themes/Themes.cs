using System.Diagnostics;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using ProofCMS.Repository;
using ProofCMS.Services.Review;

namespace ProofCMS.Services.Themes;

public sealed record ThemeVersionInfo(string Id, int Version, string Hash, string? Description, string? Extends, int Templates, int Assets,
    string CreatedBy, DateTimeOffset CreatedAt);
public sealed record SiteThemeInfo(string Name, IReadOnlyList<ThemeVersionInfo> Versions);
public sealed record BuiltInThemeInfo(string Name, string? Description, IReadOnlyList<string> Components);
public sealed record ActiveTheme(string Name, int? Version, bool BuiltIn, string Note);
public sealed record ThemeList(ActiveTheme Active, IReadOnlyList<BuiltInThemeInfo> BuiltIn, IReadOnlyList<SiteThemeInfo> Site);
public sealed record ThemeUpload(string Name, int Version, string Id, string Hash, bool Unchanged, ThemeCheck Check, string Next);
public sealed record ThemePreview(string Name, int Version, string Page, string Url, DateTimeOffset ExpiresAt, string Note);
public sealed record ThemeActivation(string Name, int? Version, string? Previous, PublishOutcome? Publish);

/// <summary>
/// manage_themes: a site's own themes, stored in the database. Upload checks and stores a new version (nothing changes on the
/// site); preview renders any page with it through a signed link; activate switches the site to it and republishes every page.
/// Developers and Admins of the site only, because a theme can carry scripts that run on the public site.
/// </summary>
public sealed class ManageThemes(CmsContext ctx)
{
    private static void RequireThemeRole(CallerContext caller, Site site)
    {
        if (!caller.Has(site.Id, Permission.ManageComponents) && !caller.Has(site.Id, Permission.ManageSites))
            throw CmsException.Forbidden("Themes need the Developer or Admin role on this site.", "Ask an Admin to add you to the site's Developers group.");
    }

    private async Task<Site> SiteAsync(IStoreSession s, CallerContext caller, string site, CancellationToken ct)
    {
        var st = await Load.SiteAsync(s, site, ct);
        RequireThemeRole(caller, st);
        return st;
    }

    public async Task<ThemeList> ListAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await SiteAsync(s, caller, site, ct);
        var (name, version) = SiteThemes.Selection(Json.ParseObject(st.Settings));
        var rows = await s.Themes.ListAsync(st.Id, ct);
        ActiveTheme active;
        if (name is null) active = new(ThemeLibrary.DefaultName, null, true, "No theme is set, so the site uses the default theme.");
        else if (ThemeLibrary.IsBuiltIn(name)) active = new(name, null, true, "Built-in theme.");
        else if (rows.FirstOrDefault(r => r.Name == name && (version is null || r.Version == version)) is { } row)
            active = new(name, row.Version, false, version is null ? "The site's settings pin no version, so it uses the latest." : "Site theme.");
        else active = new(ThemeLibrary.DefaultName, null, true, $"The settings name '{name}', which isn't a theme here, so the site uses the default theme.");

        var builtIn = ThemeLibrary.Names.Select(n => ThemeLibrary.Find(n)!)
            .Select(t => new BuiltInThemeInfo(t.Name, t.Description, t.Components.Order(StringComparer.Ordinal).ToList())).ToList();
        var own = rows.GroupBy(r => r.Name).Select(g => new SiteThemeInfo(g.Key, g.OrderByDescending(r => r.Version).Select(Info).ToList())).ToList();
        return new ThemeList(active, builtIn, own);
    }

    /// <summary>Checks a theme's files without storing anything.</summary>
    public async Task<ThemeCheck> ValidateAsync(CallerContext caller, string site, IReadOnlyDictionary<string, string> files, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await SiteAsync(s, caller, site, ct);
        var normalized = Normalize(files);
        return ThemeFiles.Check(normalized, await ParentResolverAsync(s, st, normalized, ct));
    }

    /// <summary>Checks and stores the files as the theme's next version. Uploading the same files again changes nothing.</summary>
    public async Task<WriteResult<ThemeUpload>> UploadAsync(CallerContext caller, string site, IReadOnlyDictionary<string, string> files, WriteOptions opts,
        CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await SiteAsync(s, caller, site, ct);
        var (summary, upload) = await UploadCoreAsync(s, caller, st, files, "manage_themes", ct);
        if (!opts.DryRun && !upload.Unchanged) await s.CommitAsync(ct);
        return new WriteResult<ThemeUpload>(summary, opts.DryRun, upload);
    }

    /// <summary>The upload inside a session the caller commits (packages add their theme layer in the install's transaction).</summary>
    internal async Task<(string Summary, ThemeUpload Upload)> UploadCoreAsync(IStoreSession s, CallerContext caller, Site st,
        IReadOnlyDictionary<string, string> files, string auditAction, CancellationToken ct)
    {
        RequireThemeRole(caller, st);
        var normalized = Normalize(files);
        var resolveParent = await ParentResolverAsync(s, st, normalized, ct);
        var check = ThemeFiles.Check(normalized, resolveParent);
        if (!check.Ok) throw CmsException.Invalid("The theme has problems, so it wasn't uploaded.", "Fix the listed problems and upload again.", check.Problems);

        var hash = Theme.ContentHash(normalized);
        var latest = await s.Themes.FindAsync(st.Id, check.Name!, null, ct);
        if (latest?.Hash == hash)
            return ($"Theme '{latest.Name}' version {latest.Version} already has these files; nothing changed.",
                new ThemeUpload(latest.Name, latest.Version, latest.Id, hash, true, check, NextStep(st, latest.Name)));

        var row = new SiteTheme
        {
            SiteId = st.Id, Name = check.Name!, Version = (latest?.Version ?? 0) + 1, Description = check.Description, Extends = check.Extends,
            Hash = hash, Files = new JsonObject(normalized.OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => KeyValuePair.Create(f.Key, (JsonNode?)JsonValue.Create(f.Value)))).ToJsonString(),
            CreatedBy = caller.UserId, CreatedAt = ctx.Clock.UtcNow,
        };
        // Load it once here, so a theme that checks out but can't render is refused now rather than at publish.
        try { Theme.Load(normalized, resolveParent, row.Id); }
        catch (InvalidOperationException e) { throw CmsException.Invalid($"The theme can't be loaded: {e.Message}"); }

        await s.Themes.AddAsync(row, ct);
        var summary = $"Uploaded theme '{row.Name}' version {row.Version} ({check.Templates.Count} template(s), {check.Assets.Count} asset(s)). " +
                      "The site doesn't use it until it is activated.";
        await Audit.WriteAsync(s, ctx, caller, auditAction, summary, st.Id, ct: ct);
        return (summary, new ThemeUpload(row.Name, row.Version, row.Id, hash, false, check, NextStep(st, row.Name)));
    }

    /// <summary>A signed link that renders one page (its latest draft) with a theme version, before the site switches to it.</summary>
    public async Task<ThemePreview> PreviewAsync(CallerContext caller, string site, string name, int? version, string page, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await SiteAsync(s, caller, site, ct);
        var row = await FindAsync(s, st, name, version, ct);
        var (item, v) = await Load.TargetAsync(s, caller, page, Permission.ReadDrafts, i => i.LatestVersionId, ct, st.Key);
        if (item.SiteId != st.Id) throw CmsException.Invalid($"{page} is not on {st.Key}.", "Pick a page on the same site as the theme.");
        var now = ctx.Clock.UtcNow;
        return new ThemePreview(row.Name, row.Version, Paths.TreePathToUrl(item.Path) ?? item.Path, ctx.Preview.ThemePreviewUrlFor(v.Id, row.Id, now),
            now.Add(ctx.Options.PreviewLifetime), "Signed link, valid for 30 minutes. The page shows its latest draft; the live site is unchanged.");
    }

    /// <summary>
    /// Switches the site to a theme (a site theme at a version, default its latest, or a built-in one) and republishes every live page
    /// and item so the whole site changes at once. With dry_run it only says what would change.
    /// </summary>
    public async Task<WriteResult<ThemeActivation>> ActivateAsync(CallerContext caller, string site, string name, int? version, WriteOptions opts,
        CancellationToken ct = default)
    {
        Site st;
        int? pinned;
        string summary;
        string? previous;
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            st = await SiteAsync(s, caller, site, ct);
            var settings = Json.ParseObject(st.Settings);
            var (oldName, oldVersion) = SiteThemes.Selection(settings);
            previous = oldName is null ? null : oldVersion is null ? oldName : $"{oldName} v{oldVersion}";
            if (ThemeLibrary.IsBuiltIn(name))
            {
                if (version is not null) throw CmsException.Invalid($"'{name}' is a built-in theme; it has no versions.", "Leave version out.");
                pinned = null;
            }
            else pinned = (await FindAsync(s, st, name, version, ct)).Version;

            var label = pinned is null ? $"'{name}'" : $"'{name}' version {pinned}";
            var pages = (await s.Versions.ListLiveAsync(st.Id, ItemKind.Page, ct)).Count;
            summary = $"Switched {st.Key} to theme {label}" + (previous is null ? "" : $" (was {previous})") +
                      (opts.DryRun ? $". Activating republishes the site: {pages} live page(s) get the new look." : ".");
            if (!opts.DryRun) ctx.RequireStepUp(caller, "manage_themes");

            var theme = settings["theme"] as JsonObject ?? new JsonObject();
            theme["name"] = name;
            if (pinned is null) theme.Remove("version"); else theme["version"] = pinned;
            settings["theme"] = theme;
            st.Settings = settings.ToJsonString();
            await s.Sites.UpdateAsync(st, ct);
            await Audit.WriteAsync(s, ctx, caller, "manage_themes", summary, st.Id, ct: ct);
            if (opts.DryRun) return new WriteResult<ThemeActivation>(summary, true, new ThemeActivation(name, pinned, previous, null));
            await s.CommitAsync(ct);
        }

        var sw = Stopwatch.StartNew();
        var job = await ctx.Publisher.PublishAsync(new PublishRequest(st.Id, [], true, caller.UserId), ct);
        var labels = new[] { $"{st.Key} (full rebuild, new theme)" };
        var outcome = PublishFlow.Outcome(job, labels, sw);
        return new WriteResult<ThemeActivation>($"{summary} {outcome.Summary}", false, new ThemeActivation(name, pinned, previous, outcome));
    }

    /// <summary>A theme asset for signed preview links: a site theme version by id, or a built-in theme (builtin-{name}).</summary>
    public async Task<(byte[] Bytes, string ContentType)?> AssetAsync(string themeId, string path, CancellationToken ct = default)
    {
        if (!ThemeFiles.IsAssetPath(path)) return null;
        Theme? theme;
        if (themeId.StartsWith("builtin-", StringComparison.Ordinal)) theme = ThemeLibrary.Find(themeId["builtin-".Length..]);
        else
        {
            await using var s = await ctx.Store.OpenAsync(ct);
            theme = await s.Themes.GetAsync(themeId, ct) is { } row ? await SiteThemes.LoadAsync(s, row, ct) : null;
        }
        return theme?.AssetBytes(path) is { } bytes ? (bytes, ThemeFiles.ContentType(path)) : null;
    }

    /// <summary>
    /// Finds the parent a theme's files name: a built-in theme, or one of the site's own themes at its latest version (with the themes
    /// under it), so a package's theme layer can extend the layer of a package it needs.
    /// </summary>
    private static async Task<Func<string, Theme?>> ParentResolverAsync(IStoreSession s, Site st, IReadOnlyDictionary<string, string> files, CancellationToken ct)
    {
        var (name, extends) = ThemeFiles.Manifest(files);
        if (name is null || extends is null || extends == name) return ThemeLibrary.Find;
        try { return SiteThemes.Resolver(await SiteThemes.ParentAsync(s, st.Id, name, extends, ct)); }
        catch (InvalidOperationException e) { throw CmsException.Invalid($"The theme can't be loaded: {e.Message}", "Point extends at a theme that doesn't extend this one."); }
    }

    private static async Task<SiteTheme> FindAsync(IStoreSession s, Site site, string name, int? version, CancellationToken ct) =>
        await s.Themes.FindAsync(site.Id, name, version, ct)
        ?? throw CmsException.NotFound("Theme", version is null ? name : $"{name} version {version}", "manage_themes action=list shows the site's themes.");

    private static Dictionary<string, string> Normalize(IReadOnlyDictionary<string, string> files) =>
        files.ToDictionary(f => f.Key.Replace('\\', '/').TrimStart('/'), f => f.Value, StringComparer.Ordinal);

    private static string NextStep(Site site, string name) =>
        $"Preview a page with manage_themes action=preview (site {site.Key}, name {name}, page), then action=activate to switch the site.";

    private static ThemeVersionInfo Info(SiteTheme r)
    {
        var files = SiteThemes.Files(r);
        return new ThemeVersionInfo(r.Id, r.Version, r.Hash, r.Description, r.Extends,
            files.Keys.Count(k => k.EndsWith(".liquid", StringComparison.Ordinal)), files.Keys.Count(k => k.StartsWith(ThemeFiles.AssetFolder, StringComparison.Ordinal)),
            r.CreatedBy, r.CreatedAt);
    }
}
