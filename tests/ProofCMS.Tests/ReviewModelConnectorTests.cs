using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ProofCMS.AI;
using ProofCMS.Services.Review;
using ProofCMS.Workflow;
using Xunit;

namespace ProofCMS.Tests;

/// <summary>One connector for the review model: any IChatClient, picked in settings, with Claude as the default.</summary>
public class ReviewModelConnectorTests
{
    private const string Reply = """{"score":88,"checks":[{"name":"Purpose","passed":true,"evidence":"ok"}]}""";
    private static ReviewModelRequest Req(ModelTier tier = ModelTier.Large) => new(ReviewDimension.Intent, "system rules", "the draft", tier);

    private sealed class Capture(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public JsonObject? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }
    }

    private static string OpenAiReply(string content, string finish = "stop") => new JsonObject
    {
        ["model"] = "gpt-test",
        ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content }, ["finish_reason"] = finish }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = 1000, ["completion_tokens"] = 50, ["total_tokens"] = 1050, ["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = 800 } },
    }.ToJsonString();

    [Fact]
    public void Settings_pick_the_provider_and_missing_pieces_fail_closed_with_the_reason()
    {
        var http = new HttpClient();
        IReviewModel Make(string provider, string key = "", string model = "", string baseUrl = "") =>
            ReviewModelFactory.Create(new ReviewModelOptions { Provider = provider, ApiKey = key, Model = model, BaseUrl = baseUrl }, http);

        Assert.Equal("anthropic:claude-sonnet-5-5", Make("anthropic", key: "sk").Name); // Claude stays the default model
        Assert.Equal("anthropic:claude-sonnet-5-5", Make("", key: "sk").Name);
        Assert.Equal("openai:gpt-test", Make("OpenAI", key: "sk", model: "gpt-test").Name);
        Assert.Equal("azure-openai:my-deployment", Make("azure-openai", key: "k", model: "my-deployment", baseUrl: "https://r.openai.azure.com/openai/v1").Name);
        Assert.Equal("openai-compatible:llama3.3", Make("openai-compatible", model: "llama3.3", baseUrl: "http://localhost:11434/v1").Name); // no key needed

        foreach (var (model, why) in new[]
        {
            (Make("anthropic"), "needs a review API key"),
            (Make("openai", key: "sk"), "needs a model name"),
            (Make("azure-openai", key: "k", model: "d"), "needs its endpoint"),
            (Make("openai-compatible", model: "m"), "needs its endpoint"),
            (Make("custom"), "registered no IChatClient"),
            (Make("none"), "Review:Provider is none"),
        })
        {
            var none = Assert.IsType<UnavailableReviewModel>(model);
            Assert.False(ReviewModels.IsConnected(model));
            Assert.Contains("no AI provider is configured", none.Reason); // Studio's hint keys off this wording
            Assert.Contains(why, none.Reason);
        }
        var ex = Assert.Throws<InvalidOperationException>(() => Make("gemini-direct", key: "k", model: "m"));
        Assert.Contains("openai-compatible", ex.Message);
    }

    [Fact]
    public async Task OpenAI_sends_a_bearer_key_and_JSON_mode_and_reads_the_score_and_usage()
    {
        var stub = new Capture(HttpStatusCode.OK, OpenAiReply(Reply));
        var model = ReviewModelFactory.Create(new ReviewModelOptions { Provider = "openai", ApiKey = "sk-o", Model = "gpt-test", SmallModel = "gpt-mini" }, new HttpClient(stub));
        var r = await model.ScoreAsync(Req());
        Assert.Equal(88, r.Score);
        Assert.Equal("https://api.openai.com/v1/chat/completions", stub.Last!.RequestUri!.ToString());
        Assert.Equal("Bearer sk-o", stub.Last.Headers.Authorization!.ToString());
        Assert.Equal("json_object", stub.Body!["response_format"]!["type"]!.ToString());
        Assert.Equal(2000, stub.Body["max_completion_tokens"]!.GetValue<int>());
        Assert.Equal(["system", "user"], stub.Body["messages"]!.AsArray().Select(m => m!["role"]!.ToString()));
        Assert.Equal(new ReviewUsage(200, 50, 800, 0), r.Usage); // cached prompt tokens counted once, as cache reads
        Assert.Equal("openai:gpt-test", r.Model);

        await model.ScoreAsync(Req(ModelTier.Small));
        Assert.Equal("gpt-mini", stub.Body!["model"]!.ToString());
    }

    [Fact]
    public async Task Azure_uses_the_api_key_header_and_compatible_servers_get_plain_requests()
    {
        var azure = new Capture(HttpStatusCode.OK, OpenAiReply(Reply));
        await ReviewModelFactory.Create(new ReviewModelOptions { Provider = "azure-openai", ApiKey = "az", Model = "dep", BaseUrl = "https://r.openai.azure.com/openai/v1/" },
            new HttpClient(azure)).ScoreAsync(Req());
        Assert.Equal("https://r.openai.azure.com/openai/v1/chat/completions", azure.Last!.RequestUri!.ToString());
        Assert.Equal("az", azure.Last.Headers.GetValues("api-key").Single());
        Assert.Null(azure.Last.Headers.Authorization);

        var local = new Capture(HttpStatusCode.OK, OpenAiReply("Here you go:\n```json\n" + Reply + "\n```"));
        var r = await ReviewModelFactory.Create(new ReviewModelOptions { Provider = "openai-compatible", Model = "llama3.3", BaseUrl = "http://localhost:11434/v1" },
            new HttpClient(local)).ScoreAsync(Req());
        Assert.Equal(88, r.Score);
        Assert.Null(local.Last!.Headers.Authorization);
        Assert.Null(local.Body!["response_format"]);
        Assert.Equal(2000, local.Body["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public async Task Provider_failures_and_cut_off_replies_become_unavailable_never_a_pass()
    {
        async Task<string> Fails(HttpStatusCode code, string body)
        {
            var m = ReviewModelFactory.Create(new ReviewModelOptions { Provider = "openai", ApiKey = "sk", Model = "gpt-test", MaxRetries = 0 }, new HttpClient(new Capture(code, body)));
            return (await Assert.ThrowsAsync<ReviewModelUnavailableException>(() => m.ScoreAsync(Req()))).Message;
        }
        Assert.Contains("rejected", await Fails(HttpStatusCode.Unauthorized, """{"error":{"message":"bad key"}}"""));
        Assert.Contains("overloaded or rate-limited", await Fails(HttpStatusCode.TooManyRequests, "{}"));
        Assert.Contains("cut off", await Fails(HttpStatusCode.OK, OpenAiReply("{\"score\":9", "length")));
        Assert.Contains("no text", await Fails(HttpStatusCode.OK, OpenAiReply("")));
        Assert.Contains("no JSON object", await Fails(HttpStatusCode.OK, OpenAiReply("I think it's fine.")));
    }

    private sealed class FakeChatClient(Func<ChatOptions?, ChatResponse> answer) : IChatClient
    {
        public List<ChatOptions?> Calls { get; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add(options);
            return Task.FromResult(answer(options));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake", null, "fake-model") : null;
        public void Dispose() { }
    }

    [Fact]
    public async Task A_host_registered_chat_client_is_used_as_is()
    {
        var client = new FakeChatClient(o => new ChatResponse(new ChatMessage(ChatRole.Assistant, Reply)));
        var model = ReviewModelFactory.Create(new ReviewModelOptions { Provider = "custom" }, new HttpClient(), client);
        Assert.Equal("custom:fake-model", model.Name);
        Assert.Equal(88, (await model.ScoreAsync(Req())).Score);
        Assert.Equal("fake-model", client.Calls.Single()!.ModelId);

        var broken = ReviewModelFactory.Create(new ReviewModelOptions { Provider = "custom", Model = "m" }, new HttpClient(),
            new FakeChatClient(_ => throw new InvalidOperationException("socket closed")));
        var ex = await Assert.ThrowsAsync<ReviewModelUnavailableException>(() => broken.ScoreAsync(Req()));
        Assert.Contains("socket closed", ex.Message);
    }

    [Fact]
    public async Task Claude_marks_the_system_prompt_for_caching_and_reports_cache_tokens()
    {
        var body = """{"model":"claude-sonnet-5-5","content":[{"type":"text","text":"__REPLY__"}],"stop_reason":"end_turn","usage":{"input_tokens":100,"output_tokens":40,"cache_read_input_tokens":900,"cache_creation_input_tokens":0}}"""
            .Replace("__REPLY__", Reply.Replace("\"", "\\\""));
        var stub = new Capture(HttpStatusCode.OK, body);
        var r = await ReviewModelFactory.Create(new ReviewModelOptions { ApiKey = "sk-a" }, new HttpClient(stub)).ScoreAsync(Req());
        Assert.Equal(88, r.Score);
        Assert.Equal("https://api.anthropic.com/v1/messages", stub.Last!.RequestUri!.ToString());
        Assert.Equal("ephemeral", stub.Body!["system"]![0]!["cache_control"]!["type"]!.ToString());
        Assert.Null(stub.Body["temperature"]);
        Assert.Equal(new ReviewUsage(100, 40, 900, 0), r.Usage);
    }
}
