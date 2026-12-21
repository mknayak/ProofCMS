using Microsoft.Extensions.AI;
using ProofCMS.Services.Review;

namespace ProofCMS.AI;

/// <summary>Which AI model scores agent review, from deployment settings (<c>ProofCMS:Review</c>).</summary>
public sealed class ReviewModelOptions
{
    /// <summary>anthropic (default), openai, azure-openai, openai-compatible, custom (an <see cref="IChatClient"/> the host registers) or none.</summary>
    public string Provider { get; set; } = ReviewProviders.Anthropic;
    /// <summary>Organisation key used only for agent review (never a user's Studio key). Optional for openai-compatible.</summary>
    public string ApiKey { get; set; } = "";
    /// <summary>Model or deployment name. Defaults to claude-sonnet-5-5 for anthropic; required for every other provider.</summary>
    public string Model { get; set; } = "";
    /// <summary>Model for small judgement jobs (brand and terminology). Empty: use <see cref="Model"/> for everything.</summary>
    public string SmallModel { get; set; } = "";
    /// <summary>Endpoint. Defaults: https://api.anthropic.com, https://api.openai.com/v1. Required for azure-openai and openai-compatible.</summary>
    public string BaseUrl { get; set; } = "";
    public int MaxTokens { get; set; } = 2000;
    /// <summary>Retries on rate limits and overload (429, 529, 5xx).</summary>
    public int MaxRetries { get; set; } = 2;
    /// <summary>openai-compatible only: ask for JSON mode (response_format). Off by default because not every server supports it.</summary>
    public bool JsonMode { get; set; }
}

public static class ReviewProviders
{
    public const string Anthropic = "anthropic", OpenAi = "openai", AzureOpenAi = "azure-openai", OpenAiCompatible = "openai-compatible",
        Custom = "custom", None = "none";
    public static readonly IReadOnlyList<string> All = [Anthropic, OpenAi, AzureOpenAi, OpenAiCompatible, Custom, None];
    public const string DefaultAnthropicModel = "claude-sonnet-5-5";
}

/// <summary>
/// Builds the review model from settings. Every provider goes through <see cref="ChatClientReviewModel"/>, so scoring, parsing and
/// fail-closed handling are the same whichever model is picked. A missing key, model or endpoint gives
/// <see cref="UnavailableReviewModel"/> with the reason: every AI step then goes to a person.
/// </summary>
public static class ReviewModelFactory
{
    public static IReviewModel Create(ReviewModelOptions o, HttpClient http, IChatClient? hostClient = null)
    {
        var provider = (o.Provider ?? "").Trim().ToLowerInvariant();
        if (provider is "") provider = ReviewProviders.Anthropic;
        if (!ReviewProviders.All.Contains(provider))
            throw new InvalidOperationException($"ProofCMS:Review:Provider \"{o.Provider}\" isn't known. Use one of: {string.Join(", ", ReviewProviders.All)}.");
        if (provider == ReviewProviders.None) return new UnavailableReviewModel("no AI provider is configured (Review:Provider is none)");
        var (client, model, error) = Client(o, http, hostClient, o.JsonMode || provider is ReviewProviders.OpenAi or ReviewProviders.AzureOpenAi, "Review");
        if (client is null) return new UnavailableReviewModel(error!);
        var small = string.IsNullOrWhiteSpace(o.SmallModel) ? null : o.SmallModel.Trim();
        return new ChatClientReviewModel(client, provider, model!, small, o.MaxTokens);
    }

    /// <summary>
    /// The chat client for a provider's settings, or why there is none. <paramref name="section"/> names the settings in messages
    /// (Review or Writer). OpenAI's JSON mode is on for review, which reads JSON, and off for writing, which wants plain text.
    /// </summary>
    public static (IChatClient? Client, string? Model, string? Error) Client(ReviewModelOptions o, HttpClient http, IChatClient? hostClient, bool jsonMode, string section)
    {
        var provider = (o.Provider ?? "").Trim().ToLowerInvariant();
        if (provider is "") provider = ReviewProviders.Anthropic;
        if (!ReviewProviders.All.Contains(provider))
            throw new InvalidOperationException($"ProofCMS:{section}:Provider \"{o.Provider}\" isn't known. Use one of: {string.Join(", ", ReviewProviders.All)}.");
        var key = string.IsNullOrWhiteSpace(o.ApiKey) ? null : o.ApiKey.Trim();
        var model = string.IsNullOrWhiteSpace(o.Model) ? (provider == ReviewProviders.Anthropic ? ReviewProviders.DefaultAnthropicModel : null) : o.Model.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(o.BaseUrl) ? null : o.BaseUrl.Trim();
        if (model is null && provider != ReviewProviders.Custom)
            return (null, null, $"no AI provider is configured: {provider} needs a model name ({section}:Model)");
        switch (provider)
        {
            case ReviewProviders.Anthropic:
                if (key is null) return (null, null, $"no AI provider is configured: {provider} needs {(section == "Review" ? "a review API key" : "an API key")} ({section}:ApiKey)");
                return (new AnthropicChatClient(http, key, baseUrl ?? "https://api.anthropic.com", model!, o.MaxRetries), model, null);
            case ReviewProviders.OpenAi:
                if (key is null) return (null, null, $"no AI provider is configured: {provider} needs {(section == "Review" ? "a review API key" : "an API key")} ({section}:ApiKey)");
                return (new OpenAiChatClient(http, provider, baseUrl ?? "https://api.openai.com/v1", key, model!, jsonMode: jsonMode, maxRetries: o.MaxRetries), model, null);
            case ReviewProviders.AzureOpenAi:
                if (key is null) return (null, null, $"no AI provider is configured: {provider} needs {(section == "Review" ? "a review API key" : "an API key")} ({section}:ApiKey)");
                if (baseUrl is null) return (null, null, $"no AI provider is configured: azure-openai needs its endpoint ({section}:BaseUrl, e.g. https://<resource>.openai.azure.com/openai/v1)");
                return (new OpenAiChatClient(http, provider, baseUrl, key, model!, OpenAiAuth.ApiKeyHeader, jsonMode: jsonMode, maxRetries: o.MaxRetries), model, null);
            case ReviewProviders.OpenAiCompatible:
                if (baseUrl is null) return (null, null, $"no AI provider is configured: openai-compatible needs its endpoint ({section}:BaseUrl, e.g. http://localhost:11434/v1)");
                return (new OpenAiChatClient(http, provider, baseUrl, key, model!, jsonMode: jsonMode && o.JsonMode, legacyMaxTokens: true, maxRetries: o.MaxRetries), model, null);
            default: // custom
                if (hostClient is null) return (null, null, $"no AI provider is configured: {section}:Provider is custom but the host registered no IChatClient");
                return (hostClient, model ?? hostClient.GetService<ChatClientMetadata>()?.DefaultModelId ?? "default", null);
        }
    }
}
