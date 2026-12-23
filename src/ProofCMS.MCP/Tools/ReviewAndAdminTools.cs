using System.ComponentModel;
using System.Text.Json;
using ProofCMS.Core;
using ProofCMS.Repository;
using ProofCMS.Services;
using ProofCMS.Services.Admin;
using ProofCMS.Services.Channels;
using ProofCMS.Services.Prompts;
using ProofCMS.Services.Review;
using ProofCMS.Services.Schemas;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ProofCMS.MCP.Tools;

/// <summary>
/// Approver profile. Nobody approves their own change, and the AI client never approves without the approver's explicit call.
/// (Auto-approval is the review agents' decision under the site's policy, recorded as the AI Agent, never an approver's tool call.)
/// </summary>
[McpServerToolType, ToolProfile(Role.Approver)]
public sealed class ApproverTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    private const string DryRun = "Validate and show what would happen without changing anything.";

    [McpServerTool(Name = "approval_queue", ReadOnly = true), Description("Pending (and approved-but-unpublished) submissions by site, age and risk. With AI review on, these are only what the agents could not auto-approve; why_here says why (e.g. new URL, legal content, scorer unavailable) and agent_review has their findings. approvals / required_approvals show progress when the workflow class needs more than one person; approved_by_you means this caller has already approved it.")]
    public Task<string> ApprovalQueue(string? site = null) => Read(c => new ApprovalQueue(ctx).ExecuteAsync(c, site));

    [McpServerTool(Name = "review_submission", ReadOnly = true), Description("What changed against the live version, check results (strict), live pages affected, comments and a preview link. Summarise this for the approver.")]
    public Task<string> ReviewSubmission([Description("Version id, or item id/path (latest version).")] string item, string? site = null) =>
        Read(c => new ReviewSubmission(ctx).ExecuteAsync(c, item, site));

    [McpServerTool(Name = "comment"), Description("Adds a review comment on a field (JSON path) or the whole version.")]
    public Task<string> Comment(string version_id, string body, string? field_path = null, bool dry_run = false, string? idempotency_key = null) =>
        Write("comment", dry_run, idempotency_key, (c, o) => new AddComment(ctx).ExecuteAsync(c, new CommentInput(version_id, body, field_path), o));

    [McpServerTool(Name = "approve"), Description("Approves a version. Optionally publish immediately (publish_now) or schedule (publish_at, ISO 8601). When the page's workflow class needs more than one approval (e.g. policy and legal pages need 2), each different Approver adds one: the version stays in the queue until the last, and only the last can publish or schedule. The result's approvals and required_approvals say where it stands. Only call this when the human approver has explicitly said to approve.")]
    public Task<string> Approve([Description("Version id or item id.")] string version_id, string? comment = null, bool publish_now = false, DateTimeOffset? publish_at = null,
        [Description(DryRun)] bool dry_run = false, string? idempotency_key = null) =>
        Write("approve", dry_run, idempotency_key, (c, o) => new Approve(ctx).ExecuteAsync(c, new ApproveInput(version_id, comment, publish_now, publish_at), o));

    [McpServerTool(Name = "reject"), Description("Sends a version back to Draft with a reason and optional per-field comments ({ \"$.zones.main[0].inline.body\": \"too long\" }).")]
    public Task<string> Reject(string version_id, string reason, JsonElement? field_comments = null, [Description(DryRun)] bool dry_run = false, string? idempotency_key = null) =>
        Write("reject", dry_run, idempotency_key, (c, o) =>
        {
            var fc = Obj(field_comments)?.ToDictionary(k => k.Key, v => v.Value?.ToString() ?? "");
            return new Reject(ctx).ExecuteAsync(c, new RejectInput(version_id, reason, fc), o);
        });

    [McpServerTool(Name = "publish"), Description("Pushes approved versions live (batch within one site), or republishes already-live items (e.g. after move_page). Returns the publish time.")]
    public Task<string> Publish([Description("Version ids or item ids.")] string[] targets, string? site = null, [Description(DryRun)] bool dry_run = false, string? idempotency_key = null) =>
        Write("publish", dry_run, idempotency_key, (c, o) => new Publish(ctx).ExecuteAsync(c, new PublishInput(targets, site), o));

    [McpServerTool(Name = "unpublish"), Description("Takes an item down. Refused while live pages still use it.")]
    public Task<string> Unpublish(string item, string? reason = null, string? site = null, [Description(DryRun)] bool dry_run = false, string? idempotency_key = null) =>
        Write("unpublish", dry_run, idempotency_key, (c, o) => new Unpublish(ctx).ExecuteAsync(c, new UnpublishInput(item, reason, site), o));

    [McpServerTool(Name = "rollback"), Description("Makes an earlier published version live again (default: the previous one).")]
    public Task<string> Rollback(string item, [Description("Version id or 'v3'.")] string? to_version = null, string? site = null, [Description(DryRun)] bool dry_run = false, string? idempotency_key = null) =>
        Write("rollback", dry_run, idempotency_key, (c, o) => new Rollback(ctx).ExecuteAsync(c, new RollbackInput(item, to_version, site), o));

    [McpServerTool(Name = "spot_checks", ReadOnly = true), Description("Auto-approved drafts picked at random for a person to confirm, recent auto-approvals, and how often people have disagreed with the agents.")]
    public Task<string> SpotChecks(string site) => Read(c => new SpotChecks(ctx).ExecuteAsync(c, site));

    [McpServerTool(Name = "spot_check"), Description("Records whether you agree with an auto-approval (verdict agree|disagree; disagree needs a note on what the agents missed). Doesn't change what's live: unpublish or roll back separately if needed.")]
    public Task<string> SpotCheck([Description("Review run id from spot_checks.")] string review_id, string verdict, string? note = null,
        [Description(DryRun)] bool dry_run = false, string? idempotency_key = null) =>
        Write("spot_check", dry_run, idempotency_key, (c, o) => new RecordSpotCheck(ctx).ExecuteAsync(c, new SpotCheckInput(review_id, verdict, note), o));

    [McpServerTool(Name = "publish_status", ReadOnly = true), Description("Recent publish jobs for a site, or one job by id.")]
    public Task<string> PublishStatus(string site, string? job_id = null) => Read(c => new PublishStatus(ctx).ExecuteAsync(c, site, job_id));
}

