using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Schema;

namespace ProofCMS.Services.Authoring;

/// <summary>
/// What a generated editor needs to show one block or one item: the schema to draw the form from (nested components resolved),
/// the current draft data, and the write tool that saves it. Used by open_block_editor and open_item_editor (MCP app views).
/// </summary>
public sealed record EditorView(
    string Editor, string Site, ItemSummary Item, VersionSummary? Version, JsonObject Schema, JsonObject Data,
    EditorBlock? Block, IReadOnlyList<string> Variants, EditorSave Save, string Summary);

/// <summary>The block being edited: where it sits and its current look.</summary>
public sealed record EditorBlock(string Id, string Zone, int Index, string Type, string? Variant);

/// <summary>How the editor saves: the tool and the arguments it always passes (the editor adds the data).</summary>
public sealed record EditorSave(string Tool, JsonObject Args, string DataArgument, string Mode);

public sealed record OpenBlockEditorInput(string Item, string BlockId, string? Site = null);
public sealed record OpenItemEditorInput(string Item, string? Site = null);

public sealed class OpenBlockEditor(CmsContext ctx)
{
    public async Task<EditorView> ExecuteAsync(CallerContext caller, OpenBlockEditorInput input, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var item = await Load.ItemAsync(s, caller, input.Item, Permission.ReadDrafts, ct, input.Site);
        if (item.Kind != ItemKind.Page) throw CmsException.Invalid("Blocks live in page zones; this item is not a page.", "Use open_item_editor to edit this item's fields.");
        var latest = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
        var fields = latest is null ? new JsonObject() : Json.ParseObject(latest.Fields);
        var (zone, index, b) = BlockOps.Find(fields, input.BlockId);
        var type = b["type"]?.ToString() ?? "";
        if (b["ref"]?.ToString() is string refId)
            throw CmsException.Invalid($"Block {input.BlockId} shows the shared item {refId}; its content isn't stored on this page.",
                $"Open the shared item with open_item_editor (item {refId}); that changes every page that uses it. Or detach the block first to edit a copy here.");
        var components = await new ContentWriter(ctx, s).ComponentsAsync(item.SiteId, ct);
        if (!components.TryGetValue(type, out var component))
            throw CmsException.Invalid($"Block {input.BlockId} is a '{type}', which isn't a registered component on this site.", "Ask a developer to register it, or replace the block.");
        var summary = await Shape.ItemAsync(s, item, ct, latest: latest);
        var variant = b["variant"]?.ToString();
        var save = new EditorSave("edit_blocks",
            new JsonObject { ["item"] = item.Id, ["site"] = summary.Site, ["action"] = "update", ["block_id"] = input.BlockId },
            "inline", "replace");
        return new EditorView("block", summary.Site, summary, latest is null ? null : Shape.Version(latest),
            (JsonObject)component.Doc.Root.DeepClone(), b["inline"] as JsonObject is { } inline ? (JsonObject)inline.DeepClone() : new JsonObject(),
            new EditorBlock(input.BlockId, zone, index, type, variant), component.Doc.Variants, save,
            $"Opened the {type} block {input.BlockId} (zone {zone}) on {summary.Url ?? summary.Path} in the editor. The author edits it there; Save calls edit_blocks with action update.");
    }
}

public sealed class OpenItemEditor(CmsContext ctx)
{
    public async Task<EditorView> ExecuteAsync(CallerContext caller, OpenItemEditorInput input, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var item = await Load.ItemAsync(s, caller, input.Item, Permission.ReadDrafts, ct, input.Site);
        if (item.SchemaId is null) throw CmsException.Invalid("This item has no schema, so there is no form to show.", "Folders and other schema-less items are edited with their own tools.");
        var schema = await new ContentWriter(ctx, s).SchemaAsync(item.SchemaId, ct);
        var latest = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
        var fields = latest is null ? new JsonObject() : Json.ParseObject(latest.Fields);
        // Page zones have their own editor (open_block_editor) and tools (edit_blocks); this form covers the other fields.
        fields.Remove("zones");
        var root = (JsonObject)schema.Doc.Root.DeepClone();
        (root["properties"] as JsonObject)?.Remove("zones");
        if (root["required"] is JsonArray required)
            foreach (var z in required.Where(n => n?.ToString() == "zones").ToList()) required.Remove(z);
        var summary = await Shape.ItemAsync(s, item, ct, latest: latest);
        var save = new EditorSave("update_draft", new JsonObject { ["item"] = item.Id, ["site"] = summary.Site }, "fields", "merge_patch");
        var zones = item.Kind == ItemKind.Page ? " Blocks in its zones open with open_block_editor." : "";
        return new EditorView("item", summary.Site, summary, latest is null ? null : Shape.Version(latest), root, fields, null, [], save,
            $"Opened {summary.Name} ({summary.Url ?? summary.Path}, schema {schema.Schema.Key}) in the editor. The author edits its fields there; Save calls update_draft with a merge patch.{zones}");
    }
}
