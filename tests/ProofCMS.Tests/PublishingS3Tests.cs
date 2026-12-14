using System.Net;
using System.Reflection;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using ProofCMS.Publishing.S3;
using Xunit;

namespace ProofCMS.Tests;

/// <summary>S3 publish target and CloudFront purge, without AWS: an in-memory IAmazonS3 stands in for the bucket.</summary>
public class PublishingS3Tests
{
    private static readonly S3PublishOptions Options = new() { Bucket = "site-bucket", Prefix = "proofcms" };

    [Theory]
    [InlineData("demo/objects/abc123.json", true)]
    [InlineData("demo/manifests/snap1.json", true)]
    [InlineData("demo/live.json", false)]
    [InlineData("demo/html/about/index.html", false)]
    [InlineData("demo/redirects.json", false)]
    [InlineData("demo/llms.txt", false)]
    public void Content_addressed_keys_are_immutable(string key, bool immutable)
    {
        Assert.Equal(immutable, S3PublishTarget.IsImmutable(key));
        Assert.Equal(immutable ? Options.ImmutableCacheControl : Options.MutableCacheControl, S3PublishTarget.CacheControlFor(key, Options));
    }

    [Fact]
    public void Object_keys_get_the_bucket_prefix_and_cannot_escape_it()
    {
        var target = new S3PublishTarget(FakeS3.Create(), Options);
        Assert.Equal("proofcms/demo/live.json", target.ObjectKey("demo/live.json"));
        Assert.Equal("proofcms/demo/live.json", target.ObjectKey("/demo/live.json"));
        Assert.Throws<ArgumentException>(() => target.ObjectKey("demo/../other/live.json"));
        Assert.Throws<ArgumentException>(() => target.ObjectKey("demo//live.json"));
        Assert.Equal("demo/live.json", new S3PublishTarget(FakeS3.Create(), new S3PublishOptions { Bucket = "b" }).ObjectKey("demo/live.json"));
    }

    [Fact]
    public void A_bucket_is_required() =>
        Assert.Throws<ArgumentException>(() => new S3PublishTarget(FakeS3.Create(), new S3PublishOptions()));

    [Fact]
    public async Task Writes_reads_and_deletes_round_trip_with_cache_headers()
    {
        var s3 = FakeS3.Create();
        var target = new S3PublishTarget(s3, Options);

        Assert.False(await target.ExistsAsync("demo/live.json"));
        Assert.Null(await target.ReadAsync("demo/live.json"));

        await target.WriteAsync("demo/live.json", Encoding.UTF8.GetBytes("{\"snapshot\":\"s1\"}"), "application/json");
        await target.WriteAsync("demo/objects/h1.json", Encoding.UTF8.GetBytes("{}"), "application/json");

        Assert.True(await target.ExistsAsync("demo/live.json"));
        Assert.Equal("{\"snapshot\":\"s1\"}", Encoding.UTF8.GetString((await target.ReadAsync("demo/live.json"))!));
        var bucket = FakeS3.Objects(s3);
        Assert.Equal("application/json", bucket["site-bucket/proofcms/demo/live.json"].ContentType);
        Assert.Equal(Options.MutableCacheControl, bucket["site-bucket/proofcms/demo/live.json"].CacheControl);
        Assert.Equal(Options.ImmutableCacheControl, bucket["site-bucket/proofcms/demo/objects/h1.json"].CacheControl);

        await target.DeleteAsync("demo/live.json");
        Assert.False(await target.ExistsAsync("demo/live.json"));
    }

    [Fact]
    public async Task Purge_goes_to_the_cdn_and_a_failed_purge_does_not_fail_the_publish()
    {
        var purger = new RecordingPurger();
        await new S3PublishTarget(FakeS3.Create(), Options, purger).PurgeAsync(["demo/live.json"]);
        Assert.Equal(new[] { "demo/live.json" }, purger.Keys);

        Exception? reported = null;
        var failing = new S3PublishTarget(FakeS3.Create(), Options, new RecordingPurger { Fail = true }, e => reported = e);
        await failing.PurgeAsync(["demo/live.json"]);
        Assert.IsType<InvalidOperationException>(reported);

        await new S3PublishTarget(FakeS3.Create(), Options).PurgeAsync(["demo/live.json"]); // no CDN configured: nothing to do
    }