/// <summary>Developer profile: schemas, components, zones. The AI drafts JSON Schema; the developer promotes it.</summary>
[McpServerToolType, ToolProfile(Role.Developer)]
public sealed class DeveloperTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "save_schema_draft"), Description("Saves a JSON Schema (draft) for a page, content, component or media type, and shows its impact versus the current version. Extensions: x-zones (page zones: { zone: { allow: [components], max } }), x-ref (property holds a reference: { kind: media|page|content }), x-search (title|body|keyword|facet|none), x-component (property holds another component: \"Link\", or [\"A\", \"B\"] where data names its choice in _component; pinned to the component's promoted version at save), x-placement on a component (zone|nested|both), x-when (field applies only when a sibling has a value, e.g. { \"kind\": \"page\" }), x-required-when, x-ui (editor hints). Registering a component = saving a component schema; changing zones = saving the page schema. Multi-site: a site schema can start with \"x-extends\": \"<GlobalKey>\" to add fields/zones to a global schema; promoting the global schema later rolls it out to every site that extends it. To add fields to a schema a package installed, save it under its own key with \"x-extends\": \"<ThatKey>\"; package upgrades keep the site's fields.")]
    public Task<string> SaveSchemaDraft([Description("Site key; omit for a global schema (global admin).")] string? site, [Description("PascalCase key, e.g. Carousel.")] string key, string name,
        [Description("page, content, component or media.")] string kind, [Description("JSON Schema document.")] JsonElement json,
        bool dry_run = false, string? idempotency_key = null) =>
        Write("save_schema_draft", dry_run, idempotency_key, (c, o) => new SaveSchemaDraft(ctx).ExecuteAsync(c, new SaveSchemaInput(site, key, name, kind, Obj(json)!), o));

    [McpServerTool(Name = "promote_schema"), Description("Moves the latest schema draft to Active (immutable from then on). Breaking changes that affect existing items need accept_breaking. Promoting a global schema also re-applies it to site schemas that extend it.")]
    public Task<string> PromoteSchema(string? site, string key, bool accept_breaking = false, bool dry_run = false, string? idempotency_key = null) =>
        Write("promote_schema", dry_run, idempotency_key, (c, o) => new PromoteSchema(ctx).ExecuteAsync(c, new PromoteSchemaInput(site, key, accept_breaking), o));

    [McpServerTool(Name = "deprecate_schema"), Description("Blocks new items of a schema while existing ones stay published.")]
    public Task<string> DeprecateSchema(string? site, string key, bool dry_run = false, string? idempotency_key = null) =>
        Write("deprecate_schema", dry_run, idempotency_key, (c, o) => new DeprecateSchema(ctx).ExecuteAsync(c, site, key, o));

    [McpServerTool(Name = "schema_requests"), Description("Lists open schema/component requests from authors, or resolves one (pass request_id plus resolution).")]
    public Task<string> SchemaRequestsTool(string site, string? request_id = null, string? resolution = null, bool declined = false, bool include_closed = false, bool dry_run = false) =>
        request_id is null
            ? Read(c => new SchemaRequests(ctx).ListAsync(c, site, !include_closed))
            : Write("schema_requests", dry_run, null, (c, o) => new SchemaRequests(ctx).ResolveAsync(c, request_id, declined, resolution ?? "resolved", o));

    [McpServerTool(Name = "register_channel"), Description("Registers or updates a channel: preview_url_pattern with {json_url}, {url}, {version}, {site}, and component mappings [{ component, renderer, fallback }]. For the built-in web channel, renderers/fallbacks are Hero, RichText, Carousel, Testimonial, Form, PostList, generic or hidden, plus any component template in the site's active theme.")]
    public Task<string> RegisterChannel(string site, [Description("web, app, email, ...")] string key, string name, string? preview_url_pattern = null,
        [Description("[{ \"component\": \"Gallery\", \"renderer\": \"Carousel\", \"fallback\": \"generic\" }]")] JsonElement? components = null,
        bool dry_run = false, string? idempotency_key = null) =>
        Write("register_channel", dry_run, idempotency_key, (c, o) =>
        {
            List<ComponentMapping>? maps = null;
            if (components is { ValueKind: JsonValueKind.Array } arr)
                maps = arr.EnumerateArray().Select(e => new ComponentMapping(
                    e.GetProperty("component").GetString()!,
                    e.TryGetProperty("renderer", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null,
                    e.TryGetProperty("fallback", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()! : "generic")).ToList();
            return new RegisterChannel(ctx).ExecuteAsync(c, new RegisterChannelInput(site, key, name, preview_url_pattern, maps), o);
        });

    [McpServerTool(Name = "validate_contract", ReadOnly = true), Description("Checks that every component allowed in a zone, or used on a live page, can be rendered (renderer or fallback) by every channel.")]
    public Task<string> ValidateContract(string site) => Read(c => new ValidateContract(ctx).ExecuteAsync(c, site));

    [McpServerTool(Name = "republish_site"), Description("Recompiles every live page and item of a site, e.g. after a schema change.")]
    public Task<string> RepublishSite(string site) => Write("republish_site", false, null, (c, _) => new RepublishSite(ctx).ExecuteAsync(c, site));
}

/// <summary>Admin profile: sites, sections, users, groups, keys, audit, emergencies.</summary>
[McpServerToolType, ToolProfile(Role.Admin)]
public sealed class AdminTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "get_review_policy", ReadOnly = true), Description("The AI review settings that apply to a site: on/off, thresholds per dimension, manual-approval list, spot-check rate, brand guide, policy sources, and whether a review model is configured.")]
    public Task<string> GetReviewPolicy(string site) => Read(c => new GetReviewPolicy(ctx).ExecuteAsync(c, site));

    [McpServerTool(Name = "set_review_policy"), Description("Changes a site's AI review settings (merge patch): { \"enabled\": true, \"thresholds\": { \"intent\": 90, \"brand\": 85, \"policy\": 85 }, \"manual_approval\": { \"new_url\": true, \"url_change\": true, \"schemas\": [\"LegalPage\"], \"paths\": [\"/legal\"] }, \"spot_check_rate\": 0.05, \"brand_guide\": \"...\", \"policy_sources\": [\"/data/...\"] }. Content on the manual-approval list always needs an Approver.")]
    public Task<string> SetReviewPolicy(string site, [Description("Merge patch for the review settings.")] JsonElement patch, bool dry_run = false, string? idempotency_key = null) =>
        Write("set_review_policy", dry_run, idempotency_key, (c, o) => new SetReviewPolicy(ctx).ExecuteAsync(c, new SetReviewPolicyInput(site, Obj(patch)!), o));

    [McpServerTool(Name = "review_config"), Description("The site's agent review rules and brand/policy standards, versioned; a change goes draft → dry run → a different Admin's approval. action: list (site, kind?: every version, newest first, and what applies now) | export (site: the active rules and standards as one JSON document, for git or another site) | propose (site, kind, body or patch, note?: a new draft; see below) | dry_run (config_id, items?, sample?: runs the draft beside the active one on recent pages with recorded scores and code checks, no AI tokens; required before approval) | approve (config_id: activates a dry-run draft; a different Admin than the proposer, needs step-up; earlier reviews keep the version they used) | reject (config_id, reason?) | rollback (site, kind: restores the previously active version; needs step-up) | try (site, item, body?: the path that page would take under the workflow in body, or the active one; reads only, for checking a rule before proposing it). kind is rules, brand or policy. propose kind=rules: body is the full rules JSON, or patch merges into the current rules (thresholds, manual_approval, minor_edit_words, token_budget, shared_usage_limit, allowed_link_domains, product_names, dimensions, spot_check_rate, workflow). workflow sets review paths per class of content: { classes: [{ id, name, match: { schemas, paths, tags }, ai_review, publish: people|auto, bar, approvals (1-3), on_fail: person|return }], otherwise: { publish, approvals, bar } }; classes are checked in order and the first match wins; they match on page type, section or the page's tags only, never on an AI judgement; auto publish needs ai_review on, and without a connected model it goes to a person. kind=brand|policy: sources [{ name, kind: guide|terms|policy, text } or { ref: \"/data/...\" }] are prepared by code into numbered rules, preferred_terms [{use, not}], banned_terms, key_facts [{fact, value, unit, valid_until, source, match}] and ~300-word passages; you can also write rules, terms, names, domains and key_facts directly. To import an export, propose each part as body.")]
    public Task<string> ReviewConfig(
        [Description("list, export, propose, dry_run, approve, reject, rollback or try.")] string action,
        [Description("Site key (list, export, propose, rollback).")] string? site = null,
        [Description("rules, brand or policy (propose, rollback; optional filter for list).")] string? kind = null,
        [Description("Draft id (dry_run, approve, reject).")] string? config_id = null,
        [Description("Full JSON for the new version (propose), or the workflow to try (try).")] JsonElement? body = null,
        [Description("Merge patch onto the active version (propose).")] JsonElement? patch = null,
        [Description("Why (propose: note; reject: reason).")] string? note = null,
        [Description("Item ids or paths to include in the dry run.")] string[]? items = null,
        [Description("Recent pages to sample in the dry run (default 20).")] int sample = 20,
        [Description("Page id, tree path or URL (try).")] string? item = null,
        bool dry_run = false, string? idempotency_key = null)
    {
        string Need(string? value, string param) => string.IsNullOrWhiteSpace(value)
            ? throw new McpException($"review_config action={action} needs {param}.") : value;
        return action.Trim().ToLowerInvariant() switch
        {
            "list" => Read(c => new ListReviewConfigs(ctx).ExecuteAsync(c, Need(site, "site"), kind)),
            "export" => Read(c => new ExportReviewConfig(ctx).ExecuteAsync(c, Need(site, "site"))),
            "propose" => Write("review_config.propose", dry_run, idempotency_key, (c, o) => new ProposeReviewConfig(ctx).ExecuteAsync(c,
                new ProposeReviewConfigInput(Need(site, "site"), Need(kind, "kind"), Obj(body), Obj(patch), note), o)),
            "dry_run" => Write("review_config.dry_run", false, idempotency_key, (c, o) => new DryRunReviewConfig(ctx).ExecuteAsync(c,
                new DryRunInput(Need(config_id, "config_id"), items, sample), o)),
            "approve" => Write("review_config.approve", dry_run, idempotency_key, (c, o) => new ApproveReviewConfig(ctx).ExecuteAsync(c,
                new ConfigDecisionInput(Need(config_id, "config_id")), o)),
            "reject" => Write("review_config.reject", dry_run, idempotency_key, (c, o) => new RejectReviewConfig(ctx).ExecuteAsync(c,
                new ConfigDecisionInput(Need(config_id, "config_id"), note), o)),
            "try" => Read(c => new TryWorkflowPath(ctx).ExecuteAsync(c, new TryPathInput(Need(site, "site"), Need(item, "item"), Obj(body)))),
            "rollback" => Write("review_config.rollback", dry_run, idempotency_key, (c, o) => new RollbackReviewConfig(ctx).ExecuteAsync(c,
                Need(site, "site"), Need(kind, "kind"), o)),
            _ => throw new McpException($"Unknown action '{action}'. Use list, export, propose, dry_run, approve, reject, rollback or try."),
        };
    }

    [McpServerTool(Name = "review_list", ReadOnly = true), Description("Every agent review on the site, newest first: outcome, change classes, failed dimensions, author, tokens and whether AI was used. Filters: outcome (auto_approved, awaiting_approval, returned, superseded), change_class (e.g. \"Text edit with a claim\"), dimension (intent, brand, policy, ui: failed), author (user id), since (ISO date).")]
    public Task<string> ReviewList(string site, string? outcome = null, string? change_class = null, string? dimension = null, string? author = null,
        DateTimeOffset? since = null, int take = 100) =>
        Read(c => new ListReviews(ctx).ExecuteAsync(c, new ReviewListInput(site, outcome, change_class, dimension, author, since, take)));

    [McpServerTool(Name = "review_insights", ReadOnly = true), Description("Agent review health over the last N days: outcomes, AI-free share, tokens per review and this month, return rate per change class and dimension, spot-check disagreement, and open alerts (disagreement over 10%, return rate doubling after an activation, reviews over budget).")]
    public Task<string> ReviewInsights(string site, int days = 30) => Read(c => new GetReviewInsights(ctx).ExecuteAsync(c, site, days));

    [McpServerTool(Name = "dismiss_review_alert"), Description("Dismisses an open review alert after you've looked at it.")]
    public Task<string> DismissReviewAlert(string site, string alert_id, string? idempotency_key = null) =>
        Write("dismiss_review_alert", false, idempotency_key, (c, o) => new DismissReviewAlert(ctx).ExecuteAsync(c, site, alert_id, o));

    [McpServerTool(Name = "manage_site"), Description("Creates a site (action=create; adds /web, /data and default Authors/Approvers/Developers/Admins groups, puts you in Authors, Developers and Admins, and installs the starter package unless packages says otherwise: [] for none) or updates one (action=update), or switches its edition (action=edition, edition=lite|proof: Lite publishes a change when it's submitted and treats AI review as advice scored 0 to 10; Proof uses workflow rules and approvals; content, history and proof records stay as they are). settings is merged: { layout: { nav, footer }, theme: { accent }, policy: { banned_terms }, redirects: { \"/old-path\": \"/new-path\", \"/older\": { to: \"https://…\", status: 302 } } }. Redirects (301 unless status says 302, 307 or 308) are for old addresses that aren't pages; set one to null to remove it; a published site gets the list at once. Use move_page, not this list, to move a page.")]
    public Task<string> ManageSite([Description("create, update or edition")] string action, string key, string? name = null, string[]? domains = null, string[]? locales = null,
        string? default_locale = null, JsonElement? settings = null,
        [Description("create only: built-in packages to install. Leave out for the starter package; [] for none.")] string[]? packages = null,
        [Description("create or edition: lite or proof. A new site is on proof unless it says lite.")] string? edition = null,
        bool dry_run = false, string? idempotency_key = null) =>
        Write("manage_site", dry_run, idempotency_key, (c, o) =>
        {
            var merged = Obj(settings);
            if (action == "create" && edition is not null) { merged ??= new System.Text.Json.Nodes.JsonObject(); merged["edition"] = edition; }
            var input = new SiteInput(key, name, domains, locales, default_locale, merged, packages);
            return action switch
            {
                "create" => (Task<object>)Box(new ManageSite(ctx).CreateAsync(c, input, o)),
                "update" => Box(new ManageSite(ctx).UpdateAsync(c, input, o)),
                "edition" => Box(new ManageSite(ctx).SetEditionAsync(c, key, edition ?? throw new McpException("edition is required: lite or proof."), o)),
                _ => throw new McpException("action must be create, update or edition."),
            };
        });

    [McpServerTool(Name = "create_section"), Description("Creates a top-level section (folder) authors can publish under, e.g. parent /web, slug products.")]
    public Task<string> CreateSection(string site, [Description("Parent tree path (/web, /data) or URL.")] string parent, string slug, string name, bool dry_run = false, string? idempotency_key = null) =>
        Write("create_section", dry_run, idempotency_key, (c, o) => new CreateSection(ctx).ExecuteAsync(c, new SectionInput(site, parent, slug, name), o));

    [McpServerTool(Name = "manage_users"), Description("action=list | invite (email, name; emails an enrolment link) | deactivate (email; ends sign-ins, revokes keys) | reactivate (email) | reset_2fa (email, reason; removes passkeys/authenticator, emails a new invite). Writes need a recent passkey or authenticator check.")]
    public Task<string> ManageUsers(string action, string? email = null, string? name = null, string? reason = null, bool dry_run = false, string? idempotency_key = null) =>
        action == "list"
            ? Read(c => new ManageUsers(ctx).ListAsync(c))
            : Write("manage_users", dry_run, idempotency_key, (c, o) => action switch
            {
                "invite" => (Task<object>)Box(new ManageUsers(ctx).InviteAsync(c, email ?? throw new McpException("email is required."), name ?? email, o)),
                "deactivate" => Box(new ManageUsers(ctx).SetActiveAsync(c, email ?? throw new McpException("email is required."), false, o)),
                "reactivate" => Box(new ManageUsers(ctx).SetActiveAsync(c, email ?? throw new McpException("email is required."), true, o)),
                "reset_2fa" => Box(new ManageUsers(ctx).ResetSignInAsync(c, email ?? throw new McpException("email is required."), reason ?? "", o)),
                _ => throw new McpException("action must be list, invite, deactivate, reactivate or reset_2fa."),
            });

    [McpServerTool(Name = "manage_groups"), Description("action=list (site) | create (site, name, roles) | update (group_id, add_members, remove_members by email, roles). Roles: author, approver, developer, admin, auditor (read-only: proof records and the audit log), visitor. until (ISO 8601), with add_members: their access through this group ends then, e.g. for an outside auditor.")]
    public Task<string> ManageGroups(string action, string? site = null, string? group_id = null, string? name = null, string[]? roles = null,
        string[]? add_members = null, string[]? remove_members = null, DateTimeOffset? until = null, bool dry_run = false, string? idempotency_key = null) =>
        action == "list"
            ? Read(c => new ManageGroups(ctx).ListAsync(c, site))
            : Write("manage_groups", dry_run, idempotency_key, (c, o) => action switch
            {
                "create" => new ManageGroups(ctx).CreateAsync(c, site, name ?? throw new McpException("name is required."), roles ?? [], o),
                "update" => new ManageGroups(ctx).UpdateAsync(c, group_id ?? throw new McpException("group_id is required."), add_members, remove_members, roles, o, until: until),
                _ => throw new McpException("action must be list, create or update."),
            });

    [McpServerTool(Name = "manage_api_keys"), Description("action=issue (email, name, site, days ≤ 90, kind=service) | list (optional email) | revoke (key_id). Service keys are for CI, the Worker and delivery: one site, no publishing. People sign in with OAuth instead of keys. Issued tokens are shown once.")]
    public Task<string> ManageApiKeys(string action, string? email = null, string? name = null, string? site = null, int days = 90, string? key_id = null,
        [Description("service (default) or personal (only where the host allows personal keys).")] string kind = "service", bool dry_run = false) =>
        action == "list"
            ? Read(c => new ManageApiKeys(ctx).ListAsync(c, email))
            : Write("manage_api_keys", dry_run, null, (c, o) => action switch
            {
                "issue" => (Task<object>)Box(new ManageApiKeys(ctx).IssueAsync(c, email ?? c.Email, name ?? "ci", site, days, o, kind)),
                "revoke" => Box(new ManageApiKeys(ctx).RevokeAsync(c, key_id ?? throw new McpException("key_id is required."), o)),
                _ => throw new McpException("action must be issue, list or revoke."),
            });

    [McpServerTool(Name = "manage_prompt_templates"), Description("action=upsert (key, title, body with {placeholders}, roles, starter, sort, active) or usage (counts only). Omit site for built-in templates (global admin).")]
    public Task<string> ManagePromptTemplates(string action, string? site = null, string? key = null, string? title = null, string? body = null,
        string[]? roles = null, bool starter = false, int sort = 100, bool active = true, bool dry_run = false) =>
        action == "usage"
            ? Read(c => new ManagePromptTemplates(ctx).UsageAsync(c, site))
            : action == "upsert"
                ? Write("manage_prompt_templates", dry_run, null, (c, o) => new ManagePromptTemplates(ctx).UpsertAsync(c,
                    new PromptInput(site, key ?? throw new McpException("key is required."), title ?? key, body ?? throw new McpException("body is required."), roles, starter, sort, active), o))
                : throw new McpException("action must be upsert or usage.");

    [McpServerTool(Name = "emergency_unpublish", Destructive = true), Description("Takes content down during an incident, even if live pages use it (force). Always flagged in the audit log; needs a reason.")]
    public Task<string> EmergencyUnpublish(string item, string reason, string? site = null, bool force = false) =>
        Write("emergency_unpublish", false, null, (c, o) => new Unpublish(ctx).ExecuteAsync(c, new UnpublishInput(item, reason, site, force), o, emergency: true));

    [McpServerTool(Name = "emergency_rollback", Destructive = true), Description("Rolls a page back during an incident. Always flagged in the audit log.")]
    public Task<string> EmergencyRollback(string item, string? to_version = null, string? site = null) =>
        Write("emergency_rollback", false, null, (c, o) => new Rollback(ctx).ExecuteAsync(c, new RollbackInput(item, to_version, site), o, emergency: true));

    [McpServerTool(Name = "manage_webhooks"), Description("Webhooks for a site (Admin). action=list (site) | create (site, url, events) | update (webhook_id, url?, events?, active?) | delete (webhook_id) | rotate_secret (webhook_id) | deliveries (webhook_id) | test (webhook_id: sends a ping) | redeliver (webhook_id, delivery_id). Events: site.published, item.published, item.unpublished, version.submitted, version.approved, version.rejected, schema.promoted, or *. HTTPS only; payloads are signed (X-ProofCMS-Signature: t=…,v1=HMAC-SHA256 of \"t.body\"); the secret is shown once. Retries: 1 min, 5 min, 30 min, 2 h, 12 h.")]
    public Task<string> ManageWebhooks(string action, string? site = null, string? webhook_id = null, string? url = null, string[]? events = null, bool? active = null,
        string? delivery_id = null, bool dry_run = false) =>
        action is "list" or "deliveries"
            ? Read(c => action == "list"
                ? Box(new ProofCMS.Services.Webhooks.ManageWebhooks(ctx).ListAsync(c, site ?? throw new McpException("site is required.")))
                : Box(new ProofCMS.Services.Webhooks.ManageWebhooks(ctx).DeliveriesAsync(c, webhook_id ?? throw new McpException("webhook_id is required."))))
            : Write("manage_webhooks", dry_run, null, (c, o) =>
            {
                var w = new ProofCMS.Services.Webhooks.ManageWebhooks(ctx);
                string Id() => webhook_id ?? throw new McpException("webhook_id is required.");
                return action switch
                {
                    "create" => Box(w.CreateAsync(c, site ?? throw new McpException("site is required."), url ?? throw new McpException("url is required."), events ?? [], o)),
                    "update" => Box(w.UpdateAsync(c, Id(), url, events, active, o)),
                    "delete" => Box(w.DeleteAsync(c, Id(), o)),
                    "rotate_secret" => Box(w.RotateSecretAsync(c, Id(), o)),
                    "test" => Box(w.SendAsync(c, Id(), null, o)),
                    "redeliver" => Box(w.SendAsync(c, Id(), delivery_id ?? throw new McpException("delivery_id is required."), o)),
                    _ => throw new McpException("action must be list, create, update, delete, rotate_secret, deliveries, test or redeliver."),
                };
            });

    private static async Task<object> Box<T>(Task<T> t) => (await t)!;
}

