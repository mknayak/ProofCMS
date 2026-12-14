using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;

namespace ProofCMS.Publishing;

/// <summary>Media uploads. Bound from <c>ProofCMS:Media</c>.</summary>
public sealed class MediaOptions
{
    /// <summary>Largest upload accepted, in bytes.</summary>
    public long MaxBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Where visitors load published media from, with <c>{site}</c> for the site key, e.g. <c>https://cdn.example.com/_media</c>.
    /// Empty = <c>PublicBaseUrl/_media</c> (the site's own pages and CDN), or site-relative <c>/_media</c> without one.
    /// </summary>
    public string? PublicBaseUrl { get; set; }
}

/// <summary>An uploaded file: content-addressed name, sniffed type, and image size when known.</summary>
public sealed record MediaFile(string File, string Ref, string ContentType, long Bytes, string Sha256, int? Width, int? Height);

/// <summary>
/// Uploaded media. Originals go to a private store (not served to visitors) under <c>{site}/{file}</c>; content refers to them
/// as <c>media:{file}</c>. Previews link to the authoring host with a signed URL; publishing copies each file a live page or item
/// uses into the published store at <c>{site}/html/_media/{file}</c>, next to the site's HTML, so the CDN that serves the pages
/// serves the media too, and rewrites <c>media:</c> to the public URL. File names carry a content hash, so they never change
/// under the same name and need no CDN purge.
/// </summary>
public sealed class MediaLibrary(IPublishTarget originals, MediaOptions options)
{
    public const string Scheme = MediaRef.Scheme;

    public MediaOptions Options { get; } = options;

    /// <summary>The original's key in the private store.</summary>
    public static string OriginalKey(string site, string file) => $"{site}/{file}";

    /// <summary>A file name we produced: slug, 16 hex characters of SHA-256, known extension.</summary>
    public static bool IsValidFile(string? file) => MediaRef.IsValidFile(file);

    /// <summary>Checks the bytes, names the file by its content and stores the original (unless <paramref name="dryRun"/>).</summary>
    public async Task<MediaFile> SaveAsync(string site, string fileName, byte[] bytes, bool dryRun, CancellationToken ct = default)
    {
        if (bytes.Length == 0) throw CmsException.Invalid("The file is empty.");
        if (bytes.Length > Options.MaxBytes)
            throw CmsException.Invalid($"The file is {bytes.Length / 1024} KB; the limit is {Options.MaxBytes / 1024} KB.", "Resize or compress it first.");
        var type = MediaTypes.Sniff(bytes) ?? throw CmsException.Invalid(
            "Unsupported file type.", $"Upload {string.Join(", ", MediaTypes.Supported)}. SVG isn't accepted because it can carry scripts.");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var stem = Paths.Slugify(Path.GetFileNameWithoutExtension(fileName ?? ""));
        if (stem.Length > 60) stem = stem[..60].Trim('-');
        if (stem.Length == 0) stem = "file";
        var file = $"{stem}-{hash[..16]}.{type.Extension}";
        var (w, h) = MediaTypes.Dimensions(bytes);
        var key = OriginalKey(site, file);
        if (!dryRun && !await originals.ExistsAsync(key, ct)) await originals.WriteAsync(key, bytes, type.ContentType, ct);
        return new MediaFile(file, Scheme + file, type.ContentType, bytes.Length, hash, w, h);
    }

    public Task<byte[]?> ReadOriginalAsync(string site, string file, CancellationToken ct = default) =>
        MediaRef.IsValidFile(file) ? originals.ReadAsync(OriginalKey(site, file), ct) : Task.FromResult<byte[]?>(null);

    /// <summary>The URL visitors load a published file from.</summary>
    public string PublicUrl(Site site, string file, string? sitePublicBaseUrl)
    {
        var configured = Options.PublicBaseUrl;
        var baseUrl = !string.IsNullOrWhiteSpace(configured)
            ? configured.Replace("{site}", site.Key, StringComparison.Ordinal)
            : (sitePublicBaseUrl ?? (site.Domains.Length > 0 ? $"https://{site.Domains[0]}" : "")).TrimEnd('/') + "/_media";
        return $"{baseUrl.TrimEnd('/')}/{file}";
    }

    /// <summary>Copies a published file from the private store into the published store, once (its name never changes).</summary>
    public async Task PublishAsync(IPublishTarget target, string site, string file, CancellationToken ct = default)
    {
        var key = Keys.Media(site, file);
        if (await target.ExistsAsync(key, ct)) return;
        var bytes = await originals.ReadAsync(OriginalKey(site, file), ct)
            ?? throw new InvalidOperationException($"Media file {file} is missing from the media store; upload it again with upload_media.");
        await target.WriteAsync(key, bytes, MediaTypes.ContentTypeOf(file), ct);
    }

