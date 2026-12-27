using System.ComponentModel;
using System.Text.Json;
using ProofCMS.Core;
using ProofCMS.Repository;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ModelContextProtocol.Server;

namespace ProofCMS.MCP.Tools;

/// <summary>
/// Author profile. Flow for a new page: propose_page → confirm with the user → create_page (with a brief) → get_preview → submit_for_approval
/// → get_review. With agent review on, AI agents score the draft; it publishes by itself, comes back as returned with reasons, or goes to an Approver.
/// Every write takes dry_run and idempotency_key and returns a one-line summary plus a diff.
/// </summary>
[McpServerToolType, ToolProfile(Role.Author)]
public sealed class AuthorTools(IHttpContextAccessor http, IStore store, CmsContext ctx) : ToolBase(http, store)
{
    private const string DryRun = "Validate and show the diff without saving.";
    private const string Folder = "Folder under /data/{schema}/ to put it in, e.g. products or products/shoes (made if missing). Omit for the top.";
    private const string Idem = "Optional key; repeating a call with the same key returns the first result.";
    private const string Brief = "What the author asked for, so AI review can score intent: { \"audience\": \"...\", \"purpose\": \"what the reader should know or do\", \"key_points\": [\"...\"], \"call_to_action\": \"...\", \"length_and_format\": \"...\", \"sources\": [\"itm_... or /data/... of approved source documents\"], \"embargo_until\": \"ISO 8601\", \"expires_at\": \"ISO 8601\" }. Fill it from the conversation; ask only for what's missing.";

    [McpServerTool(Name = "propose_page", ReadOnly = true), Description("From a brief, proposes URL, parent, page schema and zones, and checks that the URL is free (with alternatives if not). Writes nothing. Ask the user to confirm URL, title and description before create_page.")]
    public Task<string> ProposePage(string site,
        [Description("Desired URL, e.g. /products/cloud-x. Derived from title if omitted.")] string? url = null,
        string? title = null,
        [Description("Meta description, 160 characters or fewer.")] string? description = null,
        [Description("Preferred page schema key.")] string? schema = null) =>
        Read(c => new ProposePage(ctx).ExecuteAsync(c, new ProposePageInput(site, url, title, description, schema)));

