using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Services.Schemas;

namespace ProofCMS.Services;

public sealed record BootstrapResult(string AdminUserId, string? AdminToken, string? DemoSite, IReadOnlyList<string> Log);

/// <summary>
/// First-run setup: creates the first global Admin and a personal API key (printed once), and optionally a demo site
/// with the starter package installed (LandingPage, Hero, RichText, Carousel, Testimonial, Form, PostList, Image, Link, Source) and a published home page.
/// </summary>
public sealed class Bootstrap(CmsContext ctx)
{
    public async Task<BootstrapResult> RunAsync(string adminEmail, string adminName, bool seedDemo, CancellationToken ct = default)
    {
        var log = new List<string>();
        await Prompts.PromptCatalog.EnsureBuiltInsAsync(ctx.Store, ct);
        User admin;
        string? token = null;
        var created = false;
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            var existing = await s.Identity.ListUsersAsync(ct);
            if (existing.Count > 0)
            {
                log.Add("Users already exist; bootstrap skipped user creation.");
                admin = existing.FirstOrDefault(u => string.Equals(u.Email, adminEmail, StringComparison.OrdinalIgnoreCase)) ?? existing[0];
            }
            else
            {
                admin = new User { Email = adminEmail, Name = adminName, CreatedAt = ctx.Clock.UtcNow };
                await s.Identity.AddUserAsync(admin, ct);
                await s.Identity.AddGroupAsync(new Group { Name = "Global Admins", Roles = [Role.Admin], MemberIds = [admin.Id] }, ct);
                if (ctx.Options.AllowPersonalApiKeys)
                {
                    var (t, prefix, hash) = ApiKeyTokens.Generate();
                    await s.Identity.AddApiKeyAsync(new ApiKey
                    {
                        UserId = admin.Id, Name = "bootstrap", Prefix = prefix, SecretHash = hash, CreatedAt = ctx.Clock.UtcNow, ExpiresAt = ctx.Clock.UtcNow.AddDays(90),
                    }, ct);
                    token = t;
                    log.Add($"Created global admin {adminEmail} and a 90-day personal API key (development).");
                }
                else log.Add($"Created global admin {adminEmail}.");
                created = true;
            }
            await s.CommitAsync(ct);
        }
        if (created)
        {
            await ctx.Invites.SendInviteAsync(admin.Id, null, ct);
            log.Add($"Sent {adminEmail} an enrolment link to set up a passkey or authenticator app.");
        }
        string? demo = null;
        if (seedDemo) demo = await SeedDemoAsync(admin, log, ct);
        return new BootstrapResult(admin.Id, token, demo, log);
    }

    private async Task<string?> SeedDemoAsync(User admin, List<string> log, CancellationToken ct)
    {
        await using (var s = await ctx.Store.OpenAsync(ct))
            if (await s.Sites.GetByKeyAsync("demo", ct) is not null) { log.Add("Demo site already exists."); return "demo"; }

        var adminCaller = await CallerAsync(admin.Id, ct);
        var site = (await new ManageSite(ctx).CreateAsync(adminCaller, new SiteInput("demo", "ProofCMS Demo", ["localhost"], ["en"], "en",
            JsonNode.Parse("""
            { "layout": { "nav": [ { "label": "Home", "url": "/" }, { "label": "About", "url": "/about" } ], "footer": "Built with ProofCMS" },
              "theme": { "accent": "#0f766e" },
              "policy": { "banned_terms": ["world-class", "synergy"] } }
            """)!.AsObject()), WriteOptions.Default, ct)).Data;
        log.Add("Created site 'demo'.");

        // The admin authors and develops on the demo site; a separate seed approver approves (separation of duties).
        var groups = site.Groups.ToDictionary(g => g.Roles[0]);
        var groupsUc = new ManageGroups(ctx);
        foreach (var role in new[] { Role.Author, Role.Developer, Role.Admin })
            await groupsUc.UpdateAsync(adminCaller, groups[role].Id, [admin.Email], null, null, WriteOptions.Default, ct);
        var approverUser = (await new ManageUsers(ctx).InviteAsync(adminCaller, "approver@demo.local", "Demo Approver", WriteOptions.Default, ct)).Data;
        await groupsUc.UpdateAsync(adminCaller, groups[Role.Approver].Id, ["approver@demo.local"], null, null, WriteOptions.Default, ct);

        var dev = await CallerAsync(admin.Id, ct);
        var starter = await new Packages.ManagePackages(ctx).InstallAsync(dev, "demo", "starter", null, WriteOptions.Default, ct);
        log.Add($"Installed the starter package {starter.Data.Version}: {string.Join(", ", StarterSchemas.All.Select(x => x.Key))}.");

        var image = (await new CreateItem(ctx).ExecuteAsync(dev, new CreateItemInput("demo", "Image", "Team photo", JsonNode.Parse("""
            { "url": "https://images.unsplash.com/photo-1522071820081-009f0129c71c?w=1200", "alt": "A team working together around a table", "width": 1200, "height": 800 }
            """)!.AsObject()), WriteOptions.Default, ct)).Data.Item;
        var quote = (await new CreateItem(ctx).ExecuteAsync(dev, new CreateItemInput("demo", "Testimonial", "Acme testimonial", JsonNode.Parse("""
            { "quote": "We moved our whole site in a week, and publishing takes seconds.", "author": "Priya Raman", "role": "Head of Digital, Acme" }
            """)!.AsObject()), WriteOptions.Default, ct)).Data.Item;
        var home = (await new CreatePage(ctx).ExecuteAsync(dev, new CreatePageInput("demo", "/", "Welcome to ProofCMS",
            "A headless CMS you author by talking to an AI. Pages are zones of blocks; publishing writes hashed JSON to the edge.", "LandingPage",
            JsonNode.Parse($$"""
            { "zones": {
                "hero": [ { "id": "b1", "type": "Hero", "inline": { "title": "Content, by conversation", "subtitle": "Tell the AI what you need. ProofCMS validates, versions and publishes it.", "image": { "ref": "{{image.Id}}" }, "cta": { "label": "Read about us", "kind": "url", "url": "/about" } } } ],
                "main": [
                  { "id": "b2", "type": "RichText", "inline": { "body": "## How it works\n\nAuthors ask for a page; the AI proposes a URL, title and layout; an approver publishes.\n\n- Channel-neutral JSON\n- Shared blocks by reference\n- Publish in seconds" } },
                  { "id": "b3", "type": "Testimonial", "ref": "{{quote.Id}}" }
                ] } }
            """)!.AsObject(), Brief: JsonNode.Parse("""
            { "audience": "Teams evaluating a headless CMS", "purpose": "Understand what ProofCMS is and how authoring by conversation works",
              "key_points": ["Content is authored by talking to an AI", "Pages are zones of blocks, shared by reference", "Publishing is fast and channel-neutral"],
              "call_to_action": "Read about us" }
            """)!.AsObject()), WriteOptions.Default, ct)).Data.Item;

        var submit = new SubmitForApproval(ctx);
        foreach (var id in new[] { image.Id, quote.Id, home.Id }) await submit.ExecuteAsync(dev, new SubmitInput(id, "Seed content"), WriteOptions.Default, allowAgentReview: false, ct);
        var approver = await CallerAsync(approverUser.Id, ct);
        foreach (var id in new[] { image.Id, quote.Id })
            await new Approve(ctx).ExecuteAsync(approver, new ApproveInput(id, "Seed", PublishNow: true), WriteOptions.Default, ct);
        var result = await new Approve(ctx).ExecuteAsync(approver, new ApproveInput(home.Id, "Seed", PublishNow: true), WriteOptions.Default, ct);
        log.Add($"Published the home page. {result.Data.Publish?.Summary}");
        return "demo";
    }

    private async Task<CallerContext> CallerAsync(string userId, CancellationToken ct)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var user = await s.Identity.GetUserAsync(userId, ct) ?? throw CmsException.NotFound("User", userId);
        return CallerFactory.System(user, await s.Identity.ListGroupsForUserAsync(user.Id, ct), "bootstrap");
    }
}

/// <summary>The starter package's schemas (packages/starter), for code and tests that build sites without installing the package.</summary>
public static class StarterSchemas
{
    private static readonly Lazy<IReadOnlyList<(string Key, string Name, string Kind, string Json)>> Schemas = new(() =>
        Packages.PackageLibrary.Get("starter").Schemas.Select(x => (x.Key, x.Name, x.Kind, x.Schema.ToJsonString())).ToList());

    /// <summary>Every starter schema in install order (components before the page that places them).</summary>
    public static IReadOnlyList<(string Key, string Name, string Kind, string Json)> All => Schemas.Value;

    /// <summary>
    /// A link, used inside other components: an internal page (with an optional #section), an external URL, an email address
    /// or an uploaded file. Published links carry a ready-made "href".
    /// </summary>
    public static string LinkSchema => All.Single(x => x.Key == "Link").Json;
}