/// <summary>Review records: Approvers act on reviews and Admins run the review process, so both read them.</summary>
[McpServerToolType, ToolProfile(Role.Approver, Role.Admin)]
public sealed class ReviewRecordTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "review_record", ReadOnly = true), Description("One agent review in full: outcome and why, change class and signals, checks run and skipped (with why), each dimension's score, threshold and model, each check's evidence, source and reasoning, the rules/standards versions used, tokens and timeline. run_id from review_list, get_review or the approval queue.")]
    public Task<string> ReviewRecord(string run_id) => Read(c => new GetReviewRecord(ctx).ExecuteAsync(c, run_id));

    [McpServerTool(Name = "explain_review_check"), Description("Gets the full reasoning for one model-scored check of a review (re-runs only that check; its tokens are recorded on the review). Code checks already explain themselves.")]
    public Task<string> ExplainReviewCheck(string run_id, [Description("intent, brand or policy")] string dimension, [Description("The check's name as review_record shows it.")] string check,
        string? idempotency_key = null) =>
        Write("explain_review_check", false, idempotency_key, (c, o) => new ExplainReviewCheck(ctx).ExecuteAsync(c, new ExplainInput(run_id, dimension, check), o));

}

/// <summary>Proof records: the signed record of every version that went live, and later events about it. Read-only.
/// Authors, Approvers, Admins and Auditors may read them (the service checks). On /mcp (Studio) for everyone, and on the Approver and
/// Auditor endpoints; the Author and Admin endpoints are at their tool budget, so Authors and Admins use /mcp.</summary>
[McpServerToolType, ToolProfile]
public sealed class ProofTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [ShownOn(Role.Approver, Role.Auditor)]
    [McpServerTool(Name = "get_proof", ReadOnly = true), Description("The proof record of a live page: what went live, what it was asked to do (the brief), who or what wrote it, each factual claim and what backed it (key fact, source passage, general knowledge, or not traced), the review with scores and checks, and who or what approved it and how they confirmed. Also its hash, the previous record's hash, the signing key and whether it verifies, and later events (unpublished, spot checks). Use it to answer \"why is this page live?\". reference: a record number (PR-0042), a record id, a version id, or a page (its live version's record).")]
    public Task<string> GetProof(string site, string reference) => Read(c => new ProofCMS.Services.Proof.GetProof(ctx).ExecuteAsync(c, site, reference));

    [ShownOn(Role.Approver, Role.Auditor)]
    [McpServerTool(Name = "list_proofs", ReadOnly = true), Description("A site's proof records, newest first. Filters: kind (published, rolled_back, unpublished, spot_check), approval (auto = published on its own under a rule, people = approved by people), item (a page), from/to (ISO 8601). Page with before (the next value returned).")]
    public Task<string> ListProofs(string site, string? kind = null, string? approval = null, string? item = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        long? before = null, int take = 50) =>
        Read(c => new ProofCMS.Services.Proof.ListProofs(ctx).ExecuteAsync(c, site, kind, approval, item, from, to, before, take));

    [ShownOn(Role.Approver, Role.Auditor)]
    [McpServerTool(Name = "verify_proof", ReadOnly = true), Description("Checks proof records: that each record's content matches its hash, its signature verifies with the published key, and it links to the record before it. Pass record (PR-0042, an id, or a page) for one record; leave it out to check the site's whole chain. Names every record that fails and why.")]
    public Task<string> VerifyProof(string site, string? record = null) => Read(c => new ProofCMS.Services.Proof.VerifyProof(ctx).ExecuteAsync(c, site, record));

    [ShownOn(Role.Approver, Role.Auditor)]
    [McpServerTool(Name = "proof_trust", ReadOnly = true), Description("How far to trust the AI on a site over the last N days (default 30), from proof records: how many changes went live, how many published on their own, how many people sent back, spot checks and how often people disagreed with the AI (with each disagreement), changes per week by path, and who wrote what went live (AI clients and people).")]
    public Task<string> ProofTrust(string site, int days = 30) => Read(c => new ProofCMS.Services.Proof.ProofTrust(ctx).ExecuteAsync(c, site, days));

    // Approvers export from Studio (/mcp); their endpoint is at its tool budget.
    [ShownOn(Role.Auditor)]
    [McpServerTool(Name = "export_proofs", ReadOnly = true), Description("Exports proof records for an auditor or an archive, and writes the export to the audit log. One record (record: PR-0042, an id or a page; format json, print or zip), or a period as the files of a ZIP (month: 2026-12, or from/to; optional section: a path such as /web/blog): one file per record with the exact signed text, index.csv, keys.json and a README on checking them offline. people: names (default) or ids (Admins only, for exports that leave the company; the signature covers the text with names, so an ids copy can't be checked against it). Returns the files; Studio packs them.")]
    public Task<string> ExportProofs(string site, string? record = null, string? month = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        string? section = null, string people = "names", string format = "zip") =>
        Read(c => new ProofCMS.Services.Proof.ExportProofs(ctx).ExecuteAsync(c, site, record, month, from, to, section, people, format));
}

