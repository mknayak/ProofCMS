using Microsoft.Extensions.AI;
using ProofCMS.Services.Review;

namespace ProofCMS.AI;

/// <summary>
/// The one review model ProofCMS uses: any <see cref="IChatClient"/> (Anthropic, OpenAI, Azure OpenAI, a local OpenAI-compatible
/// server, or a client the host registers). Any failure becomes <see cref="ReviewModelUnavailableException"/>, which ProofCMS treats
/// as "a person must check this": it never auto-approves on an error.
/// </summary>
public sealed class ChatClientReviewModel(IChatClient client, string provider, string model, string? smallModel = null, int maxTokens = 2000) : IReviewModel
{
    /// <summary>Usage counts adapters may add to <see cref="UsageDetails.AdditionalCounts"/> for prompt caching.</summary>
    public const string CacheReadTokens = "CacheReadInputTokens";
    public const string CacheWriteTokens = "CacheCreationInputTokens";

    public string Name => $"{provider}:{model}";

    public async Task<ReviewModelResult> ScoreAsync(ReviewModelRequest request, CancellationToken ct = default)
    {
        var modelId = request.Tier == ModelTier.Small && !string.IsNullOrWhiteSpace(smallModel) ? smallModel! : model;
        // No temperature: some current models reject it. Consistency comes from the fixed prompts, the strict JSON reply and
        // version-bound results. The system message holds the stable part (instructions and rules), so providers can cache it.
        var messages = new List<ChatMessage> { new(ChatRole.System, request.System), new(ChatRole.User, request.Prompt) };
        var options = new ChatOptions { ModelId = modelId, MaxOutputTokens = maxTokens };
        ChatResponse response;
        try { response = await client.GetResponseAsync(messages, options, ct); }
        catch (ReviewModelUnavailableException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new ReviewModelUnavailableException($"the AI provider ({provider}) failed: {ex.Message}", ex); }

        if (response.FinishReason == ChatFinishReason.Length) throw new ReviewModelUnavailableException("the scorer's reply was cut off");
        var text = response.Text;
        if (string.IsNullOrWhiteSpace(text)) throw new ReviewModelUnavailableException("the scorer returned no text");
        return ReviewModelReply.Parse(text) with { Usage = Usage(response.Usage), Model = $"{provider}:{modelId}" };
    }

    private static ReviewUsage? Usage(UsageDetails? u)
    {
        if (u is null) return null;
        static int I(long? n) => n is null ? 0 : (int)Math.Min(int.MaxValue, n.Value);
        long? Extra(string key) => u.AdditionalCounts is { } c && c.TryGetValue(key, out var v) ? v : null;
        return new ReviewUsage(I(u.InputTokenCount), I(u.OutputTokenCount), I(Extra(CacheReadTokens)), I(Extra(CacheWriteTokens)));
    }
}
