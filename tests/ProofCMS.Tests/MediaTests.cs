using System.Text;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Publishing.S3;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Services.Shared;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Media upload: type and size checks, the upload_media use case, previews, and publishing to the published store.</summary>
public class MediaTests
{
    // Real 37×23 files written by an image library (baseline and progressive JPEG, PNG, GIF, and the three WebP flavours).
    private const string Jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wAARCAAXACUDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDy6iiivmj9tCiiigAooooAKKKKACiiigAooooA/9k=";
    private const string ProgressiveJpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wgARCAAXACUDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAX/xAAWAQEBAQAAAAAAAAAAAAAAAAAABAb/2gAMAwEAAhADEAAAAYAh1QAAAAH/xAAUEAEAAAAAAAAAAAAAAAAAAAAw/9oACAEBAAEFAn//xAAUEQEAAAAAAAAAAAAAAAAAAAAg/9oACAEDAQE/AV//xAAUEQEAAAAAAAAAAAAAAAAAAAAg/9oACAECAQE/AV//xAAUEAEAAAAAAAAAAAAAAAAAAAAw/9oACAEBAAY/An//xAAUEAEAAAAAAAAAAAAAAAAAAAAw/9oACAEBAAE/IX//2gAMAwEAAgADAAAAEPPPPPPP/8QAFBEBAAAAAAAAAAAAAAAAAAAAIP/aAAgBAwEBPxBf/8QAFBEBAAAAAAAAAAAAAAAAAAAAIP/aAAgBAgEBPxBf/8QAFBABAAAAAAAAAAAAAAAAAAAAMP/aAAgBAQABPxB//9k=";
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAACUAAAAXCAIAAAADThHyAAAAKElEQVR4nGM8wcXFQEfARE/LRu0btW/UvlH7Ru0btW/UvlH7Ru0jCACWzQEKEBKtfgAAAABJRU5ErkJggg==";
    private const string Gif = "R0lGODdhJQAXAIEAAMgKCgAAAAAAAAAAACwAAAAAJQAXAEAIMQABCBxIsKDBgwgTKlzIsKHDhxAjSpxIsaLFixgzatzIsaPHjyBDihxJsqTJkyg/BgQAOw==";
    private const string WebpLossy = "UklGRkwAAABXRUJQVlA4IEAAAABQAwCdASolABcAPm02l0ikIyIhJWgAgA2JZwB2AABYzxq0AAD+8iJf/+xZy2BKD//7nA/7nA/7nA/isc2A0AAA";
    private const string WebpLossless = "UklGRh4AAABXRUJQVlA4TBEAAAAvJIAFAAdQhSJXof+BiOh/AAA=";
    private const string WebpExtended = "UklGRlgAAABXRUJQVlA4WAoAAAAQAAAAJAAAFgAAQUxQSAoAAAABB1CyiAhERP8DVlA4ICgAAADwAgCdASolABcAPm02l0ikIyIhJWgAgA2JaQAAKUNt8AD++3jAAAAA";

    [Theory]
    [InlineData(Jpeg, "jpg", "image/jpeg")]
    [InlineData(ProgressiveJpeg, "jpg", "image/jpeg")]
    [InlineData(Png, "png", "image/png")]
    [InlineData(Gif, "gif", "image/gif")]
    [InlineData(WebpLossy, "webp", "image/webp")]
    [InlineData(WebpLossless, "webp", "image/webp")]
    [InlineData(WebpExtended, "webp", "image/webp")]
    public void Images_are_recognised_by_their_bytes_with_their_size(string base64, string ext, string contentType)
    {
        var bytes = Convert.FromBase64String(base64);
        var type = MediaTypes.Sniff(bytes);
        Assert.Equal(ext, type!.Extension);
        Assert.Equal(contentType, type.ContentType);
        Assert.Equal((37, 23), MediaTypes.Dimensions(bytes));
    }