/// <summary>The audit log: Admins and Auditors (Auditors see every entry on their site, read-only).</summary>
[McpServerToolType, ToolProfile(Role.Admin, Role.Auditor)]
public sealed class AuditTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "audit_log", ReadOnly = true), Description("Searches activity by site, user email, item or agent.")]
    public Task<string> AuditLog(string? site = null, string? user_email = null, string? item = null, string? agent = null, int take = 50) =>
        Read(c => new AuditLog(ctx).ExecuteAsync(c, site, user_email, item, agent, take));
}

/// <summary>What visitors sent through published forms. Personal data, so only Approvers and Admins see it, and every read is audited.</summary>
[McpServerToolType, ToolProfile(Role.Approver, Role.Admin)]
public sealed class FormSubmissionTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "list_form_submissions", ReadOnly = true), Description("Answers visitors sent through published forms, newest first. Filter by form (the shared Form item, or the page holding an inline Form block plus block_id) and since (ISO 8601). Each read is recorded in the audit log.")]
    public Task<string> ListFormSubmissions(string site, [Description("Item id or path of a shared Form item, or of the page holding the form.")] string? form = null,
        [Description("Block id of an inline Form block on that page.")] string? block_id = null, DateTimeOffset? since = null, int take = 50) =>
        Read(c => new ProofCMS.Services.Submissions.ListFormSubmissions(ctx).ExecuteAsync(c, site, form, block_id, since, take));

    [McpServerTool(Name = "delete_form_submissions", Destructive = true), Description("Deletes form submissions for good, e.g. when someone asks for their data to be erased. Only call this when the person has explicitly asked. Audited.")]
    public Task<string> DeleteFormSubmissions(string site, [Description("Submission ids (fsub_…) from list_form_submissions.")] string[] ids,
        [Description("Validate and show what would happen without changing anything.")] bool dry_run = false, string? idempotency_key = null) =>
        Write("delete_form_submissions", dry_run, idempotency_key, (c, o) => new ProofCMS.Services.Submissions.DeleteFormSubmissions(ctx).ExecuteAsync(c, site, ids, o));
}

