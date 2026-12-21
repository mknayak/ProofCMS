using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Workflow;

namespace ProofCMS.Services.Library;

/// <summary>One item a health check points at.</summary>
public sealed record HealthItem(string ItemId, string Path, string Name, string? Detail = null);

/// <summary>
/// How a check can be fixed: <c>ai_job</c> plans an AI Job with this target (the person still approves it), <c>media</c> opens the
/// Media screen, <c>open</c> opens the items one by one, <c>review</c> opens the approval queue.
/// </summary>
public sealed record HealthFix(string Kind, string Label, string? Target = null, string? Path = null);

/// <param name="Items">Up to 20 of the items, oldest or most visible first.</param>
public sealed record HealthCheck(string Key, string Label, string Why, int Count, int? OutOf, IReadOnlyList<HealthItem> Items, HealthFix? Fix);

public sealed record ContentHealthView(string Site, string Edition, int LivePages, int SearchReadyPercent, IReadOnlyList<HealthCheck> Checks, string Summary);

/// <summary>
/// content_health: what needs attention on a site, as counts with the items behind them and a way to fix each. Read-only: it plans
/// nothing and changes nothing; "Fix with an AI Job" only starts a plan that a person approves.
/// </summary>
public sealed class ContentHealth(CmsContext ctx)
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(30);
    private const int Shown = 20;
    private const int LongDescription = 160;

    public async Task<ContentHealthView> ExecuteAsync(CallerContext caller, string site, CancellationToken ct = default)
    {
        MediaLibraryView media;
        Site st;
        var missing = new List<HealthItem>();
        var tooLong = new List<HealthItem>();
        var stale = new List<(HealthItem Item, DateTimeOffset At)>();
        var returned = new List<HealthItem>();
        var waiting = new List<HealthItem>();
        var livePages = 0;
        int pendingSets;
        // With the learning package's Quiz: live blog posts that no live quiz tests and that name no quiz.
        var posts = new List<HealthItem>();
        var quizzed = new HashSet<string>(StringComparer.Ordinal);
        var hasQuiz = false;
        var livePosts = 0;
        await using (var s = await ctx.Store.OpenAsync(ct))
        {
            st = await Load.SiteAsync(s, caller, site, Permission.ReadDrafts, ct);
            var now = ctx.Clock.UtcNow;
            var quizSchema = await s.Schemas.GetByKeyAsync(st.Id, "Quiz", ct);
            var postSchema = await s.Schemas.GetByKeyAsync(st.Id, "BlogPost", ct);
            hasQuiz = quizSchema is not null && postSchema is not null;
            foreach (var item in (await s.Items.ListDescendantsAsync(st.Id, "", ct)).Where(i => i.ArchivedAt is null && i.Kind != ItemKind.Folder)
                         .OrderBy(i => i.Path, StringComparer.Ordinal))
            {
                if (item.Kind == ItemKind.Page && item.LiveVersionId is { } live && await s.Versions.GetAsync(live, ct) is { } lv)
                {
                    livePages++;
                    var d = PageMeta.Parse(lv.Meta).Description;
                    if (string.IsNullOrWhiteSpace(d)) missing.Add(new(item.Id, item.Path, item.Name));
                    else if (d.Length > LongDescription) tooLong.Add(new(item.Id, item.Path, item.Name, $"{d.Length} characters"));
                    if (hasQuiz && item.SchemaId == quizSchema!.Id && RefOf(Json.ParseObject(lv.Fields)["post"]) is { } tested) quizzed.Add(tested);
                    if (hasQuiz && item.SchemaId == postSchema!.Id)
                    {
                        livePosts++;
                        if (RefOf(Json.ParseObject(lv.Fields)["quiz"]) is not null) { quizzed.Add(item.Id); quizzed.Add(item.Path); }
                        else posts.Add(new(item.Id, item.Path, item.Name));
                    }
                }
                if (item.LatestVersionId is null || item.LatestVersionId == item.LiveVersionId) continue;
                if (await s.Versions.GetAsync(item.LatestVersionId, ct) is not { } v) continue;
                switch (v.State)
                {
                    case VersionState.Draft when now - v.UpdatedAt > StaleAfter:
                        stale.Add((new(item.Id, item.Path, item.Name, $"last changed {(int)(now - v.UpdatedAt).TotalDays} days ago"), v.UpdatedAt));
                        break;
                    case VersionState.Returned:
                        returned.Add(new(item.Id, item.Path, item.Name, "returned by the AI Agent"));
                        break;
                    case VersionState.PendingApproval or VersionState.InReview:
                        waiting.Add(new(item.Id, item.Path, item.Name, v.State == VersionState.InReview ? "in AI review" : "waiting for an Approver"));
                        break;
                }
            }
            pendingSets = (await s.ChangeSets.ListAsync(st.Id, ChangeSetStatus.Pending, 100, ct)).Count;
        }
        media = await new MediaLibrary(ctx).ExecuteAsync(caller, site, ct);
        var noAlt = media.Media.Where(m => m.AltMissing).OrderByDescending(m => m.UsedOnCount)
            .Select(m => new HealthItem(m.ItemId, m.Path, m.Name, m.UsedOnCount == 0 ? "not used on a live page" : $"on {m.UsedOnCount} live page{(m.UsedOnCount == 1 ? "" : "s")}")).ToList();

        var lite = Editions.Of(st.Settings) == Edition.Lite;
        var checks = new List<HealthCheck>
        {
            new("missing_description", "Live pages with no search description",
                "Search engines and link previews show whatever text they find, which is often the menu.",
                missing.Count, livePages, missing.Take(Shown).ToList(),
                missing.Count == 0 ? null : new HealthFix("ai_job", "Fix with an AI Job", "description", Paths.WebRoot)),
            new("long_description", "Search descriptions over 160 characters",
                "Search results cut them off, often mid-sentence.",
                tooLong.Count, livePages, tooLong.Take(Shown).ToList(), tooLong.Count == 0 ? null : new HealthFix("open", "Open them")),
            new("missing_alt", "Images with no alt text",
                "Screen reader users get nothing where the image is. Alt text needs someone who can see the image, so AI Jobs don't write it.",
                noAlt.Count, media.Media.Count(m => m.Schema.Equals("Image", StringComparison.OrdinalIgnoreCase) || m.AltMissing || m.Alt is not null),
                noAlt.Take(Shown).ToList(), noAlt.Count == 0 ? null : new HealthFix("media", "Open Media")),
            new("stale_drafts", $"Drafts untouched for {StaleAfter.TotalDays:0} days or more",
                "Old drafts hide which changes are still wanted, and an AI Job leaves pages with a draft alone.",
                stale.Count, null, stale.OrderBy(x => x.At).Select(x => x.Item).Take(Shown).ToList(), stale.Count == 0 ? null : new HealthFix("open", "Open them")),
            new("returned", "Drafts returned by the AI Agent", "Each waits for its author to fix what the review found.",
                returned.Count, null, returned.Take(Shown).ToList(), returned.Count == 0 ? null : new HealthFix("open", "Open them")),
            new("waiting", lite ? "Changes still waiting from before the switch to Lite" : "Changes waiting for a person",
                pendingSets > 0 ? $"Including {pendingSets} change set{(pendingSets == 1 ? "" : "s")} waiting as a whole." : "Nothing goes live until someone decides.",
                waiting.Count, null, waiting.Take(Shown).ToList(), waiting.Count == 0 ? null : new HealthFix("review", "Open Reviews")),
        };
        var noQuiz = posts.Where(p => !quizzed.Contains(p.ItemId) && !quizzed.Contains(p.Path)).ToList();
        if (hasQuiz)
            checks.Add(new("posts_without_quiz", "Live posts with no quiz",
                "Readers who want to test what a post taught have nothing to try. The \"Write a quiz for a post\" prompt drafts one for you to check.",
                noQuiz.Count, livePosts, noQuiz.Take(Shown).ToList(), noQuiz.Count == 0 ? null : new HealthFix("open", "Open them")));
        var ready = livePages == 0 ? 100 : (int)Math.Round(100.0 * (livePages - missing.Count) / livePages);
        var open = checks.Where(c => c.Count > 0).ToList();
        var summary = open.Count == 0
            ? $"Nothing needs attention: all {livePages} live page{(livePages == 1 ? " has" : "s have")} a search description and no draft is stuck."
            : $"{ready}% of live pages have a search description. Needs attention: {string.Join("; ", open.Select(c => $"{c.Count} {c.Label.ToLowerInvariant()}"))}.";
        return new ContentHealthView(st.Key, Editions.Name(Editions.Of(st.Settings)), livePages, ready, checks, summary);
    }

    /// <summary>The item id or path a reference field points at ({ "ref": "itm_…" } or a path), or null.</summary>
    private static string? RefOf(JsonNode? node) =>
        node is JsonObject o && o["ref"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && o["ref"]!.GetValue<string>() is { Length: > 0 } r ? r : null;
}