    [Fact]
    public void Cdn_paths_for_a_distribution_serving_the_whole_store()
    {
        var paths = CloudFrontPurger.PathsFor(["demo/live.json", "demo/html/about/index.html", "demo/html/index.html"], "", 50);
        Assert.Equal(new[] { "/demo/html", "/demo/html/", "/demo/html/about", "/demo/html/about/", "/demo/html/about/index.html", "/demo/html/index.html", "/demo/live.json" }, paths);
    }

    [Fact]
    public void Cdn_paths_for_a_distribution_serving_one_sites_html_at_its_root()
    {
        var paths = CloudFrontPurger.PathsFor(["demo/live.json", "demo/html/index.html", "demo/html/blog/post-1/index.html", "other/html/index.html"], "demo/html", 50);
        Assert.Equal(new[] { "/", "/blog/post-1", "/blog/post-1/", "/blog/post-1/index.html", "/index.html" }, paths);
    }

    [Fact]
    public void Too_many_cdn_paths_become_one_wildcard()
    {
        var keys = Enumerable.Range(0, 30).Select(i => $"demo/html/p{i}/index.html");
        Assert.Equal(new[] { "/*" }, CloudFrontPurger.PathsFor(keys, "demo/html", 50));
        Assert.Empty(CloudFrontPurger.PathsFor(["other/live.json"], "demo", 50));
    }

    private sealed class RecordingPurger : ICdnPurger
    {
        public List<string> Keys { get; } = [];
        public bool Fail { get; init; }
        public Task PurgeAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
        {
            if (Fail) throw new InvalidOperationException("CloudFront is down");
            Keys.AddRange(keys);
            return Task.CompletedTask;
        }
    }
}

/// <summary>Just enough of IAmazonS3 for the publish target: put, get, metadata and delete against a dictionary.</summary>
public class FakeS3 : DispatchProxy
{
    public sealed record Stored(byte[] Body, string ContentType, string? CacheControl);

    private readonly Dictionary<string, Stored> _objects = new();

    public static IAmazonS3 Create() => DispatchProxy.Create<IAmazonS3, FakeS3>();

    public static Dictionary<string, Stored> Objects(IAmazonS3 s3) => ((FakeS3)(object)s3)._objects;

    private static AmazonS3Exception NotFound() => new("The specified key does not exist.") { StatusCode = HttpStatusCode.NotFound };

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (args?.FirstOrDefault())
        {
            case PutObjectRequest put:
            {
                using var buffer = new MemoryStream();
                put.InputStream.CopyTo(buffer);
                _objects[$"{put.BucketName}/{put.Key}"] = new Stored(buffer.ToArray(), put.ContentType, put.Headers.CacheControl);
                return Task.FromResult(new PutObjectResponse());
            }
            case GetObjectRequest get:
                return _objects.TryGetValue($"{get.BucketName}/{get.Key}", out var o)
                    ? Task.FromResult(new GetObjectResponse { ResponseStream = new MemoryStream(o.Body) })
                    : Task.FromException<GetObjectResponse>(NotFound());
            case GetObjectMetadataRequest head:
                return _objects.ContainsKey($"{head.BucketName}/{head.Key}")
                    ? Task.FromResult(new GetObjectMetadataResponse())
                    : Task.FromException<GetObjectMetadataResponse>(NotFound());
            case DeleteObjectRequest delete:
                _objects.Remove($"{delete.BucketName}/{delete.Key}");
                return Task.FromResult(new DeleteObjectResponse());
            default:
                throw new NotSupportedException($"FakeS3 does not implement {method?.Name}.");
        }
    }
}
