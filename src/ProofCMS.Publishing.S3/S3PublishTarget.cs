using System.Net;
using Amazon.S3;
using Amazon.S3.Model;

namespace ProofCMS.Publishing.S3;

/// <summary>
/// Production publish target: the published store in an S3 bucket (or an S3-compatible store), served by a CDN.
/// Every key is one object, and S3 replaces an object atomically, so a reader never sees a half-written object or live pointer.
/// Content-addressed keys get a long immutable Cache-Control; keys that change on publish get a short one and are purged.
/// </summary>
public sealed class S3PublishTarget : IPublishTarget
{
    private readonly IAmazonS3 _s3;
    private readonly S3PublishOptions _options;
    private readonly ICdnPurger? _purger;
    private readonly Action<Exception>? _onPurgeError;
    private readonly string _prefix;

    /// <param name="purger">CDN purge after the live pointer switches; null = no CDN purge.</param>
    /// <param name="onPurgeError">
    /// Called when a purge fails. The publish has already gone live by then, so a purge failure is reported, not thrown:
    /// visitors see the new content once the CDN's short TTL runs out.
    /// </param>
    public S3PublishTarget(IAmazonS3 s3, S3PublishOptions options, ICdnPurger? purger = null, Action<Exception>? onPurgeError = null)
    {
        if (string.IsNullOrWhiteSpace(options.Bucket)) throw new ArgumentException("Set ProofCMS:Publish:S3:Bucket.", nameof(options));
        _s3 = s3;
        _options = options;
        _purger = purger;
        _onPurgeError = onPurgeError;
        _prefix = options.Prefix.Trim('/');
    }

    /// <summary>The S3 object key for a store key: the bucket prefix plus the key. Rejects keys that try to leave the store.</summary>
    public string ObjectKey(string key)
    {
        var k = key.TrimStart('/');
        if (k.Length == 0 || k.Split('/').Any(seg => seg is "" or "." or ".."))
            throw new ArgumentException($"Invalid publish key: {key}");
        return _prefix.Length == 0 ? k : $"{_prefix}/{k}";
    }

    /// <summary>
    /// Content-addressed keys never change under the same name (<c>objects/</c>, <c>manifests/</c>, and media at
    /// <c>html/_media/</c>, whose names carry a content hash); everything else changes on publish.
    /// </summary>
    public static bool IsImmutable(string key)
    {
        var parts = key.TrimStart('/').Split('/');
        return (parts.Length >= 3 && parts[1] is "objects" or "manifests")
            || (parts.Length >= 4 && parts[1] == "html" && parts[2] == "_media");
    }

    public static string CacheControlFor(string key, S3PublishOptions options) =>
        IsImmutable(key) ? options.ImmutableCacheControl : options.MutableCacheControl;

    public async Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        try
        {
            await _s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = _options.Bucket, Key = ObjectKey(key) }, ct);
            return true;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task WriteAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct = default)
    {
        using var body = new MemoryStream(content.ToArray(), writable: false);
        var request = new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = ObjectKey(key),
            InputStream = body,
            ContentType = contentType,
            AutoCloseStream = false,
        };
        request.Headers.CacheControl = CacheControlFor(key, _options);
        await _s3.PutObjectAsync(request, ct);
    }

    public async Task<byte[]?> ReadAsync(string key, CancellationToken ct = default)
    {
        try
        {
            using var response = await _s3.GetObjectAsync(new GetObjectRequest { BucketName = _options.Bucket, Key = ObjectKey(key) }, ct);
            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, ct);
            return buffer.ToArray();
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default) =>
        await _s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _options.Bucket, Key = ObjectKey(key) }, ct);

    public async Task PurgeAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        if (_purger is null || keys.Count == 0) return;
        try
        {
            await _purger.PurgeAsync(keys, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _onPurgeError?.Invoke(e);
        }
    }
}
