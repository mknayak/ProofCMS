using System.Data.Common;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Publishing.FileSystem;
using ProofCMS.Publishing.S3;
using ProofCMS.Repository;
using ProofCMS.Repository.PostgreSql;
using ProofCMS.Search;
using ProofCMS.Search.Db;
using ProofCMS.Search.Vector;
using ProofCMS.Services;
using ProofCMS.Services.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ProofCMS.Hosting;

/// <summary>
/// The one place implementations are chosen (hosts only, per the dependency rules):
/// PostgreSQL store and search, publish target (file system or S3 + CloudFront), publish compiler.
/// Shared by ProofCMS.MCP and ProofCMS.Worker (linked source file).
/// </summary>
public static class HostComposition
{
    public static IServiceCollection AddProofCms(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("ProofCMS")
            ?? throw new InvalidOperationException("Set ConnectionStrings:ProofCMS (appsettings.json or PROOFCMS__ env).");
        var section = config.GetSection("ProofCMS");
        var cms = new CmsOptions
        {
            AuthoringBaseUrl = section["AuthoringBaseUrl"] ?? "http://localhost:5080",
            PreviewSigningKey = section["PreviewSigningKey"] ?? "dev-only-change-me",
            // People sign in with OAuth. Personal API keys are a development convenience, off unless configured.
            AllowPersonalApiKeys = string.Equals(section["Auth:AllowPersonalApiKeys"], "true", StringComparison.OrdinalIgnoreCase),
            PersonalKeysSkipStepUp = string.Equals(section["Auth:PersonalKeysSkipStepUp"], "true", StringComparison.OrdinalIgnoreCase),
            AllowLocalWebhooks = string.Equals(section["Webhooks:AllowLocalHttp"], "true", StringComparison.OrdinalIgnoreCase),
            // Agent review: on for sites that don't say otherwise only when configured (site settings.review.enabled wins).
            ReviewEnabledByDefault = string.Equals(section["Review:Enabled"], "true", StringComparison.OrdinalIgnoreCase),
        };
        if (int.TryParse(section["Review:ModelTimeoutSeconds"], out var rts) && rts > 0) cms.ReviewModelTimeout = TimeSpan.FromSeconds(rts);
        // Platform guardrails and defaults: deployment config, not per-site settings. Sites tune inside them via versioned review configs.
        var g = section.GetSection("Review:Guardrails");
        int GI(string k, int d) => int.TryParse(g[k], out var v) ? v : d;
        cms.ReviewGuardrails = new ProofCMS.Workflow.ReviewGuardrails(
            MinThreshold: GI("MinThreshold", 50), MaxTokenBudget: GI("MaxTokenBudget", 100_000),
            RequireSecondAdmin: !string.Equals(g["RequireSecondAdmin"], "false", StringComparison.OrdinalIgnoreCase),
            DefaultMinorEditWords: GI("DefaultMinorEditWords", 30), DefaultTokenBudget: GI("DefaultTokenBudget", 15_000),
            DefaultSpotCheckRate: double.TryParse(g["DefaultSpotCheckRate"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sr) ? sr : 0.05,
            DefaultSharedUsageLimit: GI("DefaultSharedUsageLimit", 10));
        // The model that scores agent review: one connector (an IChatClient) for any provider. Claude stays the default.
        // The key is the organisation's (not a Studio user's). Without a usable provider, review fails closed: drafts go to an Approver.
        // An empty value (e.g. compose passing an unset variable) means "not set", so the next source is tried.
        static string? Set(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var provider = Set(section["Review:Provider"]) ?? Set(config["PROOFCMS_REVIEW_PROVIDER"]) ?? ProofCMS.AI.ReviewProviders.Anthropic;
        var isAnthropic = string.Equals(provider, ProofCMS.AI.ReviewProviders.Anthropic, StringComparison.OrdinalIgnoreCase);
        var reviewKey = Set(section["Review:ApiKey"]) ?? Set(config["PROOFCMS_REVIEW_API_KEY"])
            ?? (isAnthropic ? Set(section["Review:AnthropicApiKey"]) ?? Set(config["STUDIO_ANTHROPIC_API_KEY"]) : null);
        var reviewModel = new ProofCMS.AI.ReviewModelOptions
        {
            Provider = provider,
            ApiKey = reviewKey ?? "",
            Model = Set(section["Review:Model"]) ?? Set(config["PROOFCMS_REVIEW_MODEL"]) ?? "",
            // Small model for brand and terminology judgement; empty = the main model for everything.
            SmallModel = Set(section["Review:SmallModel"]) ?? Set(config["PROOFCMS_REVIEW_SMALL_MODEL"]) ?? "",
            BaseUrl = Set(section["Review:BaseUrl"]) ?? Set(config["PROOFCMS_REVIEW_BASE_URL"]) ?? (isAnthropic ? Set(section["Review:AnthropicBaseUrl"]) : null) ?? "",
            JsonMode = string.Equals(section["Review:JsonMode"], "true", StringComparison.OrdinalIgnoreCase),
        };
        // AI Jobs write with their own model settings (ProofCMS:Writer, same keys as Review). Writer:UseReviewModel=true reuses the
        // review model's settings instead; without either, jobs can be planned but not run.
        ProofCMS.AI.ReviewModelOptions? writerModel = null;
        if (string.Equals(section["Writer:UseReviewModel"], "true", StringComparison.OrdinalIgnoreCase)) writerModel = reviewModel;
        else if (Set(section["Writer:Provider"]) is { } writerProvider)
            writerModel = new ProofCMS.AI.ReviewModelOptions
            {
                Provider = writerProvider, ApiKey = Set(section["Writer:ApiKey"]) ?? "", Model = Set(section["Writer:Model"]) ?? "",
                BaseUrl = Set(section["Writer:BaseUrl"]) ?? "",
            };
        var publishing = new PublishingOptions
        {
            PublicBaseUrl = section["PublicBaseUrl"],
            FormsBaseUrl = section["FormsBaseUrl"] ?? section["AuthoringBaseUrl"],
            RenderHtml = !string.Equals(section["RenderHtml"], "false", StringComparison.OrdinalIgnoreCase),
            WidelySharedThreshold = int.TryParse(section["WidelySharedThreshold"], out var wst) ? wst : 100,
        };
        var publishRoot = section["PublishRoot"] ?? Path.Combine(AppContext.BaseDirectory, "published");

        services.AddSingleton<DbDataSource>(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IStore>(sp => new PgStore(sp.GetRequiredService<DbDataSource>()));
        services.AddSingleton(sp => new PgSearch(sp.GetRequiredService<DbDataSource>(), section["TextSearchConfig"] ?? "english"));
        services.AddSingleton<ISearchIndexer>(sp => sp.GetRequiredService<PgSearch>());

        // Hybrid search (Phase 2): local ONNX embeddings + pgvector, merged with keyword search by rank fusion.
        // Without model files or the pgvector extension, search stays keyword-only.
        var emb = section.GetSection("Embeddings");
        var modelPath = emb["ModelPath"] ?? "../../models/bge-small-en-v1.5/model.onnx";
        var vocabPath = emb["VocabPath"] ?? Path.Combine(Path.GetDirectoryName(modelPath) ?? ".", "vocab.txt");
        var modelId = emb["ModelId"] ?? "bge-small-en-v1.5";
        var embeddingsOn = !string.Equals(emb["Enabled"], "false", StringComparison.OrdinalIgnoreCase) && File.Exists(modelPath) && File.Exists(vocabPath);
        if (embeddingsOn)
        {
            services.AddSingleton<IEmbedder>(_ => new OnnxEmbedder(modelPath, vocabPath, modelId));
            services.AddSingleton<IVectorStore>(sp => new PgVectorStore(sp.GetRequiredService<DbDataSource>(), modelId));
            services.AddSingleton(sp => new EmbeddingBackfill(sp.GetRequiredService<IVectorStore>(), sp.GetRequiredService<IEmbedder>()));
        }
        services.AddSingleton(sp => new HybridSearchService(
            sp.GetRequiredService<PgSearch>(), sp.GetRequiredService<PgSearch>(),
            sp.GetService<IVectorStore>(), sp.GetService<IEmbedder>()));
        services.AddSingleton<ISearchService>(sp => sp.GetRequiredService<HybridSearchService>());
        services.AddSingleton<ISimilaritySearch>(sp => sp.GetRequiredService<HybridSearchService>());
        services.AddPublishTarget(section, publishRoot);
        services.AddMediaLibrary(section, publishRoot);
        services.AddSingleton(publishing);
        services.AddSingleton(cms);
        services.AddSingleton<PublishCompiler>();
        services.AddSingleton<IPublisher>(sp => sp.GetRequiredService<PublishCompiler>());
        // Recoverable secrets (TOTP, webhook signing keys) are encrypted with Data Protection. MCP host and Worker share the keys.
        var keysPath = section["DataProtectionKeysPath"] ?? section["Auth:DataProtectionKeysPath"] ?? Path.Combine(AppContext.BaseDirectory, "keys");
        // Keep the pre-rename application name: Data Protection isolates keys by it, so changing it would make
        // every stored TOTP and webhook secret unreadable.
        services.AddDataProtection().SetApplicationName("LiteCMS").PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton(sp =>
        {
            var ctx = ActivatorUtilities.CreateInstance<CmsContext>(sp);
            ctx.Secrets = sp.GetRequiredService<ISecretProtector>();
            ctx.Media = sp.GetRequiredService<MediaLibrary>();
            // A host can register its own Microsoft.Extensions.AI IChatClient and set Review:Provider to custom.
            ctx.ReviewModel = ProofCMS.AI.ReviewModelFactory.Create(reviewModel, new HttpClient { Timeout = TimeSpan.FromSeconds(120) },
                sp.GetService<Microsoft.Extensions.AI.IChatClient>());
            ctx.JobWriter = ProofCMS.AI.JobWriterFactory.Create(writerModel, new HttpClient { Timeout = TimeSpan.FromSeconds(120) },
                sp.GetService<Microsoft.Extensions.AI.IChatClient>());
            return ctx;
        });
        services.AddSingleton<Authenticator>();
        services.AddSingleton<OutboxProcessor>();
        services.AddSingleton<ScheduledPublisher>();

        // Use cases: one class per use case, all stateless over CmsContext.
        foreach (var type in typeof(CmsContext).Assembly.GetExportedTypes())
            if (type is { IsClass: true, IsAbstract: false } && type.Namespace?.StartsWith("ProofCMS.Services", StringComparison.Ordinal) == true
                && type.GetConstructors().Any(c => c.GetParameters() is [{ ParameterType: var p }] && p == typeof(CmsContext)))
                services.AddSingleton(type);
        return services;
    }

    internal static Amazon.S3.IAmazonS3 S3Client(S3PublishOptions s3Options)
    {
        var config = new Amazon.S3.AmazonS3Config { ForcePathStyle = s3Options.ForcePathStyle };
        if (!string.IsNullOrWhiteSpace(s3Options.Region)) config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(s3Options.Region);
        if (!string.IsNullOrWhiteSpace(s3Options.ServiceUrl)) config.ServiceURL = s3Options.ServiceUrl;
        return new Amazon.S3.AmazonS3Client(config);
    }

    /// <summary>
    /// The published store: <c>ProofCMS:Publish:Target</c> = <c>FileSystem</c> (default, development) or <c>S3</c>
    /// (production: S3 bucket, optional CloudFront purge). AWS credentials come from the SDK's default chain
    /// (environment, shared profile, or the instance/task role), never from appsettings.
    /// </summary>
    private static void AddPublishTarget(this IServiceCollection services, IConfigurationSection section, string publishRoot)
    {
        var kind = section["Publish:Target"] ?? "FileSystem";
        if (string.Equals(kind, "FileSystem", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IPublishTarget>(new FileSystemPublishTarget(publishRoot));
            return;
        }
        if (!string.Equals(kind, "S3", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"ProofCMS:Publish:Target must be FileSystem or S3, not '{kind}'.");

        var s3Options = section.GetSection("Publish:S3").Get<S3PublishOptions>() ?? new S3PublishOptions();
        var cdnOptions = section.GetSection("Publish:CloudFront").Get<CloudFrontOptions>() ?? new CloudFrontOptions();
        services.AddSingleton<Amazon.S3.IAmazonS3>(_ => S3Client(s3Options));
        services.AddSingleton<IPublishTarget>(sp =>
        {
            ICdnPurger? purger = cdnOptions.Distributions.Any(d => !string.IsNullOrWhiteSpace(d.Id))
                // CloudFront is a global service; its API lives in us-east-1.
                ? new CloudFrontPurger(new Amazon.CloudFront.AmazonCloudFrontClient(Amazon.RegionEndpoint.USEast1), cdnOptions)
                : null;
            var log = sp.GetService<ILoggerFactory>()?.CreateLogger("ProofCMS.Publishing.S3");
            return new S3PublishTarget(sp.GetRequiredService<Amazon.S3.IAmazonS3>(), s3Options, purger,
                e => log?.LogWarning(e, "CDN purge failed after publish; the CDN serves the old copy until its cache expires."));
        });
    }
}

public static class MediaComposition
{
    /// <summary>
    /// Uploaded media originals, kept private until a page that uses them is published. <c>ProofCMS:Media:Store</c> follows the
    /// publish target unless set: <c>FileSystem</c> writes to <c>MediaRoot</c> (default: <c>media</c> beside <c>PublishRoot</c>);
    /// <c>S3</c> writes to <c>Media:S3:Bucket</c> (default: the publish bucket) under <c>Media:S3:Prefix</c> (default: the publish
    /// prefix plus <c>_uploads</c>), which a CloudFront origin path of <c>/{site}/html</c> never serves.
    /// </summary>
    internal static void AddMediaLibrary(this IServiceCollection services, IConfigurationSection section, string publishRoot)
    {
        var options = section.GetSection("Media").Get<MediaOptions>() ?? new MediaOptions();
        services.AddSingleton(options);
        var kind = section["Media:Store"] ?? section["Publish:Target"] ?? "FileSystem";
        if (string.Equals(kind, "FileSystem", StringComparison.OrdinalIgnoreCase))
        {
            var root = section["MediaRoot"] ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(publishRoot).TrimEnd(Path.DirectorySeparatorChar)) ?? ".", "media");
            services.AddSingleton(new MediaLibrary(new FileSystemPublishTarget(root), options));
            return;
        }
        if (!string.Equals(kind, "S3", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"ProofCMS:Media:Store must be FileSystem or S3, not '{kind}'.");

        var publishS3 = section.GetSection("Publish:S3").Get<S3PublishOptions>() ?? new S3PublishOptions();
        var mediaS3 = section.GetSection("Media:S3");
        var s3Options = new S3PublishOptions
        {
            Bucket = mediaS3["Bucket"] is { Length: > 0 } b ? b : publishS3.Bucket,
            Prefix = mediaS3["Prefix"] is { Length: > 0 } p ? p : string.Join('/', new[] { publishS3.Prefix.Trim('/'), "_uploads" }.Where(x => x.Length > 0)),
            Region = publishS3.Region, ServiceUrl = publishS3.ServiceUrl, ForcePathStyle = publishS3.ForcePathStyle,
            // Originals are never served by the CDN; keep caches out of it.
            ImmutableCacheControl = "private, no-store", MutableCacheControl = "private, no-store",
        };
        services.AddSingleton(sp =>
        {
            // Reuse the publishing S3 client when there is one.
            var s3 = sp.GetService<Amazon.S3.IAmazonS3>() ?? HostComposition.S3Client(s3Options);
            return new MediaLibrary(new S3PublishTarget(s3, s3Options), options);
        });
    }
}

public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    // Pre-rename purpose string, kept on purpose: secrets protected under it must stay readable.
    private readonly IDataProtector _p = provider.CreateProtector("LiteCMS.Secrets.v1");
    public string Protect(byte[] secret) => Convert.ToBase64String(_p.Protect(secret));
    public byte[] Unprotect(string protectedSecret) => _p.Unprotect(Convert.FromBase64String(protectedSecret));
}
