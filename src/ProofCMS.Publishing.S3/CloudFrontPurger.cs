using Amazon.CloudFront;
using Amazon.CloudFront.Model;

namespace ProofCMS.Publishing.S3;

/// <summary>Removes changed store keys from a CDN's cache after a publish goes live.</summary>
public interface ICdnPurger
{
    Task PurgeAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);
}

/// <summary>
/// Creates one CloudFront invalidation per distribution for the keys it serves.
/// HTML pages are stored as <c>.../index.html</c>, so their folder URLs (<c>/about</c>, <c>/about/</c>) are purged too.
/// </summary>
public sealed class CloudFrontPurger(IAmazonCloudFront cloudFront, CloudFrontOptions options) : ICdnPurger
{
    public async Task PurgeAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        foreach (var distribution in options.Distributions.Where(d => !string.IsNullOrWhiteSpace(d.Id)))
        {
            var paths = PathsFor(keys, distribution.KeyPrefix, options.MaxPathsPerInvalidation);
            if (paths.Count == 0) continue;
            await cloudFront.CreateInvalidationAsync(new CreateInvalidationRequest
            {
                DistributionId = distribution.Id,
                InvalidationBatch = new InvalidationBatch
                {
                    CallerReference = $"proofcms-{Guid.NewGuid():N}",
                    Paths = new Paths { Quantity = paths.Count, Items = paths.ToList() },
                },
            }, ct);
        }
    }

    /// <summary>
    /// The CDN paths to invalidate for changed store keys on a distribution that serves <paramref name="keyPrefix"/> at its root.
    /// Over <paramref name="maxPaths"/> paths, a single <c>/*</c> wildcard is returned instead.
    /// </summary>
    public static IReadOnlyList<string> PathsFor(IEnumerable<string> keys, string keyPrefix, int maxPaths)
    {
        var prefix = keyPrefix.Trim('/');
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in keys)
        {
            var key = raw.TrimStart('/');
            string rest;
            if (prefix.Length == 0) rest = key;
            else if (key == prefix) rest = "";
            else if (key.StartsWith(prefix + "/", StringComparison.Ordinal)) rest = key[(prefix.Length + 1)..];
            else continue;

            var path = "/" + rest;
            paths.Add(path);
            if (path == "/index.html" || path.EndsWith("/index.html", StringComparison.Ordinal))
            {
                var folder = path[..^"index.html".Length]; // "/" or "/about/"
                paths.Add(folder);
                if (folder.Length > 1) paths.Add(folder.TrimEnd('/'));
            }
        }
        if (paths.Count > Math.Max(1, maxPaths)) return ["/*"];
        return paths.ToList();
    }
}
