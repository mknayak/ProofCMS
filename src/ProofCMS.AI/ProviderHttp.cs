using System.Net;
using System.Text.Json.Nodes;
using ProofCMS.Services.Review;

namespace ProofCMS.AI;

/// <summary>Sends one provider request with retries on rate limits and overload, and turns failures into plain reasons.</summary>
internal static class ProviderHttp
{
    public static async Task<string> SendAsync(HttpClient http, Func<HttpRequestMessage> build, int maxRetries, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var msg = build();
            HttpResponseMessage res;
            try { res = await http.SendAsync(msg, ct); }
            catch (HttpRequestException ex) { throw new ReviewModelUnavailableException("couldn't reach the AI provider: " + ex.Message, ex); }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ReviewModelUnavailableException("the AI provider timed out", ex); }
            using (res)
            {
                var text = await res.Content.ReadAsStringAsync(ct);
                if (res.IsSuccessStatusCode) return text;
                var retryable = res.StatusCode is HttpStatusCode.TooManyRequests or (HttpStatusCode)529 || (int)res.StatusCode >= 500;
                if (retryable && attempt < maxRetries)
                {
                    var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * (attempt + 1));
                    await Task.Delay(wait > TimeSpan.FromSeconds(20) ? TimeSpan.FromSeconds(20) : wait, ct);
                    continue;
                }
                throw new ReviewModelUnavailableException(res.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "the review API key was rejected",
                    HttpStatusCode.TooManyRequests or (HttpStatusCode)529 => "the AI provider is overloaded or rate-limited",
                    _ => $"the AI provider answered {(int)res.StatusCode}: {ErrorMessage(text)}",
                });
            }
        }
    }

    public static JsonObject ParseObject(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject ?? throw new ReviewModelUnavailableException("the AI provider's reply was not a JSON object"); }
        catch (System.Text.Json.JsonException ex) { throw new ReviewModelUnavailableException("the AI provider's reply was not JSON", ex); }
    }

    public static long? Long(JsonNode? n) => long.TryParse(n?.ToString(), out var v) ? v : null;

    private static string ErrorMessage(string body)
    {
        string msg;
        try { msg = JsonNode.Parse(body)?["error"] is { } e ? (e is JsonObject o ? o["message"]?.ToString() : e.ToString()) ?? body : body; }
        catch { msg = body; }
        return msg.Length > 200 ? msg[..200] : msg;
    }
}
