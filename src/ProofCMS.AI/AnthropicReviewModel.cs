using ProofCMS.Services.Review;

namespace ProofCMS.AI;

public sealed class AnthropicOptions
{
    /// <summary>Organisation key used only for agent review (never a user's Studio key).</summary>
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = ReviewProviders.DefaultAnthropicModel;
    /// <summary>Model for small judgement jobs (brand and terminology). Empty: use <see cref="Model"/> for everything.</summary>
    public string SmallModel { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.anthropic.com";
    public int MaxTokens { get; set; } = 2000;
    /// <summary>Retries on rate limits and overload (429, 529, 5xx).</summary>
    public int MaxRetries { get; set; } = 2;
}

/// <summary>
/// Claude through the Messages API: <see cref="ChatClientReviewModel"/> over <see cref="AnthropicChatClient"/>. Kept for hosts that
/// build it directly; settings go through <see cref="ReviewModelFactory"/>.
/// </summary>
public sealed class AnthropicReviewModel(HttpClient http, AnthropicOptions options) : IReviewModel
{
    private readonly ChatClientReviewModel inner = new(
        new AnthropicChatClient(http, options.ApiKey, options.BaseUrl, options.Model, options.MaxRetries),
        ReviewProviders.Anthropic, options.Model, options.SmallModel, options.MaxTokens);

    public string Name => inner.Name;
    public Task<ReviewModelResult> ScoreAsync(ReviewModelRequest request, CancellationToken ct = default) => inner.ScoreAsync(request, ct);
}
