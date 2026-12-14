namespace ProofCMS.Publishing.S3;

/// <summary>Where the published store lives in S3, and how the CDN caches it. Bound from <c>ProofCMS:Publish:S3</c>.</summary>
public sealed class S3PublishOptions
{
    /// <summary>Bucket that holds the published store. Required.</summary>
    public string Bucket { get; set; } = "";

    /// <summary>Optional key prefix inside the bucket, e.g. <c>proofcms</c>: keys become <c>proofcms/{site}/objects/...</c>.</summary>
    public string Prefix { get; set; } = "";

    /// <summary>AWS region, e.g. <c>ap-southeast-1</c>. Empty = the SDK's default (AWS_REGION, profile).</summary>
    public string Region { get; set; } = "";

    /// <summary>Optional endpoint for S3-compatible stores (MinIO, Cloudflare R2). Empty = AWS S3.</summary>
    public string ServiceUrl { get; set; } = "";

    /// <summary>Path-style addressing, needed by MinIO and some S3-compatible stores.</summary>
    public bool ForcePathStyle { get; set; }

    /// <summary>
    /// Cache-Control for content-addressed keys (<c>objects/</c>, <c>manifests/</c>): their bytes never change under the same key.
    /// </summary>
    public string ImmutableCacheControl { get; set; } = "public, max-age=31536000, immutable";

    /// <summary>
    /// Cache-Control for keys that change on every publish (live pointer, HTML, redirects, sitemap, llms.txt).
    /// Browsers revalidate after a minute; the CDN keeps them for a day because publishing purges what changed.
    /// </summary>
    public string MutableCacheControl { get; set; } = "public, max-age=60, s-maxage=86400";
}

/// <summary>One CloudFront distribution in front of the store. Bound from <c>ProofCMS:Publish:CloudFront:Distributions</c>.</summary>
public sealed class CloudFrontDistribution
{
    /// <summary>The distribution id, e.g. <c>E2ABCDEF123456</c>.</summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// The store key prefix that this distribution serves at its root (its origin path, without the bucket <c>Prefix</c>).
    /// Empty = the whole store, so <c>demo/html/about/index.html</c> is <c>/demo/html/about/index.html</c>.
    /// <c>demo/html</c> = one site's HTML at the root, so the same key is <c>/about/index.html</c>.
    /// Keys outside the prefix are not purged on this distribution.
    /// </summary>
    public string KeyPrefix { get; set; } = "";
}

/// <summary>CloudFront purge settings. Bound from <c>ProofCMS:Publish:CloudFront</c>.</summary>
public sealed class CloudFrontOptions
{
    public List<CloudFrontDistribution> Distributions { get; set; } = [];

    /// <summary>
    /// Above this many paths, one wildcard invalidation (<c>/*</c> under the distribution) replaces the list.
    /// CloudFront bills paths past the first 1,000 a month, and a wildcard counts as one.
    /// </summary>
    public int MaxPathsPerInvalidation { get; set; } = 50;
}
