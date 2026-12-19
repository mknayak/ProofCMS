using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Schema;
using ProofCMS.Services.Schemas;
using ProofCMS.Services.Themes;

namespace ProofCMS.Services.Packages;

public sealed record PackageStep(string Kind, string Key, string Change, bool Breaking = false, IReadOnlyList<string>? Changes = null, int Items = 0);
public sealed record PackageResult(string Name, string Version, string? From, string Action, IReadOnlyList<PackageStep> Steps, IReadOnlyList<string> Warnings);
public sealed record InstalledPackage(string Name, string Version, string Status, string Source, IReadOnlyList<string> Schemas, IReadOnlyList<string> Prompts,
    string? Theme, string InstalledBy, DateTimeOffset InstalledAt, DateTimeOffset UpdatedAt);
public sealed record AvailablePackage(string Name, string Version, string? Description, IReadOnlyList<string> Schemas, string? Installed, bool UpgradeAvailable);
public sealed record PackageList(IReadOnlyList<InstalledPackage> Installed, IReadOnlyList<AvailablePackage> BuiltIn);

/// <summary>
/// manage_packages: content packages (schemas, prompts and a theme layer shipped together as data). Install, upgrade and uninstall run in
/// one transaction: either the whole package changes or nothing does, and dry_run shows the plan without changing anything.
/// Changing a package changes the site's schemas, so it needs the Developer role (ManageSchemas) on the site.
/// </summary>
public sealed class ManagePackages(CmsContext ctx)
{
    private const string AuditAction = "manage_packages";