/// <summary>Site themes: Developers build them and Admins switch sites between them, so both get the tool.</summary>
[McpServerToolType, ToolProfile(Role.Developer, Role.Admin)]
public sealed class ThemeTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "manage_themes"), Description("A site's own themes (Developer or Admin of the site). action=list (site): built-in themes, the site's themes and versions, and which one is active | validate (site, files): checks a theme without storing it | upload (site, files): checks and stores it as the theme's next version; the site doesn't change | preview (site, name, version?, page): a signed link showing one page's latest draft in that theme | activate (site, name, version?): switches the site (needs step-up) and republishes every live page. files is an object of path → content: theme.json ({ \"name\", \"description\", \"extends\" }), layout.liquid, block.liquid, components/{Type}.liquid, snippets/{name}.liquid and assets/… (css, js, svg as text; woff, woff2, png, ico as base64). Link assets with {{ 'site.css' | asset_url }}. Read the themes skill first.")]
    public Task<string> ManageThemes([Description("list, validate, upload, preview or activate")] string action, string site,
        [Description("Theme files, path → content.")] JsonElement? files = null, string? name = null, int? version = null,
        [Description("Page item id or path, for preview.")] string? page = null, bool dry_run = false, string? idempotency_key = null)
    {
        var themes = new ProofCMS.Services.Themes.ManageThemes(ctx);
        Dictionary<string, string> Files() =>
            (Obj(files) ?? throw new McpException("files is required: an object of path → file content."))
            .ToDictionary(f => f.Key, f => f.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var str) ? str
                : throw new McpException($"{f.Key}: the content must be a string (binary assets as base64)."));
        string Name() => name ?? throw new McpException("name is required.");
        return action switch
        {
            "list" => Read(c => themes.ListAsync(c, site)),
            "validate" => Read(c => themes.ValidateAsync(c, site, Files())),
            "preview" => Read(c => themes.PreviewAsync(c, site, Name(), version, page ?? throw new McpException("page is required."))),
            "upload" => Write("manage_themes", dry_run, idempotency_key, (c, o) => themes.UploadAsync(c, site, Files(), o)),
            "activate" => Write("manage_themes", dry_run, idempotency_key, (c, o) => themes.ActivateAsync(c, site, Name(), version, o)),
            _ => throw new McpException("action must be list, validate, upload, preview or activate."),
        };
    }
}

