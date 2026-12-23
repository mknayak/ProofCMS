using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProofCMS.Import;

/// <summary>
/// Signs in to an MCP server the way Claude does (MCP authorization: protected-resource metadata, the authorization server's
/// metadata, dynamic client registration, then the authorization code flow with PKCE on a loopback redirect). It opens the
/// browser for the person to sign in and returns an access token. Nothing is saved.
/// </summary>
public static partial class McpOAuth
{
    public static async Task<string> SignInAsync(HttpClient http, Uri resource, string? wwwAuthenticate, TextWriter log, CancellationToken ct)
    {
        // 1. Where the authorization server is.
        var prmUrl = wwwAuthenticate is not null && ResourceMetadata().Match(wwwAuthenticate) is { Success: true } m
            ? new Uri(m.Groups[1].Value)
            : new Uri(resource, "/.well-known/oauth-protected-resource" + resource.AbsolutePath.TrimEnd('/'));
        var prm = await GetJsonAsync(http, prmUrl, ct) ?? await GetJsonAsync(http, new Uri(resource, "/.well-known/oauth-protected-resource"), ct);
        var asUrl = prm?["authorization_servers"]?.AsArray().FirstOrDefault()?.ToString() is { } a ? new Uri(a) : new Uri(resource.GetLeftPart(UriPartial.Authority));
        var scopes = prm?["scopes_supported"] is JsonArray sc ? string.Join(' ', sc.Select(s => s?.ToString())) : null;

        // 2. Its endpoints.
        var path = asUrl.AbsolutePath.TrimEnd('/');
        var meta = await GetJsonAsync(http, new Uri(asUrl, "/.well-known/oauth-authorization-server" + path), ct)
                   ?? await GetJsonAsync(http, new Uri(asUrl, "/.well-known/openid-configuration" + path), ct)
                   ?? await GetJsonAsync(http, new Uri(asUrl.ToString().TrimEnd('/') + "/.well-known/openid-configuration"), ct)
                   ?? throw new InvalidOperationException($"Couldn't find the sign-in settings of {asUrl}. Pass --token instead.");
        var authorize = meta["authorization_endpoint"]?.ToString() ?? throw new InvalidOperationException("The server has no authorization endpoint.");
        var tokenUrl = meta["token_endpoint"]?.ToString() ?? throw new InvalidOperationException("The server has no token endpoint.");

        // 3. A loopback port for the redirect, and a client registration for it.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var redirect = $"http://127.0.0.1:{port}/callback";
        var register = meta["registration_endpoint"]?.ToString()
            ?? throw new InvalidOperationException("The server doesn't let new apps register (no registration endpoint). Pass --token instead.");
        var reg = new JsonObject
        {
            ["client_name"] = "ProofCMS importer",
            ["redirect_uris"] = new JsonArray(redirect),
            ["grant_types"] = new JsonArray("authorization_code"),
            ["response_types"] = new JsonArray("code"),
            ["token_endpoint_auth_method"] = "none",
        };
        using var regResponse = await http.PostAsync(register, new StringContent(reg.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        var regBody = JsonNode.Parse(await regResponse.Content.ReadAsStringAsync(ct)) as JsonObject;
        if (!regResponse.IsSuccessStatusCode || regBody?["client_id"]?.ToString() is not { } clientId)
            throw new InvalidOperationException($"Registering the importer with the server failed ({(int)regResponse.StatusCode}). Pass --token instead.");
        var clientSecret = regBody["client_secret"]?.ToString();

        // 4. The person signs in in their browser.
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var query = new List<string>
        {
            "response_type=code", $"client_id={E(clientId)}", $"redirect_uri={E(redirect)}", $"code_challenge={challenge}",
            "code_challenge_method=S256", $"state={state}", $"resource={E(resource.ToString())}",
        };
        if (!string.IsNullOrWhiteSpace(scopes)) query.Add($"scope={E(scopes)}");
        var url = authorize + (authorize.Contains('?') ? "&" : "?") + string.Join('&', query);
        log.WriteLine("Sign in to TechWayFit CMS in the browser window that opens. If none opens, go to:");
        log.WriteLine(url);
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) { /* the URL is printed */ }

        var (code, gotState) = await WaitForCodeAsync(listener, ct);
        if (gotState != state) throw new InvalidOperationException("The sign-in answer didn't match this request, so it was ignored.");

        // 5. The code becomes a token.
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId,
            ["code_verifier"] = verifier, ["resource"] = resource.ToString(),
        };
        if (clientSecret is not null) form["client_secret"] = clientSecret;
        using var tokenResponse = await http.PostAsync(tokenUrl, new FormUrlEncodedContent(form), ct);
        var tokenBody = JsonNode.Parse(await tokenResponse.Content.ReadAsStringAsync(ct)) as JsonObject;
        if (!tokenResponse.IsSuccessStatusCode || tokenBody?["access_token"]?.ToString() is not { } token)
            throw new InvalidOperationException($"Signing in failed at the token step ({(int)tokenResponse.StatusCode}).");
        log.WriteLine("Signed in.");
        return token;
    }

    private static async Task<(string Code, string? State)> WaitForCodeAsync(TcpListener listener, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = client.GetStream();
            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer, timeout.Token);
            var requestLine = Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
            var target = requestLine.Split(' ').Skip(1).FirstOrDefault() ?? "";
            var q = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "";
            var values = q.Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
            var ok = values.TryGetValue("code", out var code);
            var page = ok ? "Signed in. You can close this window and go back to the importer." : $"Sign-in didn't finish: {WebUtility.HtmlEncode(values.GetValueOrDefault("error_description") ?? values.GetValueOrDefault("error") ?? "no code")}";
            var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=\"utf-8\"><title>ProofCMS importer</title><p>{page}</p>");
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, timeout.Token);
            await stream.WriteAsync(body, timeout.Token);
            if (ok) return (code!, values.GetValueOrDefault("state"));
            if (values.ContainsKey("error")) throw new InvalidOperationException($"Sign-in was refused: {values.GetValueOrDefault("error_description") ?? values["error"]}");
        }
    }

    private static async Task<JsonObject?> GetJsonAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        try
        {
            using var r = await http.GetAsync(url, ct);
            return r.IsSuccessStatusCode ? JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)) as JsonObject : null;
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException) { return null; }
    }

    private static string E(string s) => Uri.EscapeDataString(s);

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [GeneratedRegex(@"resource_metadata=""([^""]+)""")]
    private static partial Regex ResourceMetadata();
}