    public async Task<PackageList> ListAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ReadPublished, ct);
        var rows = await s.Packages.ListAsync(st.Id, ct);
        var installed = rows.Select(Info).ToList();
        var builtIn = PackageLibrary.Names.Select(PackageLibrary.Get).Select(p =>
        {
            var row = rows.FirstOrDefault(r => r.Name == p.Name && r.Status == PackageStatus.Installed);
            var newer = row is not null && PackageVersion.TryParse(row.Version, out var v) && p.Version > v;
            return new AvailablePackage(p.Name, p.Version.ToString(), p.Description, p.Schemas.Select(x => x.Key).ToList(), row?.Version, newer);
        }).ToList();
        return new PackageList(installed, builtIn);
    }

    /// <summary>Installs a built-in package by name, or the package in <paramref name="files"/>.</summary>
    public async Task<WriteResult<PackageResult>> InstallAsync(CallerContext caller, string site, string? name, IReadOnlyDictionary<string, string>? files,
        WriteOptions opts, CancellationToken ct = default)
    {
        var (package, source) = Resolve(name, files);
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ManageSchemas, ct);
        var record = await s.Packages.FindAsync(st.Id, package.Name, ct);
        if (record is { Status: PackageStatus.Installed })
            throw CmsException.Conflict($"'{package.Name}' {record.Version} is already installed on {st.Key}.",
                "Use action=upgrade to move it to a newer version, or action=list to see what is installed.");

        await CheckRequiredPackagesAsync(s, st, package, ct);

        // Reinstalling after an uninstall takes back the schemas, prompts and theme the earlier install made.
        var adopted = record?.Schemas.ToHashSet(StringComparer.Ordinal) ?? [];
        await CheckConflictsAsync(s, st, package, record, package.Schemas.Select(x => x.Key), ct);

        var steps = new List<PackageStep>();
        var previousFiles = record is null ? null : Json.ParseObject(record.Files);
        foreach (var schema in package.Schemas)
            steps.Add(await ApplySchemaAsync(s, caller, st, package, schema, adopted.Contains(schema.Key) ? previousFiles : null, ct));
        steps.AddRange(await ApplyPromptsAsync(s, st, package, [], ct));
        if (await ApplyThemeAsync(s, caller, st, package, ct) is { } themeStep) steps.Add(themeStep);

        var now = ctx.Clock.UtcNow;
        var isNew = record is null;
        record ??= new SitePackage { SiteId = st.Id, Name = package.Name };
        Fill(record, package, source, caller, now);
        record.InstalledAt = now;
        if (isNew) await s.Packages.AddAsync(record, ct); else await s.Packages.UpdateAsync(record, ct);

        var summary = $"Installed package '{package.Name}' {package.Version} on {st.Key}: {Count(steps)}.";
        await Audit.WriteAsync(s, ctx, caller, AuditAction, summary, st.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<PackageResult>(opts.DryRun ? "Plan only (dry run): " + summary : summary, opts.DryRun,
            new PackageResult(package.Name, package.Version.ToString(), null, "install", steps, package.Warnings));
    }

    /// <summary>
    /// Moves an installed package to a newer version. A minor or patch version may only add; a major version may break, and breaking
    /// changes to schemas that items use wait for accept_breaking (run with dry_run first to see the impact).
    /// </summary>
    public async Task<WriteResult<PackageResult>> UpgradeAsync(CallerContext caller, string site, string? name, IReadOnlyDictionary<string, string>? files,
        bool acceptBreaking, WriteOptions opts, CancellationToken ct = default)
    {
        var (package, source) = Resolve(name, files);
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ManageSchemas, ct);
        var record = await s.Packages.FindAsync(st.Id, package.Name, ct);
        if (record is not { Status: PackageStatus.Installed })
            throw CmsException.Conflict($"'{package.Name}' isn't installed on {st.Key}.", "Use action=install.");
        if (!PackageVersion.TryParse(record.Version, out var from)) from = default;
        if (!(package.Version > from))
            throw CmsException.Conflict($"'{package.Name}' {record.Version} is installed; {package.Version} is not newer.",
                "Give the package a higher version: a patch or minor version to add, a major version to change or remove.");
        var major = package.Version.Major > from.Major;
        await CheckRequiredPackagesAsync(s, st, package, ct);

        var previousFiles = Json.ParseObject(record.Files);
        var owned = record.Schemas.ToHashSet(StringComparer.Ordinal);
        await CheckConflictsAsync(s, st, package, record, package.Schemas.Select(x => x.Key).Where(k => !owned.Contains(k)), ct);

        var problems = new List<string>();
        var steps = new List<PackageStep>();
        foreach (var schema in package.Schemas)
        {
            var step = await ApplySchemaAsync(s, caller, st, package, schema, owned.Contains(schema.Key) ? previousFiles : null, ct);
            steps.Add(step);
            if (step.Breaking && !major)
                problems.Add($"{schema.Key}: {string.Join("; ", step.Changes ?? [])}. A {(package.Version.Minor > from.Minor ? "minor" : "patch")} version may only add; make it a major version ({from.Major + 1}.0.0).");
            else if (step.Breaking && step.Items > 0 && !acceptBreaking)
                problems.Add($"{schema.Key}: {string.Join("; ", step.Changes ?? [])} ({step.Items} item(s) use it).");
        }
        var keys = package.Schemas.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var removed in record.Schemas.Where(k => !keys.Contains(k)))
        {
            if (!major) { problems.Add($"{removed}: a {(package.Version.Minor > from.Minor ? "minor" : "patch")} version can't remove a schema; make it a major version."); continue; }
            if (await s.Schemas.GetByKeyAsync(st.Id, removed, ct) is { SiteId: not null } sc && sc.SiteId == st.Id)
            {
                sc.Status = SchemaStatus.Deprecated;
                await s.Schemas.UpdateAsync(sc, ct);
                steps.Add(new PackageStep("schema", removed, "deprecate", Changes: ["Removed from the package: no new items; existing items are unaffected."]));
            }
        }
        if (problems.Count > 0)
        {
            var breakingOnly = major && problems.All(p => p.Contains("item(s) use it", StringComparison.Ordinal));
            throw breakingOnly
                ? CmsException.Invalid($"'{package.Name}' {package.Version} changes schemas that items use, so nothing was upgraded.",
                    "Check the listed changes, then upgrade again with accept_breaking once you have a plan for the affected items.", problems)
                : CmsException.Invalid($"'{package.Name}' {package.Version} breaks schemas in a {(package.Version.Minor > from.Minor ? "minor" : "patch")} version, so nothing was upgraded.",
                    "Keep the changes additive, or release them as a new major version.", problems);
        }
        steps.AddRange(await ApplyPromptsAsync(s, st, package, record.Prompts, ct));
        if (await ApplyThemeAsync(s, caller, st, package, ct) is { } themeStep) steps.Add(themeStep);
        var warnings = package.Warnings.ToList();
        if (record.Theme is not null && package.Theme is null)
            warnings.Add($"This version has no theme layer. The site theme '{record.Theme}' stays, so a site using it keeps working.");

        Fill(record, package, source, caller, ctx.Clock.UtcNow);
        await s.Packages.UpdateAsync(record, ct);
        var summary = $"Upgraded package '{package.Name}' {from} → {package.Version} on {st.Key}: {Count(steps)}.";
        await Audit.WriteAsync(s, ctx, caller, AuditAction, summary, st.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<PackageResult>(opts.DryRun ? "Plan only (dry run): " + summary : summary, opts.DryRun,
            new PackageResult(package.Name, package.Version.ToString(), from.ToString(), "upgrade", steps, warnings));
    }

    /// <summary>
    /// Removes a package: refused while any item uses its schemas or a schema outside the package nests them. Its schemas are deprecated
    /// (kept, so history and old versions still resolve), its prompts switched off, and its theme left in place.
    /// </summary>
    public async Task<WriteResult<PackageResult>> UninstallAsync(CallerContext caller, string site, string name, WriteOptions opts, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var st = await Load.SiteAsync(s, caller, site, Permission.ManageSchemas, ct);
        var record = await s.Packages.FindAsync(st.Id, name, ct);
        if (record is not { Status: PackageStatus.Installed })
            throw CmsException.NotFound("Installed package", name, "action=list shows the site's packages.");

        var dependents = new List<string>();
        foreach (var other in (await s.Packages.ListAsync(st.Id, ct)).Where(p => p.Status == PackageStatus.Installed && p.Name != name))
            if (Requires(other).Contains(name)) dependents.Add(other.Name);
        if (dependents.Count > 0)
            throw CmsException.Conflict($"'{name}' can't be uninstalled from {st.Key}: {string.Join(", ", dependents.Select(d => $"'{d}'"))} needs it.",
                $"Uninstall {string.Join(" and ", dependents)} first.");

        var owned = record.Schemas.ToHashSet(StringComparer.Ordinal);
        var schemas = new List<ContentSchema>();
        foreach (var key in record.Schemas)
            if (await s.Schemas.GetByKeyAsync(st.Id, key, ct) is { } sc && sc.SiteId == st.Id) schemas.Add(sc);
        var counts = await ItemCountsAsync(s, st.Id, schemas.Select(x => x.Id).ToHashSet(), ct);
        var problems = new List<string>();
        foreach (var sc in schemas)
            if (counts.GetValueOrDefault(sc.Id) is var n and > 0) problems.Add($"{sc.Key}: {n} item(s) use it.");
        foreach (var other in await s.Schemas.ListAsync(st.Id, null, ct))
        {
            if (other.SiteId != st.Id || owned.Contains(other.Key) || other.CurrentVersionId is null || other.Status == SchemaStatus.Deprecated) continue;
            var v = await s.Schemas.GetVersionAsync(other.CurrentVersionId, ct);
            if (v is null) continue;
            var used = References(Json.ParseObject(v.Json)).Where(owned.Contains).Distinct().ToList();
            if (used.Count > 0) problems.Add($"{other.Key} (not from this package) uses {string.Join(", ", used)}.");
        }
        if (problems.Count > 0)
            throw CmsException.Invalid($"'{name}' is still in use on {st.Key}, so it wasn't uninstalled.",
                "Uninstall works once no item uses the package's schemas (unpublished versions don't count) and no other schema places them.", problems);

        var steps = new List<PackageStep>();
        foreach (var sc in schemas)
        {
            sc.Status = SchemaStatus.Deprecated;
            await s.Schemas.UpdateAsync(sc, ct);
            steps.Add(new PackageStep("schema", sc.Key, "deprecate"));
        }
        foreach (var p in (await s.Prompts.ListAsync(st.Id, ct)).Where(p => p.SiteId == st.Id && record.Prompts.Contains(p.Key) && p.Active))
        {
            p.Active = false;
            await s.Prompts.UpdateAsync(p, ct);
            steps.Add(new PackageStep("prompt", p.Key, "deactivate"));
        }
        var warnings = new List<string>();
        if (record.Theme is not null)
        {
            steps.Add(new PackageStep("theme", record.Theme, "kept"));
            warnings.Add($"The site theme '{record.Theme}' stays, so a site using it keeps working.");
        }
        record.Status = PackageStatus.Uninstalled;
        record.UpdatedAt = ctx.Clock.UtcNow;
        await s.Packages.UpdateAsync(record, ct);
        var summary = $"Uninstalled package '{name}' {record.Version} from {st.Key}: {Count(steps)}.";
        await Audit.WriteAsync(s, ctx, caller, AuditAction, summary, st.Id, ct: ct);
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<PackageResult>(opts.DryRun ? "Plan only (dry run): " + summary : summary, opts.DryRun,
            new PackageResult(name, record.Version, null, "uninstall", steps, warnings));
    }

    private static (ContentPackage Package, string Source) Resolve(string? name, IReadOnlyDictionary<string, string>? files)
    {
        if (files is null)
            return name is null
                ? throw CmsException.Invalid("Name a built-in package, or send the package's files.", $"Built-in packages: {string.Join(", ", PackageLibrary.Names)}.")
                : (PackageLibrary.Get(name), "built-in");
        var package = PackageFormat.Parse(files);
        if (name is not null && name != package.Name)
            throw CmsException.Invalid($"The files are package '{package.Name}', not '{name}'.", "Leave name out, or send that package's files.");
        if (PackageLibrary.Files(package.Name) is not null)
            throw CmsException.Conflict($"'{package.Name}' is a built-in package's name.", "Install the built-in one by name, or give yours another name.");
        return (package, "uploaded");
    }

    /// <summary>Refuses a package until the site has the packages it needs (requires.packages), at the lowest version it names or newer.</summary>
    private static async Task CheckRequiredPackagesAsync(IStoreSession s, Site st, ContentPackage package, CancellationToken ct)
    {
        if (package.Packages.Count == 0) return;
        var installed = (await s.Packages.ListAsync(st.Id, ct)).Where(p => p.Status == PackageStatus.Installed).ToDictionary(p => p.Name, StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var (dep, min) in package.Packages.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!installed.TryGetValue(dep, out var have)) problems.Add($"It needs package '{dep}' {min} or newer, which {st.Key} doesn't have.");
            else if (!PackageVersion.TryParse(have.Version, out var v) || v < min) problems.Add($"It needs package '{dep}' {min} or newer; {st.Key} has {have.Version}.");
        }
        if (problems.Count > 0)
            throw CmsException.Invalid($"'{package.Name}' needs other packages first, so nothing was changed.",
                $"Install or upgrade {string.Join(" and ", package.Packages.Keys.Order(StringComparer.Ordinal).Select(k => $"'{k}'"))} on {st.Key}, then try again.", problems);
    }

    /// <summary>The packages an installed package needs, read from the package.json it was installed with.</summary>
    private static IReadOnlySet<string> Requires(SitePackage record)
    {
        var manifest = Json.ParseObject(record.Files)["package.json"]?.ToString();
        if (manifest is null) return new HashSet<string>();
        try { return (JsonNode.Parse(manifest)?["requires"]?["packages"] as JsonObject)?.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal) ?? []; }
        catch (System.Text.Json.JsonException) { return new HashSet<string>(); }
    }

    /// <summary>Refuses a package whose schema keys, prompt keys or theme name are already used on the site by something it didn't make.</summary>
    private static async Task CheckConflictsAsync(IStoreSession s, Site st, ContentPackage package, SitePackage? record, IEnumerable<string> newKeys, CancellationToken ct)
    {
        var problems = new List<string>();
        var others = (await s.Packages.ListAsync(st.Id, ct)).Where(p => p.Name != package.Name).ToList();
        var adopted = record?.Schemas.ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var key in newKeys)
        {
            var sc = await s.Schemas.GetByKeyAsync(st.Id, key, ct);
            if (sc is null || adopted.Contains(key) && sc.SiteId == st.Id) continue;
            if (sc.SiteId is null) problems.Add($"Schema {key}: there is a global schema with that key.");
            else if (others.FirstOrDefault(p => p.Schemas.Contains(key)) is { } owner) problems.Add($"Schema {key}: package '{owner.Name}' has it.");
            else problems.Add($"Schema {key}: the site already has its own schema with that key.");
        }
        var prompts = await s.Prompts.ListAsync(st.Id, ct);
        foreach (var p in package.Prompts)
            if (prompts.Any(x => x.SiteId == st.Id && x.Key == p.Key) && !(record?.Prompts.Contains(p.Key) ?? false))
                problems.Add($"Prompt {p.Key}: the site already has a prompt template with that key.");
        if (package.Theme is not null && record?.Theme != package.Name && await s.Themes.FindAsync(st.Id, package.Name, null, ct) is not null)
            problems.Add($"Theme {package.Name}: the site already has a theme with that name.");
        if (problems.Count > 0)
            throw CmsException.Invalid($"'{package.Name}' clashes with what {st.Key} already has, so nothing was installed.",
                "Rename the package's schemas, prompts or theme, or remove the site's own ones first.", problems);
    }

    /// <summary>
    /// Saves and promotes one schema. <paramref name="previousFiles"/> is the package version the site has, so a schema whose file didn't
    /// change is left alone (no new version); null means the schema is new to the site.
    /// </summary>
    private async Task<PackageStep> ApplySchemaAsync(IStoreSession s, CallerContext caller, Site st, ContentPackage package, PackageSchema schema,
        JsonObject? previousFiles, CancellationToken ct)
    {
        var existing = await s.Schemas.GetByKeyAsync(st.Id, schema.Key, ct);
        if (existing is { SiteId: not null } && previousFiles?[$"schemas/{schema.Key}.json"] is JsonValue prev && prev.TryGetValue<string>(out var prevText)
            && JsonNode.DeepEquals(JsonNode.Parse(prevText)?["schema"], schema.Schema)
            && JsonNode.DeepEquals(JsonNode.Parse(prevText)?["name"], JsonValue.Create(schema.Name)))
        {
            if (existing.Status == SchemaStatus.Deprecated)
            {
                existing.Status = SchemaStatus.Active;
                await s.Schemas.UpdateAsync(existing, ct);
                return new PackageStep("schema", schema.Key, "reactivate");
            }
            return new PackageStep("schema", schema.Key, "unchanged");
        }
        // A site that added its own fields to this schema (x-extends under the same key) keeps them: they go on top of the new version.
        var json = (JsonObject)schema.Schema.DeepClone();
        PackageBase? packageBase = null;
        List<string> kept = [];
        if (existing is { SiteId: not null, CurrentVersionId: not null } && await s.Schemas.GetVersionAsync(existing.CurrentVersionId, ct) is { } current
            && Json.ParseObject(current.Json) is var currentJson && SchemaExtension.BaseKey(currentJson) == schema.Key)
        {
            json = SchemaExtension.Own(currentJson);
            packageBase = new PackageBase((JsonObject)schema.Schema.DeepClone(), package.Name, package.Version.ToString());
            kept = (json["properties"] as JsonObject)?.Select(p => p.Key).ToList() ?? [];
        }
        SavedSchema saved;
        try
        {
            (_, saved) = await new SaveSchemaDraft(ctx).RunAsync(s, caller, new SaveSchemaInput(st.Key, schema.Key, schema.Name, schema.Kind, json), ct, packageBase);
        }
        catch (CmsException e) when (packageBase is not null)
        {
            throw CmsException.Invalid($"{schema.Key}: {st.Key} adds its own fields to it, and they don't fit {package.Name} {package.Version}'s version: {e.Message}",
                "Rename or remove the site's clashing fields (save_schema_draft with x-extends), then upgrade again.", e.Details);
        }
        var impact = saved.Impact;
        // Breaking changes are judged by the caller once the whole plan is known (and nothing commits if it refuses), so promote here
        // regardless: that way one call reports every schema's impact.
        await new PromoteSchema(ctx).RunAsync(s, caller, new PromoteSchemaInput(st.Key, schema.Key, AcceptBreaking: true), ct);
        var promoted = await s.Schemas.GetByKeyAsync(st.Id, schema.Key, ct);
        if (promoted is { Status: SchemaStatus.Deprecated })
        {
            promoted.Status = SchemaStatus.Active;
            await s.Schemas.UpdateAsync(promoted, ct);
        }
        var items = impact.Breaking ? (await ItemCountsAsync(s, st.Id, new HashSet<string> { saved.SchemaId }, ct)).GetValueOrDefault(saved.SchemaId) : 0;
        var changes = kept.Count == 0 ? impact.Changes : [.. impact.Changes, $"Kept {st.Key}'s own fields: {string.Join(", ", kept)}."];
        return new PackageStep("schema", schema.Key, existing is null ? "add" : "update", impact.Breaking, changes, items);
    }

    private static async Task<List<PackageStep>> ApplyPromptsAsync(IStoreSession s, Site st, ContentPackage package, IReadOnlyCollection<string> previous, CancellationToken ct)
    {
        var steps = new List<PackageStep>();
        var existing = (await s.Prompts.ListAsync(st.Id, ct)).Where(p => p.SiteId == st.Id).ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var p in package.Prompts)
        {
            var row = existing.GetValueOrDefault(p.Key);
            if (row is not null && row.Active && row.Title == p.Title && row.Body == p.Body && row.Starter == p.Starter && row.Sort == p.Sort
                && row.Roles.Order().SequenceEqual(p.Roles.Order()))
            { steps.Add(new PackageStep("prompt", p.Key, "unchanged")); continue; }
            var isNew = row is null;
            row ??= new PromptTemplate { SiteId = st.Id, Key = p.Key };
            row.Title = p.Title; row.Body = p.Body; row.Roles = p.Roles; row.Starter = p.Starter; row.Sort = p.Sort; row.Active = true;
            if (isNew) await s.Prompts.AddAsync(row, ct); else await s.Prompts.UpdateAsync(row, ct);
            steps.Add(new PackageStep("prompt", p.Key, isNew ? "add" : "update"));
        }
        var keys = package.Prompts.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in previous.Where(k => !keys.Contains(k)))
            if (existing.GetValueOrDefault(key) is { Active: true } row)
            {
                row.Active = false;
                await s.Prompts.UpdateAsync(row, ct);
                steps.Add(new PackageStep("prompt", key, "deactivate"));
            }
        return steps;
    }

    private async Task<PackageStep?> ApplyThemeAsync(IStoreSession s, CallerContext caller, Site st, ContentPackage package, CancellationToken ct)
    {
        if (package.Theme is null) return null;
        var (_, upload) = await new ManageThemes(ctx).UploadCoreAsync(s, caller, st, package.Theme, AuditAction, ct);
        return new PackageStep("theme", upload.Name, upload.Unchanged ? "unchanged" : upload.Version == 1 ? "add" : "update",
            Changes: [$"Theme '{upload.Name}' version {upload.Version}. The site doesn't use it until a developer activates it with manage_themes."]);
    }

    /// <summary>How many items have a live (not archived) version saved against each schema.</summary>
    private static async Task<Dictionary<string, int>> ItemCountsAsync(IStoreSession s, string siteId, IReadOnlySet<string> schemaIds, CancellationToken ct)
    {
        var items = new Dictionary<string, HashSet<string>>();
        var schemaOfVersion = new Dictionary<string, string?>();
        if (schemaIds.Count == 0) return [];
        foreach (var v in await s.Versions.QueryAsync(new VersionQuery(siteId, Take: 10_000), ct))
        {
            if (v.State == VersionState.Archived || v.SchemaVersionId is null) continue;
            if (!schemaOfVersion.TryGetValue(v.SchemaVersionId, out var sid))
                schemaOfVersion[v.SchemaVersionId] = sid = (await s.Schemas.GetVersionAsync(v.SchemaVersionId, ct))?.SchemaId;
            if (sid is not null && schemaIds.Contains(sid))
            {
                if (!items.TryGetValue(sid, out var set)) items[sid] = set = [];
                set.Add(v.ItemId);
            }
        }
        return items.ToDictionary(kv => kv.Key, kv => kv.Value.Count);
    }

    /// <summary>The schema keys a schema document names: nested components, media and content refs, and zone allow-lists.</summary>
    internal static IEnumerable<string> References(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o)
                {
                    if (key == "x-component" && value is JsonValue cv && cv.TryGetValue<string>(out var comp)) yield return comp.Split('@')[0];
                    else if (key == "x-ref" && value?["schema"] is JsonValue rv && rv.TryGetValue<string>(out var refKey)) yield return refKey;
                    else if (key == "allow" && value is JsonArray allow)
                        foreach (var a in allow) if (a is JsonValue av && av.TryGetValue<string>(out var ak)) yield return ak;
                    foreach (var inner in References(value)) yield return inner;
                }
                break;
            case JsonArray a:
                foreach (var item in a) foreach (var inner in References(item)) yield return inner;
                break;
        }
    }

    private static void Fill(SitePackage record, ContentPackage package, string source, CallerContext caller, DateTimeOffset now)
    {
        record.Version = package.Version.ToString();
        record.Status = PackageStatus.Installed;
        record.Source = source;
        record.Files = new JsonObject(package.Files.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => KeyValuePair.Create(f.Key, (JsonNode?)JsonValue.Create(f.Value)))).ToJsonString();
        record.Schemas = package.Schemas.Select(x => x.Key).ToArray();
        record.Prompts = package.Prompts.Select(x => x.Key).ToArray();
        if (package.Theme is not null) record.Theme = package.Name;
        record.InstalledBy = caller.UserId;
        record.UpdatedAt = now;
    }

    private static string Count(IReadOnlyList<PackageStep> steps)
    {
        var parts = steps.GroupBy(x => x.Change).Select(g => $"{g.Count()} {g.Key}").ToList();
        return parts.Count == 0 ? "no changes" : string.Join(", ", parts);
    }

    private static InstalledPackage Info(SitePackage r) =>
        new(r.Name, r.Version, r.Status.ToString().ToLowerInvariant(), r.Source, r.Schemas, r.Prompts, r.Theme, r.InstalledBy, r.InstalledAt, r.UpdatedAt);
}
