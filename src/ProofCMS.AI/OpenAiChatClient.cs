using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace ProofCMS.AI;

/// <summary>How an OpenAI-style endpoint wants its key.</summary>
public enum OpenAiAuth { Bearer, ApiKeyHeader }

/// <summary>
/// <see cref="IChatClient"/> over an OpenAI-style Chat Completions endpoint: OpenAI itself, Azure OpenAI (its v1 endpoint),
/// or a local or self-hosted server that speaks the same API (Ollama, LM Studio, vLLM).
/// </summary>
public sealed class OpenAiChatClient(HttpClient http, string providerName, string baseUrl, string? apiKey, string defaultModel,
    OpenAiAuth auth = OpenAiAuth.Bearer, bool jsonMode = true, bool legacyMaxTokens = false, int maxRetries = 2) : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var model = options?.ModelId ?? defaultModel;
        var turns = new JsonArray();
        foreach (var m in messages)
            turns.Add(new JsonObject
            {
                ["role"] = m.Role == ChatRole.System ? "system" : m.Role == ChatRole.Assistant ? "assistant" : "user",
                ["content"] = m.Text,
            });
        var body = new JsonObject { ["model"] = model, ["messages"] = turns };
        if (options?.MaxOutputTokens is { } max) body[legacyMaxTokens ? "max_tokens" : "max_completion_tokens"] = max;
        // The scorers reply with one JSON object; asking for JSON mode makes that dependable where the server supports it.
        if (jsonMode) body["response_format"] = new JsonObject { ["type"] = "json_object" };
        var json = body.ToJsonString();

        var text = await ProviderHttp.SendAsync(http, () =>
        {
            var msg = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                if (auth == OpenAiAuth.ApiKeyHeader) msg.Headers.Add("api-key", apiKey);
                else msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }
            msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return msg;
        }, maxRetries, cancellationToken);

        var root = ProviderHttp.ParseObject(text);
        var choice = (root["choices"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
        var content = choice?["message"]?["content"] switch
        {
            JsonValue v => v.ToString(),
            JsonArray parts => string.Join("\n", parts.OfType<JsonObject>().Select(p => p["text"]?.ToString())),
            _ => "",
        };
        var usage = root["usage"] is JsonObject u ? new UsageDetails
        {
            InputTokenCount = ProviderHttp.Long(u["prompt_tokens"]),
            OutputTokenCount = ProviderHttp.Long(u["completion_tokens"]),
            TotalTokenCount = ProviderHttp.Long(u["total_tokens"]),
            AdditionalCounts = ProviderHttp.Long(u["prompt_tokens_details"]?["cached_tokens"]) is { } cached
                ? new AdditionalPropertiesDictionary<long> { [ChatClientReviewModel.CacheReadTokens] = cached } : null,
        } : null;
        // Cached prompt tokens are part of prompt_tokens here; count them once, as cache reads.
        if (usage is { InputTokenCount: { } input } && usage.AdditionalCounts?.TryGetValue(ChatClientReviewModel.CacheReadTokens, out var c) == true)
            usage.InputTokenCount = Math.Max(0, input - c);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, content))
        {
            ModelId = root["model"]?.ToString() ?? model,
            FinishReason = choice?["finish_reason"]?.ToString() switch
            {
                "length" => ChatFinishReason.Length, "stop" => ChatFinishReason.Stop, "content_filter" => ChatFinishReason.ContentFilter, _ => null,
            },
            Usage = usage,
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata(providerName, new Uri(baseUrl), defaultModel)
        : serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