    [McpServerTool(Name = "create_page"), Description("Creates a page as a Draft from a confirmed proposal. fields holds page fields and zones: { \"zones\": { \"main\": [ { \"id\": \"b1\", \"type\": \"RichText\", \"inline\": { \"body\": \"...\" } }, { \"id\": \"b2\", \"type\": \"Testimonial\", \"ref\": \"itm_...\" } ] } }. Validates against the schema, zones and component registry.")]
    public Task<string> CreatePage(string site, string url, string title, string description,
        [Description("Page schema key from propose_page.")] string schema,
        [Description("Page fields and zones (JSON object).")] JsonElement? fields = null,
        string? locale = null,
        [Description(Brief)] JsonElement? brief = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("create_page", dry_run, idempotency_key, (c, o) => new CreatePage(ctx).ExecuteAsync(c, new CreatePageInput(site, url, title, description, schema, Obj(fields), locale, Obj(brief)), o));

    [McpServerTool(Name = "propose_content", ReadOnly = true), Description("For reusable content under Data: lists fitting schemas, where the item would live, and similar existing items to reuse instead. Writes nothing.")]
    public Task<string> ProposeContent(string site, string? schema = null, [Description("Working name of the item.")] string? name = null) =>
        Read(c => new ProposeContent(ctx).ExecuteAsync(c, new ProposeContentInput(site, schema, name)));

    [McpServerTool(Name = "create_item"), Description("Creates a reusable content item, shared component instance (e.g. a Carousel used on several pages) or media item as a Draft under /data/{schema}/ (or a folder in it). Reference it from pages with { \"ref\": \"itm_...\" }.")]
    public Task<string> CreateItem(string site, [Description("Content, component or media schema key.")] string schema, string name,
        [Description("Field data (JSON object).")] JsonElement fields, string? slug = null, string? locale = null,
        [Description(Brief)] JsonElement? brief = null,
        [Description(Folder)] string? folder = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("create_item", dry_run, idempotency_key, (c, o) => new CreateItem(ctx).ExecuteAsync(c, new CreateItemInput(site, schema, name, Obj(fields)!, slug, locale, Obj(brief), folder), o));

    [McpServerTool(Name = "upload_media"), Description("Uploads an image (JPEG, PNG, GIF, WebP, AVIF) or PDF and creates a media item for it as a Draft under /data/{schema}/ (or a folder in it); with item, puts the new file in that media item's draft instead. Use the item on pages like any media: { \"image\": { \"ref\": \"itm_...\" } } (a ref may override alt for one use). The file's url is stored as media:{file}; previews show it from ProofCMS and publishing copies it to the published store (S3 + CloudFront in production) and links it by its public URL. Width and height are filled in for images. Ask the user for alt text that describes the image.")]
    public Task<string> UploadMedia(string site,
        [Description("Original file name, e.g. team-photo.jpg; used for the stored name and the item name.")] string file_name,
        [Description("The file's bytes, base64-encoded (a data: URL also works). Up to 10 MB unless the host sets ProofCMS:Media:MaxBytes.")] string content_base64,
        [Description("Alt text: what the image shows, for screen readers. Required by the Image schema.")] string? alt = null,
        [Description("Item name; derived from file_name if omitted.")] string? name = null,
        [Description("Other media fields, e.g. { \"credit\": \"...\" }.")] JsonElement? fields = null,
        [Description("Media schema key.")] string schema = "Image", string? slug = null,
        [Description("Existing media item (id or path) whose file to replace in a new draft.")] string? item = null,
        [Description(Folder)] string? folder = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("upload_media", dry_run, idempotency_key, (c, o) => new UploadMedia(ctx).ExecuteAsync(c,
            new UploadMediaInput(site, file_name, content_base64, alt, name, Obj(fields), schema, slug, item, folder), o));

    [McpServerTool(Name = "update_draft"), Description("Applies a JSON merge patch to the item's draft (null deletes a field; arrays are replaced whole). Starts a new draft if the item is published. Use edit_blocks for zone changes.")]
    public Task<string> UpdateDraft([Description("Item id, tree path or page URL.")] string item,
        [Description("Merge patch for fields.")] JsonElement? fields = null, string? title = null, string? description = null, string? site = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("update_draft", dry_run, idempotency_key, (c, o) => new UpdateDraft(ctx).ExecuteAsync(c, new UpdateDraftInput(item, Obj(fields), title, description, site), o));

    [McpServerTool(Name = "open_block_editor", ReadOnly = true), McpMeta("ui", JsonValue = Apps.AppServer.EditorToolMeta), McpMeta("ui/resourceUri", Apps.AppServer.EditorUri)]
    [Description("Opens one block of a page in ProofCMS's form editor, inside the chat where the client shows MCP apps: a form generated from the component's schema, with its look (variant) picker. The author edits and presses Save there, which calls edit_blocks (action update) as them. Use it when the author wants to change a block by hand. Returns the schema, the block's current data and how it saves; clients without apps can use that with edit_blocks. Shared blocks open with open_item_editor on their item.")]
    public Task<string> OpenBlockEditor([Description("Page id, tree path or URL.")] string item, [Description("The block's id, e.g. b1 (get_item lists them).")] string block_id, string? site = null) =>
        Read(c => new OpenBlockEditor(ctx).ExecuteAsync(c, new OpenBlockEditorInput(item, block_id, site)));

    [McpServerTool(Name = "open_item_editor", ReadOnly = true), McpMeta("ui", JsonValue = Apps.AppServer.EditorToolMeta), McpMeta("ui/resourceUri", Apps.AppServer.EditorUri)]
    [Description("Opens an item's fields in ProofCMS's form editor, inside the chat where the client shows MCP apps: a page's own fields (not its zones; use open_block_editor for blocks) or a shared content item such as a Testimonial. Save calls update_draft with a merge patch as the author. Returns the schema, the current draft fields and how it saves.")]
    public Task<string> OpenItemEditor([Description("Item id, tree path or URL.")] string item, string? site = null) =>
        Read(c => new OpenItemEditor(ctx).ExecuteAsync(c, new OpenItemEditorInput(item, site)));

    [McpServerTool(Name = "edit_blocks"), Description("Use this for natural-language page component requests such as 'add a carousel to the home page', 'add a form to /contact', 'change the hero', 'move this block', or 'remove the testimonial'. First resolve the page and read search_components plus get_schema for the exact component fields and allowed zone; then set action=add/update/move/remove/promote/detach. add needs item, zone, type and exactly one of inline or ref; inline is a JSON object matching the component's get_schema JSON Schema. update needs block_id and replaces inline whole or sets variant. move needs block_id and position/after/to_zone. remove needs block_id. checks the zone allow-list and component schema before saving.")]
    public Task<string> EditBlocks(
        [Description("Page item id, tree path or URL.")] string item,
        [Description("add, update, move, remove, promote or detach.")] string action,
        [Description("Block id (update, move, remove, promote, detach).")] string? block_id = null,
        [Description("Zone (add).")] string? zone = null,
        [Description("Component key, e.g. Carousel (add).")] string? type = null,
        [Description("Inline block data, a JSON object (add; update replaces the whole object).")] JsonElement? inline = null,
        [Description("Shared item id (add).")] string? @ref = null,
        [Description("0-based index; default end of zone (add, move).")] int? position = null,
        [Description("Put after this block id (add, move).")] string? after = null,
        [Description("Target zone (move).")] string? to_zone = null,
        [Description("Name for the new shared item (promote).")] string? name = null,
        [Description("Slug for the new shared item (promote).")] string? slug = null,
        [Description("Variant, one of the component's x-variants; \"\" removes it (update).")] string? variant = null,
        string? site = null, [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null)
    {
        string Need(string? value, string param) => string.IsNullOrWhiteSpace(value)
            ? throw new ModelContextProtocol.McpException($"edit_blocks action={action} needs {param}.") : value;
        return action.Trim().ToLowerInvariant() switch
        {
            "add" => Write("edit_blocks.add", dry_run, idempotency_key, (c, o) => new AddBlock(ctx).ExecuteAsync(c,
                new AddBlockInput(item, Need(zone, "zone"), Need(type, "type"), Obj(inline), @ref, position, after, site), o)),
            "update" => Write("edit_blocks.update", dry_run, idempotency_key, (c, o) => new UpdateBlock(ctx).ExecuteAsync(c,
                new UpdateBlockInput(item, Need(block_id, "block_id"), Obj(inline), variant, site), o)),
            "move" => Write("edit_blocks.move", dry_run, idempotency_key, (c, o) => new MoveBlock(ctx).ExecuteAsync(c,
                new MoveBlockInput(item, Need(block_id, "block_id"), to_zone, position, after, site), o)),
            "remove" => Write("edit_blocks.remove", dry_run, idempotency_key, (c, o) => new RemoveBlock(ctx).ExecuteAsync(c,
                new RemoveBlockInput(item, Need(block_id, "block_id"), site), o)),
            "promote" => Write("edit_blocks.promote", dry_run, idempotency_key, (c, o) => new PromoteBlock(ctx).ExecuteAsync(c,
                new PromoteBlockInput(item, Need(block_id, "block_id"), Need(name, "name"), slug, site), o)),
            "detach" => Write("edit_blocks.detach", dry_run, idempotency_key, (c, o) => new DetachBlock(ctx).ExecuteAsync(c,
                new DetachBlockInput(item, Need(block_id, "block_id"), site), o)),
            _ => throw new ModelContextProtocol.McpException($"Unknown action '{action}'. Use add, update, move, remove, promote or detach."),
        };
    }

    [McpServerTool(Name = "move_page"), Description("Changes a page's URL and parent (descendants move with it) and creates 301 redirects from the old URLs. For shared content or media (or a folder of them), pass folder instead of new_url to file it in another folder of its type: products, products/shoes, or / for the top; missing folders are made. Pages use those items by id, so nothing else changes.")]
    public Task<string> MovePage(string item, [Description("For a page: its new URL, e.g. /products/new-name.")] string? new_url = null, string? site = null,
        [Description("For shared content or media: the folder under /data/{schema}/ to move it into (made if missing), or / for the top.")] string? folder = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("move_page", dry_run, idempotency_key, (c, o) => new MovePage(ctx).ExecuteAsync(c, new MovePageInput(item, new_url, site, folder), o));

    [McpServerTool(Name = "set_seo"), Description("Sets title tag, meta description, Open Graph tags (keys like og:image) and structured_data (JSON-LD) on a page draft.")]
    public Task<string> SetSeo(string item, string? title = null, string? description = null,
        [Description("Merge patch for SEO data, e.g. { \"og:image\": \"https://...\", \"structured_data\": { ... } }.")] JsonElement? seo = null,
        string? site = null, [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("set_seo", dry_run, idempotency_key, (c, o) => new SetSeo(ctx).ExecuteAsync(c, new SetSeoInput(item, title, description, Obj(seo), site), o));

    [McpServerTool(Name = "set_brief"), Description("Saves or updates the brief on the item's draft (merge patch: null removes a field, lists replace whole). AI review scores intent against it, so it needs at least purpose and key_points. Editing a submitted or published item starts a new draft.")]
    public Task<string> SetBrief([Description("Item id, tree path or page URL.")] string item, [Description(Brief)] JsonElement brief, string? site = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("set_brief", dry_run, idempotency_key, (c, o) => new SetBrief(ctx).ExecuteAsync(c, new SetBriefInput(item, Obj(brief)!, site), o));

    [McpServerTool(Name = "get_review", ReadOnly = true), Description("Where the item stands in AI review: state (in_review, returned, pending_approval, approved, published), every sub-check per dimension (intent, brand, policy, UI) with evidence and source, why it went to an Approver, and the next step. After a return, fix each failed check, then submit again.")]
    public Task<string> GetReview([Description("Item id, tree path, page URL or version id.")] string item, string? site = null) =>
        Read(c => new GetReview(ctx).ExecuteAsync(c, item, site));

    [McpServerTool(Name = "submit_for_approval"), Description("Submits the draft with a note and an optional publish/unpublish schedule (ISO 8601). Schema and SEO errors block submission. With AI review on (the default for most sites), the brief must have purpose and key_points; AI agents then score the draft and it auto-publishes, comes back Returned (by AI Agent) with reasons, or goes to an Approver. Call get_review a few seconds later for the result.")]
    public Task<string> SubmitForApproval(string item, string? note = null, DateTimeOffset? publish_at = null, DateTimeOffset? unpublish_at = null, string? site = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("submit_for_approval", dry_run, idempotency_key, (c, o) => new SubmitForApproval(ctx).ExecuteAsync(c, new SubmitInput(item, note, publish_at, unpublish_at, site), o));

    [McpServerTool(Name = "withdraw_submission"), Description("Pulls a pending submission (or one in AI review) back to Draft so it can be edited.")]
    public Task<string> WithdrawSubmission(string item, string? site = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("withdraw_submission", dry_run, idempotency_key, (c, o) => new WithdrawSubmission(ctx).ExecuteAsync(c, item, o, site));

    [McpServerTool(Name = "rerun_review"), Description("Re-runs AI review on a version that went to an Approver only because AI scoring was unavailable (no key, provider error, timeout), e.g. after the review key was fixed. Works for the author or an Approver.")]
    public Task<string> RerunReview(string item, string? site = null, [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("rerun_review", dry_run, idempotency_key, (c, o) => new RerunReview(ctx).ExecuteAsync(c, item, o, site));

    [McpServerTool(Name = "request_schema"), Description("Files a request to the site's developers when no schema, component or zone fits. The AI must not try to create schemas for authors.")]
    public Task<string> RequestSchema(string site, [Description("What is missing, in one line.")] string summary, [Description("Example content, fields needed, where it should be allowed.")] string? detail = null,
        [Description(DryRun)] bool dry_run = false, [Description(Idem)] string? idempotency_key = null) =>
        Write("request_schema", dry_run, idempotency_key, (c, o) => new RequestSchema(ctx).ExecuteAsync(c, new RequestSchemaInput(site, summary, detail), o));

    [McpServerTool(Name = "my_work", ReadOnly = true), Description("Lists your drafts, items in AI review, drafts Returned (by AI Agent) and rejections with their reasons, and pending submissions. Use it to resume work in a new chat.")]
    public Task<string> MyWork(string? site = null) => Read(c => new MyWork(ctx).ExecuteAsync(c, site));
}
