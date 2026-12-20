using Microsoft.Extensions.AI;
using ProofCMS.Services.Jobs;

namespace ProofCMS.AI;

/// <summary>The model AI Jobs write with: any <see cref="IChatClient"/>, plain text out. Any failure becomes <see cref="JobWriterUnavailableException"/>.</summary>
public sealed class ChatClientJobWriter(IChatClient client, string provider, string model) : IJobWriter
{
    public string Name => $"{provider}:{model}";

    public async Task<JobWriteResult> WriteAsync(JobWriteRequest request, CancellationToken ct = default)
    {
        var messages = new List<ChatMessage> { new(ChatRole.System, request.System), new(ChatRole.User, request.Prompt) };
        ChatResponse response;
        try { response = await client.GetResponseAsync(messages, new ChatOptions { ModelId = model, MaxOutputTokens = request.MaxTokens }, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new JobWriterUnavailableException($"the writing model ({provider}) failed: {ex.Message}", ex); }
        if (response.FinishReason == ChatFinishReason.Length) throw new JobWriterUnavailableException("the writing model's reply was cut off");
        var text = response.Text;
        if (string.IsNullOrWhiteSpace(text)) throw new JobWriterUnavailableException("the writing model returned no text");
        var u = response.Usage;
        return new JobWriteResult(text, (u?.InputTokenCount ?? 0) + (u?.OutputTokenCount ?? 0));
    }
}

/// <summary>
/// Builds the AI Jobs writer from ProofCMS:Writer, which takes the same settings as ProofCMS:Review (Provider, ApiKey, Model, BaseUrl).
/// It's separate on purpose: the review key is for scoring, so writing with it is an explicit choice (Writer:UseReviewModel=true).
/// </summary>
public static class JobWriterFactory
{
    public static IJobWriter Create(ReviewModelOptions? o, HttpClient http, IChatClient? hostClient = null)
    {
        if (o is null || string.IsNullOrWhiteSpace(o.Provider) || o.Provider.Trim().Equals(ReviewProviders.None, StringComparison.OrdinalIgnoreCase))
            return new UnavailableJobWriter("no writing model is configured (set ProofCMS:Writer, or Writer:UseReviewModel=true)");
        var (client, model, error) = ReviewModelFactory.Client(o, http, hostClient, jsonMode: false, section: "Writer");
        return client is null ? new UnavailableJobWriter(error!) : new ChatClientJobWriter(client, o.Provider.Trim().ToLowerInvariant(), model!);
    }
}
