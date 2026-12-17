using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ProofCMS.Services.Review;

namespace ProofCMS.AI;

/// <summary>
/// <see cref="IChatClient"/> over the Anthropic Messages API. The system message is marked for prompt caching, so the stable
/// instructions and rules are cached across reviews.
/// </summary>
public sealed class AnthropicChatClient(HttpClient http, string apiKey, string baseUrl = "https://api.anthropic.com", string defaultModel = "claude-sonnet-5-5", int maxRetries = 2) : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new ReviewModelUnavailableException("no review API key is configured");
        var model = options?.ModelId ?? defaultModel;
        var system = new JsonArray();
        var turns = new JsonArray();
        foreach (var m in messages)
        {
            if (m.Role == ChatRole.System)
                system.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text, ["cache_control"] = new JsonObject { ["type"] = "ephemeral" } });
            else
                turns.Add(new JsonObject { ["role"] = m.Role == ChatRole.Assistant ? "assistant" : "user", ["content"] = m.Text });
        }
        var body = new JsonObject { ["model"] = model, ["max_tokens"] = options?.MaxOutputTokens ?? 2000, ["messages"] = turns };
        if (system.Count > 0) body["system"] = system;
        var json = body.ToJsonString();

        var text = await ProviderHttp.SendAsync(http, () =>
        {
            var msg = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/v1/messages") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            msg.Headers.Add("x-api-key", apiKey);
            msg.Headers.Add("anthropic-version", "2023-06-01");
            msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return msg;
        }, maxRetries, cancellationToken);

        var root = ProviderHttp.ParseObject(text);
        var reply = string.Join("\n", (root["content"] as JsonArray)?.OfType<JsonObject>().Where(c => c["type"]?.ToString() == "text").Select(c => c["text"]?.ToString()) ?? []);
        var usage = root["usage"] is JsonObject u ? new UsageDetails
        {
            InputTokenCount = ProviderHttp.Long(u["input_tokens"]),
            OutputTokenCount = ProviderHttp.Long(u["output_tokens"]),
            AdditionalCounts = new AdditionalPropertiesDictionary<long>
            {
                [ChatClientReviewModel.CacheReadTokens] = ProviderHttp.Long(u["cache_read_input_tokens"]) ?? 0,
                [ChatClientReviewModel.CacheWriteTokens] = ProviderHttp.Long(u["cache_creation_input_tokens"]) ?? 0,
            },
        } : null;
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, reply))
        {
            ModelId = root["model"]?.ToString() ?? model,
            FinishReason = root["stop_reason"]?.ToString() switch { "max_tokens" => ChatFinishReason.Length, "end_turn" or "stop_sequence" => ChatFinishReason.Stop, _ => null },
            Usage = usage,
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Review needs the whole reply, so streaming is the full response as one update.
        foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("anthropic", new Uri(baseUrl), defaultModel)
        : serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