/// <summary>Content packages: Developers install and upgrade them; Admins see what a site has installed.</summary>
[McpServerToolType, ToolProfile(Role.Developer, Role.Admin)]
public sealed class PackageTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "manage_packages"), Description("Content packages: schemas, prompt templates and a theme layer shipped together as data (JSON, Liquid, Markdown). action=list (site): installed packages and the built-in ones | install (site, name or files): adds the package's schemas (saved and promoted), prompts and theme layer in one step | upgrade (site, name or files, accept_breaking?): moves to a newer version; a minor or patch version may only add, a major version may change or remove, and changes to schemas that items use wait for accept_breaking | uninstall (site, name): refused while items use its schemas; deprecates them, switches its prompts off and keeps its theme. install, upgrade and uninstall need the Developer role; run them with dry_run first to see the plan. files is an object of path → content: package.json ({ name, version, description, requires { features }, schemas [keys in install order], theme { extends } }), schemas/{Key}.json ({ name, kind, schema }), prompts/{key}.md and theme/…. Read the packages skill first.")]
    public Task<string> ManagePackages([Description("list, install, upgrade or uninstall")] string action, string site,
        [Description("A built-in package's name (list shows them), or the name of an installed package.")] string? name = null,
        [Description("An uploaded package's files, path → content. Leave out to use the built-in package called name.")] JsonElement? files = null,
        [Description("Upgrade only: go ahead with changes that affect existing items (check the dry_run plan first).")] bool accept_breaking = false,
        bool dry_run = false, string? idempotency_key = null)
    {
        var packages = new ProofCMS.Services.Packages.ManagePackages(ctx);
        Dictionary<string, string>? Files() =>
            Obj(files)?.ToDictionary(f => f.Key, f => f.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var str) ? str
                : throw new McpException($"{f.Key}: the content must be a string."));
        string Name() => name ?? throw new McpException("name is required.");
        return action switch
        {
            "list" => Read(c => packages.ListAsync(c, site)),
            "install" => Write("manage_packages", dry_run, idempotency_key, (c, o) => packages.InstallAsync(c, site, name, Files(), o)),
            "upgrade" => Write("manage_packages", dry_run, idempotency_key, (c, o) => packages.UpgradeAsync(c, site, name, Files(), accept_breaking, o)),
            "uninstall" => Write("manage_packages", dry_run, idempotency_key, (c, o) => packages.UninstallAsync(c, site, Name(), o)),
            _ => throw new McpException("action must be list, install, upgrade or uninstall."),
        };
    }
}