    /// <summary>Replaces every <c>media:</c> reference in a published page with <paramref name="url"/>(file), collecting the files used.</summary>
    public static void Rewrite(PublishedPage page, Func<string, string> url, ISet<string> used)
    {
        Rewrite(page.Fields, url, used);
        if (page.Meta.Seo is not null) Rewrite(page.Meta.Seo, url, used);
        foreach (var block in page.Zones.Values.SelectMany(z => z)) Rewrite(block.Data, url, used);
    }

    public static void Rewrite(JsonNode? node, Func<string, string> url, ISet<string> used)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o.ToList())
                    if (Replaced(v, url, used) is string s) o[k] = s;
                    else Rewrite(v, url, used);
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    if (Replaced(a[i], url, used) is string s) a[i] = s;
                    else Rewrite(a[i], url, used);
                break;
        }
    }

    /// <summary>The string with its media references replaced (a whole-value reference, or Markdown links in text); null if unchanged.</summary>
    private static string? Replaced(JsonNode? node, Func<string, string> url, ISet<string> used)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return null;
        var text = v.GetValue<string>();
        if (MediaRef.TryParse(text, out var file))
        {
            used.Add(file);
            return url(file);
        }
        var replaced = MediaRef.ReplaceInText(text, f => { used.Add(f); return url(f); });
        return ReferenceEquals(replaced, text) || replaced == text ? null : replaced;
    }
}

/// <summary>File types recognised by their first bytes (the name and the client's content type are not trusted).</summary>
public static class MediaTypes
{
    public sealed record Type(string Extension, string ContentType);

    public static readonly IReadOnlyList<string> Supported = ["JPEG", "PNG", "GIF", "WebP", "AVIF", "PDF"];

    private static readonly Dictionary<string, string> ByExtension = new()
    {
        ["jpg"] = "image/jpeg", ["png"] = "image/png", ["gif"] = "image/gif", ["webp"] = "image/webp", ["avif"] = "image/avif", ["pdf"] = "application/pdf",
    };

    public static string ContentTypeOf(string file) =>
        ByExtension.GetValueOrDefault(Path.GetExtension(file).TrimStart('.').ToLowerInvariant(), "application/octet-stream");

    public static Type? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return new("jpg", "image/jpeg");
        if (b.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return new("png", "image/png");
        if (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)) return new("gif", "image/gif");
        if (b.Length >= 12 && b.StartsWith("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return new("webp", "image/webp");
        if (b.Length >= 12 && b[4..8].SequenceEqual("ftyp"u8) && (b[8..12].SequenceEqual("avif"u8) || b[8..12].SequenceEqual("avis"u8))) return new("avif", "image/avif");
        if (b.StartsWith("%PDF-"u8)) return new("pdf", "application/pdf");
        return null;
    }

    /// <summary>Pixel size of a PNG, GIF, JPEG or WebP image; nulls when unknown (other types, or a header we can't read).</summary>
    public static (int? Width, int? Height) Dimensions(ReadOnlySpan<byte> b)
    {
        try
        {
            switch (Sniff(b)?.Extension)
            {
                case "png" when b.Length >= 24 && b[12..16].SequenceEqual("IHDR"u8):
                    return ((int)BinaryPrimitives.ReadUInt32BigEndian(b[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(b[20..]));
                case "gif" when b.Length >= 10:
                    return (BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), BinaryPrimitives.ReadUInt16LittleEndian(b[8..]));
                case "webp" when b.Length >= 30:
                    var chunk = Encoding.ASCII.GetString(b[12..16]);
                    if (chunk == "VP8 ") return (BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF);
                    if (chunk == "VP8L" && b[20] == 0x2F)
                        return (1 + (((b[22] & 0x3F) << 8) | b[21]), 1 + (((b[24] & 0x0F) << 10) | (b[23] << 2) | ((b[22] & 0xC0) >> 6)));
                    if (chunk == "VP8X") return (1 + (b[24] | (b[25] << 8) | (b[26] << 16)), 1 + (b[27] | (b[28] << 8) | (b[29] << 16)));
                    break;
                case "jpg":
                    var i = 2;
                    while (i + 9 < b.Length)
                    {
                        if (b[i] != 0xFF) break;
                        var marker = b[i + 1];
                        if (marker == 0xFF) { i++; continue; }
                        if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
                        // Start of frame (baseline, progressive, ...), but not DHT (C4), JPG (C8) or DAC (CC).
                        if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                            return (BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]));
                        i += 2 + BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..]);
                    }
                    break;
            }
        }
        catch (ArgumentOutOfRangeException) { /* truncated header */ }
        return (null, null);
    }
}
