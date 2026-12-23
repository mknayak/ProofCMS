using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace ProofCMS.Import;

/// <summary>
/// A small MCP client over Streamable HTTP: initialize once, then call tools and read their JSON result. Enough to read
/// TechWayFit CMS; replies may come as JSON or as a server-sent event stream.
/// </summary>
public sealed class McpHttpClient(HttpClient http, Uri endpoint, IReadOnlyList<(string Name, string Value)> headers)
{
    private string? _session;
    private string? _token;

    /// <summary>Called once when the server asks for sign-in (401) and no token was given: returns an access token.</summary>
    public Func<string?, CancellationToken, Task<string>>? SignIn { get; init; }
    private int _id;
    private const string Protocol = "2025-06-18";

    public async Task InitializeAsync(CancellationToken ct)
    {
        await SendAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = Protocol,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "proofcms-import", ["version"] = "1.0.0" },
        }, ct);
        await SendAsync("notifications/initialized", null, ct, notification: true);
    }

    /// <summary>Calls a tool and returns its result as a JSON object (structuredContent, or the JSON in its text content).</summary>
    public async Task<JsonObject> CallAsync(string tool, JsonObject arguments, CancellationToken ct)
    {
        var result = await SendAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments }, ct)
            ?? throw new InvalidOperationException($"{tool} returned nothing.");
        var text = (result["content"] as JsonArray)?.OfType<JsonObject>().Where(c => c["type"]?.ToString() == "text").Select(c => c["text"]?.ToString()).FirstOrDefault();
        if (result["isError"]?.GetValue<bool>() == true) throw new InvalidOperationException($"{tool} failed: {text}");
        if (result["structuredContent"] is JsonObject structured) return structured;
        if (text is not null && JsonNode.Parse(text) is JsonObject parsed) return parsed;
        throw new InvalidOperationException($"{tool} didn't return a JSON object.");
    }

    private async Task<JsonObject?> SendAsync(string method, JsonObject? @params, CancellationToken ct, bool notification = false, bool retried = false)
    {
        // TechWayFit CMS limits how fast one client may call it: wait and try again when it says so.
        for (var attempt = 1; ; attempt++)
        {
            try { return await SendOnceAsync(method, @params, ct, notification, retried); }
            catch (TooManyRequests wait) when (attempt < 8)
            {
                await Task.Delay(wait.After ?? TimeSpan.FromSeconds(Math.Min(60, 5 * attempt)), ct);
            }
        }
    }

    private sealed class TooManyRequests(TimeSpan? after) : Exception("TechWayFit CMS asked the importer to slow down.")
    {
        public TimeSpan? After { get; } = after;
    }

    private async Task<JsonObject?> SendOnceAsync(string method, JsonObject? @params, CancellationToken ct, bool notification, bool retried)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        var id = notification ? (int?)null : ++_id;
        if (id is not null) message["id"] = id;
        if (@params is not null) message["params"] = @params.DeepClone();

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_session is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
        if (method != "initialize") request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Protocol);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        if (_token is not null) request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_token}");

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            throw new TooManyRequests(response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date is { } d ? d - DateTimeOffset.UtcNow : null));
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessions)) _session = sessions.FirstOrDefault() ?? _session;
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && SignIn is not null && !retried && _token is null)
        {
            var challenge = response.Headers.WwwAuthenticate.FirstOrDefault()?.ToString();
            _token = await SignIn(challenge, ct);
            return await SendAsync(method, @params, ct, notification, retried: true);
        }
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"TechWayFit CMS refused the request ({(int)response.StatusCode}). Check --token or --header, or sign in again.");
        response.EnsureSuccessStatusCode();
        if (notification) return null;

        var body = await response.Content.ReadAsStringAsync(ct);
        var reply = response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? FromEvents(body, id!.Value) : JsonNode.Parse(body) as JsonObject;
        if (reply is null) throw new InvalidOperationException($"No reply to {method}.");
        if (reply["error"] is JsonObject error) throw new InvalidOperationException($"{method} failed: {error["message"]}");
        return reply["result"] as JsonObject;
    }

    private static JsonObject? FromEvents(string body, int id)
    {
        foreach (var line in body.Split('\n'))
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            if (JsonNode.Parse(line[5..].Trim()) is JsonObject o && o["id"]?.ToString() == id.ToString(System.Globalization.CultureInfo.InvariantCulture)) return o;
        }
        return null;
    }
}