/// <summary>Studio's Admin area: people and roles, AI agents, for one site. Site Admins only (the services check). Only on /mcp, which Studio
/// uses; the Admin endpoint is at its tool budget, and manage_users, manage_groups and audit_log cover the same ground there.</summary>
[McpServerToolType, ToolProfile]
public sealed class SiteAdminViewTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [ShownOn]
    [McpServerTool(Name = "site_people", ReadOnly = true), Description("Everyone with a role on a site: name, email, roles (and the group that gives each, with any end date), how they sign in (passkey, authenticator app, or not set up yet), and the site's group for each role. Site Admins only. Change roles with manage_groups, invite with manage_users.")]
    public Task<string> SitePeople(string site) => Read(c => new ProofCMS.Services.Admin.SitePeople(ctx).ExecuteAsync(c, site));

    [ShownOn]
    [McpServerTool(Name = "ai_agents", ReadOnly = true), Description("The AI clients that changed content on a site this month (from the audit log), how many changes and people, when last seen and what they may do; plus ProofCMS's review agent and publisher. Site Admins only.")]
    public Task<string> AiAgents(string site) => Read(c => new ProofCMS.Services.Admin.AiAgents(ctx).ExecuteAsync(c, site));
}

/// <summary>"Change something everywhere": find text on every page and shared item, then send the change as one change set that a person approves or
/// sends back as a whole and that publishes in one job. Only on /mcp, which Studio uses; the role endpoints are at their tool budget.</summary>
[McpServerToolType, ToolProfile]
public sealed class ChangeSetTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [ShownOn]
    [McpServerTool(Name = "find_everywhere", ReadOnly = true), Description("Finds exact text (a name, price or link text) in every page and shared item on a site, and shows each place with the text before and after it would change to replace. Status per place: ready, draft (unsent edits there would go with the change) or in_review (waiting for approval, can't change now). Where the new text starts with the old (a rename that adds words), places already changed are skipped. Then send the places to keep with change_set action=create.")]
    public Task<string> FindEverywhere(string site, string find, string replace, bool match_case = true) =>
        Read(c => new ProofCMS.Services.ChangeSets.FindEverywhere(ctx).ExecuteAsync(c, site, find, replace, match_case));

    [ShownOn]
    [McpServerTool(Name = "change_set"), Description("Change sets: one text change in many items, approved, sent back or withdrawn as a whole, and published in one job. action=create (site, find, replace, items: the item ids to change, title, note, left_out: item id → why it stays) changes the drafts and sends them to a person (never published by AI on its own) | list (site, status: pending, published, sent_back, withdrawn, all) | get (id) | approve (id, note; publishes the set once every item has the approvals its rules need; asks for a passkey) | send_back (id, note required) | withdraw (id; the author). A version in a pending set can't be approved, sent back or withdrawn on its own.")]
    public Task<string> ChangeSet(string action, string? site = null, string? id = null, string? find = null, string? replace = null, string[]? items = null,
        string? title = null, string? note = null, Dictionary<string, string>? left_out = null, string? status = null, bool match_case = true, bool dry_run = false,
        string? idempotency_key = null) =>
        action switch
        {
            "list" => Read(c => new ProofCMS.Services.ChangeSets.ChangeSetQueries(ctx).ListAsync(c, site ?? throw new McpException("site is required."), status)),
            "get" => Read(c => new ProofCMS.Services.ChangeSets.ChangeSetQueries(ctx).GetAsync(c, id ?? throw new McpException("id is required."))),
            "create" => Write("change_set", dry_run, idempotency_key, (c, o) => new ProofCMS.Services.ChangeSets.CreateChangeSet(ctx).ExecuteAsync(c,
                new ProofCMS.Services.ChangeSets.ChangeSetInput(site ?? throw new McpException("site is required."), find ?? throw new McpException("find is required."),
                    replace ?? throw new McpException("replace is required."), items ?? [], title, note, left_out, match_case), o)),
            "approve" or "send_back" or "withdraw" => Write("change_set", dry_run, idempotency_key, (c, o) =>
                new ProofCMS.Services.ChangeSets.DecideChangeSet(ctx).ExecuteAsync(c, id ?? throw new McpException("id is required."), action, note, o)),
            _ => throw new McpException("action must be create, list, get, approve, send_back or withdraw."),
        };
}

/// <summary>AI Jobs: one instruction over many items, planned and approved before any model runs. Only on /mcp, like change sets.</summary>
[McpServerToolType, ToolProfile]
public sealed class AiJobTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [ShownOn]
    [McpServerTool(Name = "ai_jobs"), Description("AI Jobs: one instruction run over many live items, such as writing the missing search descriptions. action=plan (site, instruction, target: description or field:{key}, schema, path, only_empty (default true), max ≤ 100, title) lists the items it would change and what each has now; nothing runs yet | approve (id; on Lite anyone who may submit, on Proof another Approver) lets the Worker write each item into a new draft | get (id) shows each item's before and after | list (site) | publish (id; Lite: every draft goes live in one publish; Proof: sent to a person as one change set) | roll_back (id; a published job, back to what was live before; asks for a passkey) | cancel (id). Items with a draft in progress are left out, so a job never publishes unfinished work.")]
    public Task<string> AiJobs(string action, string? site = null, string? id = null, string? instruction = null, string? target = null, string? schema = null,
        string? path = null, bool only_empty = true, int max = 50, string? title = null, bool dry_run = false, string? idempotency_key = null)
    {
        var jobs = new ProofCMS.Services.Jobs.AiJobs(ctx);
        string Id() => id ?? throw new McpException("id is required.");
        return action switch
        {
            "list" => Read(c => jobs.ListAsync(c, site ?? throw new McpException("site is required."))),
            "get" => Read(c => jobs.GetAsync(c, Id())),
            "plan" => Write("ai_jobs", dry_run, idempotency_key, (c, o) => jobs.PlanAsync(c, new ProofCMS.Services.Jobs.AiJobInput(
                site ?? throw new McpException("site is required."), instruction ?? throw new McpException("instruction is required."),
                target ?? "description", schema, path, only_empty, max, title), o)),
            "approve" => Write("ai_jobs", dry_run, idempotency_key, (c, o) => jobs.ApproveAsync(c, Id(), o)),
            "cancel" => Write("ai_jobs", dry_run, idempotency_key, (c, o) => jobs.CancelAsync(c, Id(), o)),
            "publish" => Write("ai_jobs", dry_run, idempotency_key, (c, o) => jobs.PublishAsync(c, Id(), o)),
            "roll_back" => Write("ai_jobs", dry_run, idempotency_key, (c, o) => jobs.RollBackAsync(c, Id(), o)),
            _ => throw new McpException("action must be plan, approve, get, list, publish, roll_back or cancel."),
        };
    }
}

