using System.Globalization;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Publishing;

namespace ProofCMS.Services.Authoring;

public sealed record UploadMediaInput(
    string Site, string FileName, string ContentBase64, string? Alt = null, string? Name = null, JsonObject? Fields = null,
    string Schema = "Image", string? Slug = null, string? Item = null, string? Folder = null);

public sealed record UploadedMedia(MediaFile File, string FilePreviewUrl, string ItemId, string Path, string Name, VersionSummary Version, string PreviewUrl);

/// <summary>
/// upload_media: stores a file (checked by its bytes, named by its content) and creates a media item that points at it,
/// or, given an existing media item, puts the new file in its draft. Pages use the item with { "ref": "itm_..." } like any
/// other media; publishing copies the file to the published store (and CDN) and links it by its public URL.
/// </summary>
public sealed class UploadMedia(CmsContext ctx)
{
    public async Task<WriteResult<UploadedMedia>> ExecuteAsync(CallerContext caller, UploadMediaInput input, WriteOptions opts, CancellationToken ct = default)
    {
        var library = ctx.Media ?? throw new CmsException(ErrorCode.Conflict, "Media uploads aren't configured on this host.", "Ask an Admin to set ProofCMS:Media.");
        var bytes = Decode(input.ContentBase64, library.Options.MaxBytes);

        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, input.Site, Permission.EditContent, ct);
        var writer = new ContentWriter(ctx, s);

        Item? existing = null;
        LoadedSchema schema;
        if (input.Item is not null)
        {
            existing = await Load.ItemAsync(s, caller, input.Item, Permission.EditContent, ct, input.Site);
            if (existing.Kind != ItemKind.Media || existing.SchemaId is null)
                throw CmsException.Invalid($"{existing.Path} is not a media item.", "Pass a media item id, or leave item out to create a new one.");
            schema = await writer.SchemaAsync(existing.SchemaId, ct);
        }
        else schema = await writer.ActiveSchemaAsync(site.Id, input.Schema, ct, SchemaKind.Media);

        var props = schema.Doc.PropertyNames.ToHashSet(StringComparer.Ordinal);
        if (!props.Contains("url"))
            throw CmsException.Invalid($"Media schema '{schema.Schema.Key}' has no url field to hold the file.", "Add a \"url\" string property to the schema.");

        // The original is stored before the item, so an item never points at a missing file (a failed write leaves only an unused file).
        var file = await library.SaveAsync(site.Key, input.FileName, bytes, opts.DryRun, ct);
        var filePatch = new JsonObject { ["url"] = file.Ref };
        // Parsed, so the numbers look exactly like ones a client sent (the validator reads them as JSON).
        if (file.Width is int w && props.Contains("width")) filePatch["width"] = JsonNode.Parse(w.ToString(CultureInfo.InvariantCulture));
        if (file.Height is int h && props.Contains("height")) filePatch["height"] = JsonNode.Parse(h.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(input.Alt)) filePatch["alt"] = input.Alt.Trim();
        var filePreview = ctx.Preview.MediaUrlFor(site.Key, file.File, ctx.Clock.UtcNow);

        if (existing is not null)
        {
            var edit = await writer.EditAsync(caller, existing, "upload_media", (fields, meta) =>
            {
                if (input.Fields is not null) JsonMerge.Apply(fields, input.Fields);
                JsonMerge.Apply(fields, filePatch);
                return (fields, meta, $"Uploaded {file.File} ({Size(file)}) to {existing.Path}.");
            }, opts, ct);
            return new WriteResult<UploadedMedia>(edit.Summary, opts.DryRun,
                new UploadedMedia(file, filePreview, existing.Id, existing.Path, existing.Name, edit.Data, ctx.Preview.UrlFor(edit.Data.Id)), edit.Diff);
        }

        var fieldsIn = input.Fields?.DeepClone().AsObject() ?? new JsonObject();
        JsonMerge.Apply(fieldsIn, filePatch);
        var name = string.IsNullOrWhiteSpace(input.Name) ? NameFrom(input.FileName) : input.Name.Trim();
        var (item, version, diff) = await ContentItems.CreateAsync(ctx, s, writer, caller, site, schema.Schema.Key, name, input.Slug, fieldsIn, null, ct, input.Folder);
        var summary = $"Uploaded {file.File} ({Size(file)}) as draft {schema.Schema.Key} \"{item.Name}\" at {item.Path}.";
        await Audit.WriteAsync(s, ctx, caller, "upload_media", summary, site.Id, item.Id, version.Id, diff, ct: ct);
        var result = new UploadedMedia(file, filePreview, item.Id, item.Path, item.Name, Shape.Version(version), ctx.Preview.UrlFor(version.Id));
        if (!opts.DryRun) await s.CommitAsync(ct);
        return new WriteResult<UploadedMedia>(summary, opts.DryRun, result, diff);
    }

    /// <summary>Base64, with or without a data: URL prefix. Checks the size before decoding.</summary>
    public static byte[] Decode(string? content, long maxBytes)
    {
        var b64 = content?.Trim() ?? "";
        if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && b64.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase) is var at and > 0)
            b64 = b64[(at + ";base64,".Length)..];
        if (b64.Length == 0) throw CmsException.Invalid("content_base64 is empty.", "Pass the file's bytes as base64.");
        if (b64.Length / 4L * 3 > maxBytes + 3)
            throw CmsException.Invalid($"The file is over the {maxBytes / 1024} KB limit.", "Resize or compress it first.");
        var buffer = new byte[b64.Length / 4 * 3 + 3];
        if (!Convert.TryFromBase64String(b64, buffer, out var n))
            throw CmsException.Invalid("content_base64 is not valid base64.", "Send the file's bytes base64-encoded, without line breaks.");
        return buffer[..n];
    }

    private static string NameFrom(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName ?? "").Replace('-', ' ').Replace('_', ' ').Trim();
        return stem.Length == 0 ? "Uploaded file" : char.ToUpperInvariant(stem[0]) + stem[1..];
    }

    private static string Size(MediaFile f) =>
        (f.Bytes < 1024 * 1024 ? $"{Math.Max(1, f.Bytes / 1024)} KB" : $"{f.Bytes / 1024.0 / 1024:0.#} MB")
        + (f.Width is int w && f.Height is int h ? $", {w}×{h}" : "");
}