    [Fact]
    public void Pdf_and_avif_are_accepted_and_svg_html_and_truncated_headers_are_not_trusted()
    {
        Assert.Equal("pdf", MediaTypes.Sniff("%PDF-1.7\n"u8)!.Extension);
        Assert.Equal((null, null), MediaTypes.Dimensions("%PDF-1.7\n"u8));
        Assert.Equal("avif", MediaTypes.Sniff([0, 0, 0, 0x1C, .. "ftypavif"u8, 0, 0, 0, 0])!.Extension);
        Assert.Null(MediaTypes.Sniff("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8));
        Assert.Null(MediaTypes.Sniff("<html><body>hi</body></html>"u8));
        Assert.Equal((null, null), MediaTypes.Dimensions(Convert.FromBase64String(Jpeg).AsSpan(0, 40)));
    }

    [Theory]
    [InlineData("media:team-photo-0123456789abcdef.jpg", true)]
    [InlineData("media:a-0123456789abcdef.pdf", true)]
    [InlineData("media:../x-0123456789abcdef.jpg", false)]
    [InlineData("media:team-photo-0123456789abcdef.svg", false)]
    [InlineData("media:Team-0123456789abcdef.jpg", false)]
    [InlineData("https://example.com/a-0123456789abcdef.jpg", false)]
    public void Only_names_the_library_produced_are_media_references(string value, bool valid) =>
        Assert.Equal(valid, MediaRef.TryParse(value, out _));

    [Fact]
    public async Task Upload_stores_the_original_by_content_and_creates_an_image_item()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");

        var dry = await new UploadMedia(cms.Ctx).ExecuteAsync(author,
            new UploadMediaInput("demo", "Office Party.PNG", Png, Alt: "The team at the offsite"), new WriteOptions(DryRun: true));
        Assert.True(dry.DryRun);
        Assert.Empty(cms.MediaOriginals.Files);

        var up = await new UploadMedia(cms.Ctx).ExecuteAsync(author,
            new UploadMediaInput("demo", "Office Party.PNG", "data:image/png;base64," + Png, Alt: "The team at the offsite", Fields: J("""{ "credit": "Sam" }""")),
            WriteOptions.Default);
        var file = up.Data.File;
        Assert.Matches("^office-party-[0-9a-f]{16}\\.png$", file.File);
        Assert.Equal("media:" + file.File, file.Ref);
        Assert.Equal("image/png", file.ContentType);
        Assert.Equal(Convert.FromBase64String(Png), cms.MediaOriginals.Files[MediaLibrary.OriginalKey("demo", file.File)]);
        Assert.Equal("/data/image/office-party", up.Data.Path);
        Assert.Equal("Office Party", up.Data.Name);
        Assert.StartsWith($"https://cms.test/media/demo/{file.File}?exp=", up.Data.FilePreviewUrl);
        Assert.Contains("37×23", up.Summary);

        var item = await new GetItem(cms.Ctx).ExecuteAsync(author, up.Data.ItemId, includeFields: true);
        var fields = item.Fields!;
        Assert.Equal(file.Ref, fields["url"]!.ToString());
        Assert.Equal("The team at the offsite", fields["alt"]!.ToString());
        Assert.Equal(37, fields["width"]!.GetValue<int>());
        Assert.Equal(23, fields["height"]!.GetValue<int>());
        Assert.Equal("Sam", fields["credit"]!.ToString());

        // The same bytes again: same name, stored once.
        var again = await new UploadMedia(cms.Ctx).ExecuteAsync(author, new UploadMediaInput("demo", "office-party.png", Png, Alt: "Again"), WriteOptions.Default);
        Assert.Equal(file.File, again.Data.File.File);
        Assert.Single(cms.MediaOriginals.Files);

        // Studio's Media screen shows the uploaded original through a short-lived signed link, so it can draw a thumbnail.
        var listed = (await new Services.Library.MediaLibrary(cms.Ctx).ExecuteAsync(cms.Approver, "demo")).Media.First(m => m.Path == up.Data.Path);
        Assert.Contains($"/media/demo/{file.File}?exp=", listed.PreviewUrl);
    }

    [Fact]
    public async Task Bad_uploads_explain_what_to_do()
    {
        var cms = await CreateAsync();
        var upload = new UploadMedia(cms.Ctx);
        async Task<CmsException> Fails(UploadMediaInput input) =>
            await Assert.ThrowsAsync<CmsException>(() => upload.ExecuteAsync(cms.Admin, input, WriteOptions.Default));

        var svg = Convert.ToBase64String("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray());
        Assert.Contains("SVG", (await Fails(new("demo", "logo.svg", svg, Alt: "Logo"))).Fix);
        Assert.Contains("base64", (await Fails(new("demo", "a.png", "not base64!", Alt: "x"))).Message);
        Assert.Contains("empty", (await Fails(new("demo", "a.png", "", Alt: "x"))).Message);
        Assert.Equal(ErrorCode.Invalid, (await Fails(new("demo", "a.png", Png, Alt: "x", Schema: "RichText"))).Code);
        Assert.Contains("$.alt", string.Join(" ", (await Fails(new("demo", "a.png", Png))).Details)); // the Image schema requires alt text
        Assert.Empty(cms.MediaOriginals.Files.Keys.Where(k => k.EndsWith(".svg")));

        var small = new MediaLibrary(new MemoryPublishTarget(), new MediaOptions { MaxBytes = 50 });
        cms.Ctx.Media = small;
        Assert.Contains("limit", (await Fails(new("demo", "a.png", Png, Alt: "x"))).Message);
        cms.Ctx.Media = null;
        Assert.Equal(ErrorCode.Conflict, (await Fails(new("demo", "a.png", Png, Alt: "x"))).Code);
    }

    [Fact]
    public async Task Publishing_copies_used_media_to_the_published_store_and_links_its_public_url()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var up = await new UploadMedia(cms.Ctx).ExecuteAsync(author, new UploadMediaInput("demo", "hero.jpg", Jpeg, Alt: "A red square"), WriteOptions.Default);
        var file = up.Data.File.File;

        var page = await new CreatePage(cms.Ctx).ExecuteAsync(author, new CreatePageInput("demo", "/gallery", "Gallery", "Our photos.", "LandingPage"), WriteOptions.Default);
        var pageId = page.Data.Item.Id;
        await new AddBlock(cms.Ctx).ExecuteAsync(author,
            new AddBlockInput(pageId, "hero", "Hero", J($$"""{ "title": "Gallery", "image": { "ref": "{{up.Data.ItemId}}" } }""")), WriteOptions.Default);

        // Preview: a signed link to the original on the authoring host; nothing is published yet.
        var render = await new GetPreview(cms.Ctx).RenderAsync(page.Data.Version.Id);
        var previewSrc = render!.Page.Zones["hero"][0].Data["image"]!["url"]!.ToString();
        Assert.StartsWith($"https://cms.test/media/demo/{file}?exp=", previewSrc);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(previewSrc).Query);
        Assert.True(cms.Ctx.Preview.VerifyMedia("demo", file, long.Parse(query["exp"]!), query["sig"]!, cms.Clock.UtcNow));
        Assert.False(cms.Ctx.Preview.VerifyMedia("demo", "other-0123456789abcdef.jpg", long.Parse(query["exp"]!), query["sig"]!, cms.Clock.UtcNow));
        Assert.Contains(System.Net.WebUtility.HtmlEncode(previewSrc), render.Html);
        Assert.False(cms.Target.Files.ContainsKey(Keys.Media("demo", file)));

        // The image is approved and published first (approve refuses references to unpublished content), then the page.
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput(up.Data.ItemId), WriteOptions.Default);
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(up.Data.ItemId, PublishNow: true), WriteOptions.Default);
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(author, new SubmitInput(pageId), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(pageId, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);

        var publicUrl = $"https://demo.test/_media/{file}";
        var live = await cms.LivePageAsync("/gallery");
        Assert.Equal(publicUrl, live["zones"]!["hero"]![0]!["data"]!["image"]!["url"]!.ToString());
        Assert.Equal(37, live["zones"]!["hero"]![0]!["data"]!["image"]!["width"]!.GetValue<int>());
        Assert.Contains($"<img src=\"{publicUrl}\" alt=\"A red square\" width=\"37\" height=\"23\"", cms.Target.Text(Keys.Html("demo", "/gallery")));
        Assert.Equal(Convert.FromBase64String(Jpeg), cms.Target.Files[Keys.Media("demo", file)]);
        Assert.Equal($"demo/html/_media/{file}", Keys.Media("demo", file));
        var manifest = await cms.ManifestAsync();
        Assert.DoesNotContain("media:", cms.Target.Text(Keys.Object("demo", manifest.Items[up.Data.ItemId])));

        // Publishing again doesn't rewrite the file: its name carries its content hash.
        var writes = cms.Target.Writes;
        await cms.Ctx.Publisher.PublishAsync(new PublishRequest(await SiteIdAsync(cms), [pageId], false, "test"));
        Assert.True(cms.Target.Writes > writes);
        cms.Target.Files.Remove(Keys.Media("demo", file));
        await cms.Ctx.Publisher.PublishAsync(new PublishRequest(await SiteIdAsync(cms), [pageId], false, "test"));
        Assert.True(cms.Target.Files.ContainsKey(Keys.Media("demo", file)), "a missing published copy is restored on the next publish");
    }

    [Fact]
    public async Task Rich_text_can_link_an_uploaded_file_and_bad_media_links_are_refused()
    {
        var cms = await CreateAsync();
        var pdf = Convert.ToBase64String("%PDF-1.7\n% brochure\n"u8.ToArray());
        var up = await new UploadMedia(cms.Ctx).ExecuteAsync(cms.Admin, new UploadMediaInput("demo", "Brochure 2027.pdf", pdf, Alt: "Product brochure"), WriteOptions.Default);
        Assert.Matches("^brochure-2027-[0-9a-f]{16}\\.pdf$", up.Data.File.File);
        Assert.Null(up.Data.File.Width);

        var page = await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/brochure", "Brochure", "Download our brochure.", "LandingPage"), WriteOptions.Default);
        var bad = await Assert.ThrowsAsync<CmsException>(() => new AddBlock(cms.Ctx).ExecuteAsync(cms.Admin,
            new AddBlockInput(page.Data.Item.Id, "main", "RichText", J("""{ "body": "Get the [brochure](media:../secret.pdf)." }""")), WriteOptions.Default));
        Assert.Contains("media reference", string.Join(" ", bad.Details));
        await new AddBlock(cms.Ctx).ExecuteAsync(cms.Admin,
            new AddBlockInput(page.Data.Item.Id, "main", "RichText", J($$"""{ "body": "Get the [brochure]({{up.Data.File.Ref}})." }""")), WriteOptions.Default);

        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(page.Data.Item.Id), WriteOptions.Default);
        var approved = await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(page.Data.Item.Id, PublishNow: true), WriteOptions.Default);
        Assert.Equal("succeeded", approved.Data.Publish!.Status);
        var url = $"https://demo.test/_media/{up.Data.File.File}";
        Assert.Contains($"<a href=\"{url}\">brochure</a>", cms.Target.Text(Keys.Html("demo", "/brochure")));
        Assert.Contains($"]({url})", (await cms.LivePageAsync("/brochure")).ToJsonString());
        Assert.True(cms.Target.Files.ContainsKey(Keys.Media("demo", up.Data.File.File)));
    }

    [Fact]
    public async Task Uploading_onto_a_media_item_replaces_its_file_in_a_new_draft()
    {
        var cms = await CreateAsync();
        var first = await new UploadMedia(cms.Ctx).ExecuteAsync(cms.Admin, new UploadMediaInput("demo", "logo.png", Png, Alt: "Logo"), WriteOptions.Default);
        var second = await new UploadMedia(cms.Ctx).ExecuteAsync(cms.Admin,
            new UploadMediaInput("demo", "logo.gif", Gif, Item: first.Data.ItemId), WriteOptions.Default);

        Assert.Equal(first.Data.ItemId, second.Data.ItemId);
        Assert.NotEqual(first.Data.File.File, second.Data.File.File);
        var fields = (await new GetItem(cms.Ctx).ExecuteAsync(cms.Admin, first.Data.ItemId, includeFields: true)).Fields!;
        Assert.Equal(second.Data.File.Ref, fields["url"]!.ToString());
        Assert.Equal("Logo", fields["alt"]!.ToString()); // kept from the first upload

        var ex = await Assert.ThrowsAsync<CmsException>(() => new UploadMedia(cms.Ctx).ExecuteAsync(cms.Admin,
            new UploadMediaInput("demo", "x.png", Png, Item: "/"), WriteOptions.Default));
        Assert.Contains("not a media item", ex.Message);
    }

    [Fact]
    public async Task Media_can_be_uploaded_into_folders_and_moved_between_them()
    {
        var cms = await CreateAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");

        var up = await new UploadMedia(cms.Ctx).ExecuteAsync(author,
            new UploadMediaInput("demo", "shoe.png", Png, Alt: "A red shoe", Folder: "Products/Shoes"), WriteOptions.Default);
        Assert.Equal("/data/image/products/shoes/shoe", up.Data.Path);

        // A folder can be named by its tree path too, and the item keeps its id, so pages that use it don't change.
        var moved = await new MovePage(cms.Ctx).ExecuteAsync(author, new MovePageInput(up.Data.ItemId, null, Folder: "/data/image/products"), WriteOptions.Default);
        Assert.Equal("/data/image/products/shoe", Assert.Single(moved.Data).To);
        var library = await new ProofCMS.Services.Library.MediaLibrary(cms.Ctx).ExecuteAsync(author, "demo");
        Assert.Contains(library.Media, m => m.ItemId == up.Data.ItemId && m.Path == "/data/image/products/shoe");

        // A whole folder moves with what's in it; "/" is the top of the type.
        var siteId = await SiteIdAsync(cms);
        string shoes;
        await using (var s = await cms.Store.OpenAsync())
            shoes = (await s.Items.GetByPathAsync(siteId, "/data/image/products/shoes"))!.Id;
        var all = await new MovePage(cms.Ctx).ExecuteAsync(author, new MovePageInput(shoes, null, Folder: "/"), WriteOptions.Default);
        Assert.Equal("/data/image/shoes", Assert.Single(all.Data).To);
        var archived = await new MovePage(cms.Ctx).ExecuteAsync(author, new MovePageInput("/data/image/products", null, "demo", "Old/2026"), WriteOptions.Default);
        Assert.Equal(["/data/image/old/2026/products", "/data/image/old/2026/products/shoe"], archived.Data.Select(m => m.To).ToArray());

        var into = await Assert.ThrowsAsync<CmsException>(() => new MovePage(cms.Ctx).ExecuteAsync(author,
            new MovePageInput(up.Data.ItemId, null, Folder: "/data/form/x"), WriteOptions.Default));
        Assert.Contains("not inside /data/image", into.Message);
        var page = await Assert.ThrowsAsync<CmsException>(() => new MovePage(cms.Ctx).ExecuteAsync(author,
            new MovePageInput("/data/image", null, "demo", "x"), WriteOptions.Default));
        Assert.Contains("can't move", page.Message);
    }

    private static async Task<string> SiteIdAsync(TestCms cms)
    {
        await using var s = await cms.Store.OpenAsync();
        return (await s.Sites.GetByKeyAsync("demo"))!.Id;
    }

    [Fact]
    public void Public_url_uses_the_configured_cdn_then_the_site_url()
    {
        var site = new Site { Key = "docs", Name = "Docs", Domains = ["docs.example.com"] };
        var lib = new MediaLibrary(new MemoryPublishTarget(), new MediaOptions());
        Assert.Equal("https://www.example.com/_media/a-0123456789abcdef.png", lib.PublicUrl(site, "a-0123456789abcdef.png", "https://www.example.com/"));
        Assert.Equal("https://docs.example.com/_media/a-0123456789abcdef.png", lib.PublicUrl(site, "a-0123456789abcdef.png", null));
        var cdn = new MediaLibrary(new MemoryPublishTarget(), new MediaOptions { PublicBaseUrl = "https://cdn.example.com/{site}/_media/" });
        Assert.Equal("https://cdn.example.com/docs/_media/a-0123456789abcdef.png", cdn.PublicUrl(site, "a-0123456789abcdef.png", "https://www.example.com"));
    }

    [Fact]
    public async Task On_s3_originals_stay_private_and_published_copies_are_cached_for_a_year()
    {
        var s3 = FakeS3.Create();
        var uploads = new S3PublishTarget(s3, new S3PublishOptions { Bucket = "site-bucket", Prefix = "_uploads", ImmutableCacheControl = "private, no-store", MutableCacheControl = "private, no-store" });
        var published = new S3PublishTarget(s3, new S3PublishOptions { Bucket = "site-bucket" });
        var lib = new MediaLibrary(uploads, new MediaOptions());

        var file = await lib.SaveAsync("demo", "logo.png", Convert.FromBase64String(Png), dryRun: false);
        await lib.PublishAsync(published, "demo", file.File);

        var bucket = FakeS3.Objects(s3);
        var original = bucket[$"site-bucket/_uploads/demo/{file.File}"];
        Assert.Equal("private, no-store", original.CacheControl);
        var copy = bucket[$"site-bucket/demo/html/_media/{file.File}"];
        Assert.Equal("image/png", copy.ContentType);
        Assert.Equal(new S3PublishOptions().ImmutableCacheControl, copy.CacheControl);
        Assert.Equal(Convert.FromBase64String(Png), copy.Body);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lib.PublishAsync(published, "demo", "gone-0123456789abcdef.png"));
    }

    [Theory]
    [InlineData("demo/html/_media/a-0123456789abcdef.png", true)]
    [InlineData("demo/html/_media", false)]
    [InlineData("demo/html/about/index.html", false)]
    public void Published_media_is_cached_as_immutable(string key, bool immutable) =>
        Assert.Equal(immutable, S3PublishTarget.IsImmutable(key));
}