/// <summary>Studio's Media and Forms screens. Only on /mcp; the role endpoints are at their tool budget.</summary>
[McpServerToolType, ToolProfile]
public sealed class LibraryTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [ShownOn]
    [McpServerTool(Name = "media_library", ReadOnly = true), Description("Every image and file on a site: where it's used on live pages, whether it's live, and whether its alt text is written (images without alt text are flagged). Upload with upload_media.")]
    public Task<string> MediaLibrary(string site) => Read(c => new ProofCMS.Services.Library.MediaLibrary(ctx).ExecuteAsync(c, site));

    [ShownOn]
    [McpServerTool(Name = "content_health", ReadOnly = true), Description("What needs attention on a site: live pages with no or over-long search description (and the share that have one), images with no alt text, drafts untouched for 30 days, drafts returned by the AI Agent, and changes waiting for a person. Each check has a count, up to 20 of the items and a way to fix it: for missing descriptions, plan an AI Job with ai_jobs action=plan target=description (a person approves it before it runs).")]
    public Task<string> ContentHealth(string site) => Read(c => new ProofCMS.Services.Library.ContentHealth(ctx).ExecuteAsync(c, site));

    [ShownOn]
    [McpServerTool(Name = "forms_overview", ReadOnly = true), Description("Every form on a site (shared Form items, and Form blocks on pages), whether it's live, and for Approvers and Admins how many answers came in over the last 7 days and in all (counting is recorded in the audit log). Read the answers with list_form_submissions.")]
    public Task<string> FormsOverview(string site) => Read(c => new ProofCMS.Services.Library.FormsOverview(ctx).ExecuteAsync(c, site));
}

/// <summary>
/// Import packages: moving a site's content in is set-up work, so the tool sits with the Developer tools (the Admin endpoint is
/// full). It writes drafts, so the caller also needs the Author role on the site.
/// </summary>
[McpServerToolType, ToolProfile(Role.Developer)]
public sealed class ImportTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    [McpServerTool(Name = "import_package"), Description("Brings content from another site into this one as drafts, from an import package (docs/import-package): import.json, items/**.json (one page, content item or media item each) and media/ files, each with its metadata JSON beside it. action=validate (site, files or zip_base64): checks every item against the site (schemas, zones, references, URLs, files) and returns the report; writes nothing | import (site, files or zip_base64): the same checks, then writes every item as a draft, all or nothing; returns the batch id | submit (batch, only_published_before?, note?): submits the batch's drafts in link order (a Lite site publishes them as it goes) | undo (batch, dry_run?, force?): archives the batch's drafts that nobody has published or changed and frees their URLs | list (site): the site's imports | status (batch): an import's stored report. files is path → content: JSON files as objects or text, media files as base64. Larger packages go through Studio's Import screen. Writing drafts needs the Author role on the site as well; submit needs it too. Read the importing skill first.")]
    public Task<string> ImportPackage([Description("validate, import, submit, undo, list or status")] string action,
        [Description("Site key (validate, import, list).")] string? site = null,
        [Description("The package's files, path → content, e.g. { \"import.json\": { … }, \"items/posts/a.json\": { … }, \"media/a.png\": \"<base64>\", \"media/a.png.json\": { … } }.")] JsonElement? files = null,
        [Description("The package as a .zip, base64-encoded, instead of files.")] string? zip_base64 = null,
        [Description("Batch id from import (submit, undo, status).")] string? batch = null,
        [Description("submit: only items that were published on the old site (source.status).")] bool only_published_before = false,
        [Description("submit: the note sent with each submission.")] string? note = null,
        [Description("undo: remove items even if someone changed them since.")] bool force = false,
        [Description("undo: show what would be removed.")] bool dry_run = false, string? idempotency_key = null)
    {
        string Site() => site ?? throw new McpException("site is required.");
        string Batch() => batch ?? throw new McpException("batch is required: the id import returned (list shows them).");
        ProofCMS.Services.Import.ImportPackage Package()
        {
            if (!string.IsNullOrWhiteSpace(zip_base64))
            {
                var b64 = zip_base64.Contains(',', StringComparison.Ordinal) && zip_base64.StartsWith("data:", StringComparison.Ordinal) ? zip_base64[(zip_base64.IndexOf(',') + 1)..] : zip_base64;
                try { return ProofCMS.Services.Import.ImportPackage.FromZip(Convert.FromBase64String(b64)); }
                catch (FormatException) { throw new McpException("zip_base64 isn't valid base64."); }
            }
            var obj = Obj(files) ?? throw new McpException("Give the package as files (path → content) or zip_base64.");
            var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (path, value) in obj)
            {
                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    bytes[path] = System.Text.Encoding.UTF8.GetBytes(value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var text) ? text : value?.ToJsonString() ?? "null");
                else if (value is System.Text.Json.Nodes.JsonValue fv && fv.TryGetValue<string>(out var b64))
                {
                    if (b64.StartsWith("data:", StringComparison.Ordinal) && b64.Contains(',', StringComparison.Ordinal)) b64 = b64[(b64.IndexOf(',') + 1)..];
                    try { bytes[path] = Convert.FromBase64String(b64); }
                    catch (FormatException) { throw new McpException($"{path}: a media file's content must be base64."); }
                }
                else throw new McpException($"{path}: a media file's content must be a base64 string.");
            }
            return ProofCMS.Services.Import.ImportPackage.Read(bytes);
        }
        static object Result(ProofCMS.Services.Import.ImportReport r) => new { summary = r.Summary(), batch_id = r.Committed || r.Action != "import" ? r.BatchId : null, report = r, markdown = r.ToMarkdown() };
        return action switch
        {
            "validate" => Read(async c => Result(await new ProofCMS.Services.Import.PackageImport(ctx).ExecuteAsync(c, Site(), Package(), dryRun: true))),
            "import" => Write("import_package", false, idempotency_key, async (c, _) => Result(await new ProofCMS.Services.Import.PackageImport(ctx).ExecuteAsync(c, Site(), Package(), dryRun: false))),
            "submit" => Write("import_package", false, idempotency_key, async (c, _) => Result(await new ProofCMS.Services.Import.ImportSubmit(ctx).ExecuteAsync(c, Batch(), note, only_published_before))),
            "undo" => Write("import_package", dry_run, idempotency_key, async (c, _) => Result(await new ProofCMS.Services.Import.ImportUndo(ctx).ExecuteAsync(c, Batch(), dry_run, force))),
            "list" => Read(c => new ProofCMS.Services.Import.ImportBatches(ctx).ListAsync(c, Site())),
            "status" => Read(async c => Result(await new ProofCMS.Services.Import.ImportBatches(ctx).GetAsync(c, Batch()))),
            _ => throw new McpException("action must be validate, import, submit, undo, list or status."),
        };
    }
}
