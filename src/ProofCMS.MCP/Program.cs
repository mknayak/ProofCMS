using System.Data.Common;
using System.Text.Json;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Hosting;
using ProofCMS.Identity;
using ProofCMS.MCP;
using ProofCMS.MCP.Auth;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using ProofCMS.Repository.PostgreSql;
using ProofCMS.Services;
using ModelContextProtocol.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.UseLegacyLiteCmsSettings();
builder.Services.AddProofCms(builder.Configuration);
builder.Services.AddProofCmsAuth(builder.Configuration);
// Agent review also runs here so a local `dotnet run` gives results without the Worker (claims keep the two from doubling up).
if (!string.Equals(builder.Configuration["ProofCMS:Review:RunInMcpHost"], "false", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<ProofCMS.Hosting.ReviewWorker>();
builder.Services.AddHttpContextAccessor();
// Sign-in endpoints: 30 requests a minute per client address.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    // Public read-only MCP: 120 requests a minute per client address.
    o.AddPolicy("public", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    // Form submissions from published sites: 10 a minute per client address.
    o.AddPolicy("forms", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddSingleton(sp => new ProofCMS.Services.Public.PublicContent(sp.GetRequiredService<ProofCMS.Repository.IStore>(), sp.GetRequiredService<IPublishTarget>()));
builder.Services.AddSingleton<ProofCMS.Services.Public.PublicMcp>();
// Skills (SKILL.md workflows) on every MCP endpoint: skill:// resources, skills/list + skills/get.
// Prompts: the site's prompt templates plus the skills, for clients without skills support.
builder.Services.AddOptions<McpServerOptions>().Configure<IHttpContextAccessor>(ProofCMS.MCP.Skills.SkillServer.Configure);
builder.Services.AddOptions<McpServerOptions>().Configure<IHttpContextAccessor>(ProofCMS.MCP.Skills.PromptServer.Configure);
// MCP Apps: the form editor as a ui:// resource, after the skills so it wraps their resource handlers.
builder.Services.AddOptions<McpServerOptions>().Configure(ProofCMS.MCP.Apps.AppServer.Configure);

builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "proofcms", Version = "0.1.0" };
        // Replaced per request with the endpoint's own instructions (see McpEndpoint.Instructions).
        o.ServerInstructions = McpEndpoint.All.Instructions(new HashSet<Role>());
    })
    .WithHttpTransport(o =>
    {
        // Stateless: each request is independent; the tool list is filtered per caller's roles.
        o.Stateless = true;
        o.ConfigureSessionOptions = (http, mcp, _) =>
        {
            // Each endpoint (/mcp, /author/mcp, ...) lists only its tools, skills and instructions for the caller's roles.
            // A tool that isn't listed can't be called on that endpoint either.
            if (http.Items[ToolBase.CallerKey] is CallerContext caller)
            {
                var endpoint = http.Items[ToolBase.EndpointKey] as McpEndpoint ?? McpEndpoint.All;
                var roles = caller.AllRoles();
                if (mcp.ToolCollection is { } tools)
                    foreach (var tool in tools.ToList())
                        if (!ToolCatalog.Listed(tool.ProtocolTool.Name, endpoint, roles)) tools.Remove(tool);
                mcp.ServerInstructions = endpoint.Instructions(roles);
            }
            return Task.CompletedTask;
        };
    })
    .WithToolsFromAssembly()
    .WithRequestFilters(f => f.AddCallToolFilter(next => async (request, ct) =>
    {
        // A tool the list filter removed for this caller: the SDK would only say "Unknown tool". Say why and how to fix it.
        if (request.MatchedPrimitive is null && request.Params?.Name is { } name
            && request.Services?.GetService<IHttpContextAccessor>()?.HttpContext is { } http
            && http.Items[ToolBase.CallerKey] is CallerContext caller
            && ToolCatalog.HiddenReason(name, http.Items[ToolBase.EndpointKey] as McpEndpoint ?? McpEndpoint.All, caller.AllRoles()) is { } reason)
            throw new ModelContextProtocol.McpProtocolException(reason, ModelContextProtocol.McpErrorCode.InvalidParams);
        // The SDK reports a missing or malformed argument only as "An error occurred invoking 'x'".
        // Pass the reason through so the agent can correct its call.
        try { return await next(request, ct); }
        catch (ArgumentException ex) when (ex.ParamName == "arguments" || ex is ArgumentNullException)
        {
            var msg = ex.Message.Replace(" (Parameter 'arguments')", "");
            return new ModelContextProtocol.Protocol.CallToolResult
            {
                IsError = true,
                Content = [new ModelContextProtocol.Protocol.TextContentBlock { Text = $"Invalid arguments for '{request.Params?.Name}': {msg} Check the tool's input schema." }],
            };
        }
    }));

var app = builder.Build();
app.UseProofCmsAuth();

// ---- CLI: migrate / bootstrap, then exit.
if (args.Length > 0 && args[0] is "migrate" or "bootstrap" or "invite")
{
    var applied = await Migrator.MigrateAsync(app.Services.GetRequiredService<DbDataSource>());
    Console.WriteLine(applied.Count == 0 ? "Database is up to date." : $"Applied: {string.Join(", ", applied)}");
    if (args[0] == "bootstrap")
    {
        string Arg(string name, string fallback) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? fallback;
        var result = await new Bootstrap(app.Services.GetRequiredService<CmsContext>())
            .RunAsync(Arg("--email", "admin@localhost"), Arg("--name", "Admin"), args.Contains("--seed-demo"));
        foreach (var line in result.Log) Console.WriteLine(line);
        if (result.AdminToken is not null)
            Console.WriteLine($"\nAdmin API key (development, shown once):\n  {result.AdminToken}\nUse it as: Authorization: Bearer <key>");
        if (result.Log.Any(l => l.Contains("enrolment link", StringComparison.Ordinal)))
            Console.WriteLine("\nWithout SMTP configured, the enrolment link is in the log line above (EMAIL ...). Open it to set up a passkey or authenticator app.");
        else
            Console.WriteLine("\nNothing new to set up. To send someone a fresh enrolment link: invite --email <address>.");
    }
    if (args[0] == "invite")
    {
        // Sends (or, without SMTP, logs) a fresh enrolment link: for existing users who have no passkey or authenticator yet.
        var email = args.SkipWhile(a => a != "--email").Skip(1).FirstOrDefault() ?? throw new ArgumentException("Pass --email you@example.com");
        ProofCMS.Core.User? user;
        await using (var s = await app.Services.GetRequiredService<ProofCMS.Repository.IStore>().OpenAsync())
            user = await s.Identity.GetUserByEmailAsync(email) ?? throw new ArgumentException($"No user {email}.");
        await app.Services.GetRequiredService<ProofCMS.Services.Auth.Enrolment>().SendInviteAsync(user.Id, null);
        Console.WriteLine($"Sent {email} an enrolment link (without SMTP it is in the EMAIL log line above).");
    }
    return;
}

if (app.Configuration.GetValue("ProofCMS:MigrateOnStart", true))
    await Migrator.MigrateAsync(app.Services.GetRequiredService<DbDataSource>());
await ProofCMS.Services.Prompts.PromptCatalog.EnsureBuiltInsAsync(app.Services.GetRequiredService<ProofCMS.Repository.IStore>());
if (!await app.Services.GetRequiredService<ProofCMS.Search.HybridSearchService>().SemanticEnabledAsync())
    app.Logger.LogWarning("Semantic search is off: needs the pgvector extension and model files (scripts/download-model.sh). Keyword search works.");

app.UseRateLimiter();

// Sign-in pages can't be framed (protects the consent page from clickjacking).
app.Use(async (http, next) =>
{
    var p = http.Request.Path;
    if (p.StartsWithSegments("/oauth") || p.StartsWithSegments("/login") || p.StartsWithSegments("/enrol") || p.StartsWithSegments("/account") || p.StartsWithSegments("/step-up"))
    {
        http.Response.Headers.XFrameOptions = "DENY";
        http.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'; form-action 'self' http: https:; base-uri 'none'";
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
    await next();
});

// ---- Authentication for /mcp and the role endpoints (/author/mcp, ...): OAuth access token (people) or service key (CI/Worker) → caller.
// Every tool call re-checks permissions server-side.
var authOptions = app.Services.GetRequiredService<ProofCMS.Services.Auth.AuthOptions>();
app.Use(async (http, next) =>
{
    if (McpEndpoint.ForPath(http.Request.Path) is not { } endpoint) { await next(); return; }
    http.Items[ToolBase.EndpointKey] = endpoint;
    var resourceMetadata = authOptions.Url("/.well-known/oauth-protected-resource" + endpoint.Path);
    var header = http.Request.Headers.Authorization.ToString();
    var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : null;
    var agent = http.Request.Headers["X-ProofCMS-Agent"].FirstOrDefault() ?? http.Request.Headers.UserAgent.FirstOrDefault();
    try
    {
        var caller = await http.RequestServices.GetRequiredService<Authenticator>()
            .AuthenticateAsync(token, agent?.Length > 120 ? agent[..120] : agent, http.RequestAborted);
        http.Items[ToolBase.CallerKey] = caller;
        if (endpoint.Role is { } role && !caller.AllRoles().Contains(role))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            await http.Response.WriteAsJsonAsync(new
            {
                error = $"{endpoint.Path} is for the {role} role, and you are not {McpEndpoint.Article(role)} {role} on any site.",
                fix = $"Connect to {McpEndpoint.All.Path} (everything your roles allow), or ask an Admin to add you to the {role}s group.",
            });
            return;
        }
    }
    catch (CmsException ex) when (ex.Code == ErrorCode.Unauthenticated)
    {
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        http.Response.Headers.WWWAuthenticate = $"Bearer realm=\"proofcms\", resource_metadata=\"{resourceMetadata}\"";
        await http.Response.WriteAsJsonAsync(new { error = ex.Message, fix = ex.Fix });
        return;
    }
    await next();
});

foreach (var endpoint in McpEndpoint.Every) app.MapMcp(endpoint.Path);
app.MapProofCmsAuth();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
// The public keys that sign proof records, so anyone can check an exported record without trusting this server.
app.MapGet("/.well-known/proofcms-proof-keys", async (CmsContext ctx, HttpResponse res, CancellationToken ct) =>
{
    res.Headers.AccessControlAllowOrigin = "*";
    res.Headers.CacheControl = "public, max-age=300";
    var keys = await new ProofCMS.Services.Proof.ProofPublicKeys(ctx).ExecuteAsync(ct);
    return Results.Json(new { format = ProofCMS.Services.Proof.ProofFormat.Name, keys });
});

// ---- Signed previews (noindex, 30-minute links from get_preview).
// With ?pick=1 (Studio's canvas) the page gets a small script: hovering outlines a block, clicking posts its id to the parent frame
// so the author can point at it in chat. Nothing is written; the published HTML never carries this script.
// With ?theme= (from manage_themes action=preview) the page renders in that theme version instead of the site's active one.
app.MapGet("/preview/{versionId}", async (string versionId, long exp, string sig, int? pick, string? theme, CmsContext ctx, HttpResponse res, CancellationToken ct) =>
{
    var valid = theme is null
        ? ctx.Preview.Verify(versionId, exp, sig, ctx.Clock.UtcNow)
        : ctx.Preview.VerifyThemePreview(versionId, theme, exp, sig, ctx.Clock.UtcNow);
    if (!valid) return Results.Text("Preview link is invalid or expired. Ask for a new one with get_preview.", statusCode: 403);
    var render = await new GetPreview(ctx).RenderAsync(versionId, ct, theme);
    if (render is null) return Results.NotFound();
    res.Headers["X-Robots-Tag"] = "noindex, nofollow";
    res.Headers.CacheControl = "no-store";
    var html = render.Html;
    if (pick == 1)
    {
        var at = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        html = at >= 0 ? html.Insert(at, PreviewPicker.Script) : html + PreviewPicker.Script;
    }
    return Results.Content(html, "text/html; charset=utf-8");
});

// Draft JSON for external channels' preview renderers (signed, so it is safe to allow any origin).
app.MapGet("/preview/{versionId}/json", async (string versionId, long exp, string sig, CmsContext ctx, HttpResponse res, CancellationToken ct) =>
{
    if (!ctx.Preview.Verify(versionId, exp, sig, ctx.Clock.UtcNow)) return Results.Json(new { error = "Preview link is invalid or expired." }, statusCode: 403);
    var render = await new GetPreview(ctx).RenderAsync(versionId, ct);
    if (render is null) return Results.NotFound();
    res.Headers["X-Robots-Tag"] = "noindex, nofollow";
    res.Headers.CacheControl = "no-store";
    res.Headers.AccessControlAllowOrigin = "*";
    return Results.Json(render.Page, Json.Options);
});

// Uploaded originals for previews (signed like the preview link, so drafts' files aren't public).
app.MapGet("/media/{site}/{file}", async (string site, string file, long exp, string sig, CmsContext ctx, HttpResponse res, CancellationToken ct) =>
{
    if (!ctx.Preview.VerifyMedia(site, file, exp, sig, ctx.Clock.UtcNow)) return Results.Text("Media link is invalid or expired.", statusCode: 403);
    if (ctx.Media is null || await ctx.Media.ReadOriginalAsync(site, file, ct) is not { } bytes) return Results.NotFound();
    res.Headers["X-Robots-Tag"] = "noindex, nofollow";
    res.Headers["X-Content-Type-Options"] = "nosniff";
    res.Headers.CacheControl = "private, max-age=1800";
    return Results.Bytes(bytes, MediaTypes.ContentTypeOf(file));
});

// Theme assets for previews (signed per theme, with the signature in the path so a stylesheet's relative url() links still resolve).
app.MapGet("/theme-assets/{themeId}/{exp:long}/{sig}/{**path}", async (string themeId, long exp, string sig, string path, CmsContext ctx, HttpResponse res, CancellationToken ct) =>
{
    if (!ctx.Preview.VerifyThemeAsset(themeId, exp, sig, ctx.Clock.UtcNow)) return Results.Text("Theme asset link is invalid or expired.", statusCode: 403);
    if (await new ProofCMS.Services.Themes.ManageThemes(ctx).AssetAsync(themeId, path, ct) is not { } asset) return Results.NotFound();
    res.Headers["X-Robots-Tag"] = "noindex, nofollow";
    res.Headers["X-Content-Type-Options"] = "nosniff";
    res.Headers.CacheControl = "private, max-age=1800";
    return Results.Bytes(asset.Bytes, asset.ContentType);
});

// ---- Development delivery plane. In production a CDN serves the published store directly.
var target = app.Services.GetRequiredService<IPublishTarget>();
async Task<Manifest?> LiveManifest(string site, CancellationToken ct) =>
    await app.Services.GetRequiredService<PublishCompiler>().ReadLiveManifestAsync(site, ct);

app.MapGet("/delivery/{site}/page", async (string site, string url, string? locale, CancellationToken ct) =>
{
    var manifest = await LiveManifest(site, ct);
    if (manifest is null) return Results.NotFound(new { error = "Site has not been published." });
    var path = Paths.NormalizeUrl(url);
    var loc = locale ?? manifest.Routes.Keys.FirstOrDefault() ?? "en";
    if (manifest.Routes.TryGetValue(loc, out var routes) && routes.TryGetValue(path, out var entry))
    {
        var bytes = await target.ReadAsync(Keys.Object(site, entry.Hash), ct);
        return bytes is null ? Results.NotFound() : Results.Bytes(bytes, "application/json", entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{entry.Hash}\""));
    }
    var redirect = manifest.Redirects.FirstOrDefault(r => r.From == path);
    return redirect is null ? Results.NotFound() : Results.Json(new { redirect = redirect.To, status = redirect.Status }, statusCode: redirect.Status);
});

app.MapGet("/delivery/{site}/items/{itemId}", async (string site, string itemId, CancellationToken ct) =>
{
    var manifest = await LiveManifest(site, ct);
    if (manifest is null || !manifest.Items.TryGetValue(itemId, out var hash)) return Results.NotFound();
    var bytes = await target.ReadAsync(Keys.Object(site, hash), ct);
    return bytes is null ? Results.NotFound() : Results.Bytes(bytes, "application/json");
});

app.MapGet("/delivery/{site}/manifest", async (string site, CancellationToken ct) =>
    await LiveManifest(site, ct) is { } m ? Results.Json(m, Json.Options) : Results.NotFound());

app.MapGet("/delivery/{site}/sitemap.xml", async (string site, CancellationToken ct) =>
    await target.ReadAsync(Keys.Sitemap(site), ct) is { } b ? Results.Bytes(b, "application/xml") : Results.NotFound());

// ---- Public read-only MCP over published content, no sign-in: /public/mcp/{site} (Streamable HTTP, JSON responses).
app.MapPost("/public/mcp/{site}", async (string site, HttpContext http, ProofCMS.Services.Public.PublicMcp mcp) =>
{
    http.Response.Headers.AccessControlAllowOrigin = "*";
    System.Text.Json.Nodes.JsonNode? body;
    try { body = await System.Text.Json.Nodes.JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted); }
    catch (JsonException) { return Results.Json(new { jsonrpc = "2.0", id = (object?)null, error = new { code = -32700, message = "Parse error" } }, statusCode: 400); }
    if (body is System.Text.Json.Nodes.JsonArray batch)
    {
        var replies = new System.Text.Json.Nodes.JsonArray();
        foreach (var r in batch.OfType<System.Text.Json.Nodes.JsonObject>().Take(20))
            if (await mcp.HandleAsync(site, r, http.RequestAborted) is { } reply) replies.Add(reply);
        return replies.Count == 0 ? Results.Accepted() : Results.Text(replies.ToJsonString(), "application/json");
    }
    if (body is not System.Text.Json.Nodes.JsonObject req) return Results.Json(new { jsonrpc = "2.0", id = (object?)null, error = new { code = -32600, message = "Invalid request" } }, statusCode: 400);
    var res = await mcp.HandleAsync(site, req, http.RequestAborted);
    return res is null ? Results.Accepted() : Results.Text(res.ToJsonString(), "application/json");
}).RequireRateLimiting("public");
app.MapGet("/public/mcp/{site}", (HttpResponse r) => { r.Headers.Allow = "POST"; return Results.StatusCode(405); });
app.MapDelete("/public/mcp/{site}", (HttpResponse r) => { r.Headers.Allow = "POST"; return Results.StatusCode(405); });
app.MapMethods("/public/mcp/{site}", ["OPTIONS"], (HttpResponse r) =>
{
    r.Headers.AccessControlAllowOrigin = "*";
    r.Headers.AccessControlAllowMethods = "POST";
    r.Headers.AccessControlAllowHeaders = "content-type, mcp-protocol-version, mcp-session-id, accept";
    return Results.NoContent();
});

// ---- Form submissions from published (static) sites, no sign-in. Shared Form items post to /forms/{site}/{item};
// inline Form blocks to /forms/{site}/{page item}/{block}. Answers are checked against the live form, stored and sent to webhooks.
// Browsers with JavaScript get JSON (a simple CORS request: no credentials, so any origin may send); without it, a small HTML page.
async Task<IResult> SubmitFormAsync(HttpContext http, string site, string item, string? block)
{
    http.Response.Headers.AccessControlAllowOrigin = "*";
    http.Response.Headers.CacheControl = "no-store";
    if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 64 * 1024;
    var wantsJson = http.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
    var referer = http.Request.Headers.Referer.ToString();
    IResult Reply(ProofCMS.Services.Submissions.SubmitFormResult r, int status)
    {
        if (wantsJson) return Results.Json(new { ok = r.Ok, message = r.Message, problems = r.Problems }, statusCode: status);
        var back = Uri.TryCreate(referer, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? u.ToString() : null;
        var list = r.Problems.Count == 0 ? "" : "<ul>" + string.Concat(r.Problems.Select(p => $"<li>{System.Net.WebUtility.HtmlEncode(p)}</li>")) + "</ul>";
        var html = $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                   $"<meta name=\"robots\" content=\"noindex\"><title>{(r.Ok ? "Sent" : "Not sent")}</title></head>" +
                   $"<body style=\"font:17px/1.6 system-ui,sans-serif;max-width:560px;margin:48px auto;padding:0 16px\"><p>{System.Net.WebUtility.HtmlEncode(r.Message)}</p>{list}" +
                   (back is null ? "" : $"<p><a href=\"{System.Net.WebUtility.HtmlEncode(back)}\">Back to the page</a></p>") + "</body></html>";
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
    if (!http.Request.HasFormContentType)
        return Reply(new(false, "Send the form as application/x-www-form-urlencoded or multipart/form-data.", []), 415);
    Microsoft.AspNetCore.Http.IFormCollection form;
    try { form = await http.Request.ReadFormAsync(http.RequestAborted); }
    catch (Exception e) when (e is InvalidDataException or BadHttpRequestException or IOException) { return Results.StatusCode(413); }
    var values = form.Take(100).ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.Ordinal);
    var result = await new ProofCMS.Services.Submissions.SubmitForm(http.RequestServices.GetRequiredService<CmsContext>())
        .ExecuteAsync(new(site, item, block, values, referer), http.RequestAborted);
    return Reply(result, result.Ok ? 200 : result.NotFound ? 404 : 422);
}
app.MapPost("/forms/{site}/{item}", (HttpContext http, string site, string item) => SubmitFormAsync(http, site, item, null)).RequireRateLimiting("forms").DisableAntiforgery();
app.MapPost("/forms/{site}/{item}/{block}", (HttpContext http, string site, string item, string block) => SubmitFormAsync(http, site, item, block)).RequireRateLimiting("forms").DisableAntiforgery();

// ---- Quiz checks from published (static) sites, no sign-in: the learning package's quiz pages post the reader's picks here and get
// back which were right, the right options and the explanations, which the page itself doesn't carry. Nothing is stored.
async Task<IResult> CheckQuizAsync(HttpContext http, string site, string item)
{
    http.Response.Headers.AccessControlAllowOrigin = "*";
    http.Response.Headers.CacheControl = "no-store";
    if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 16 * 1024;
    if (!http.Request.HasFormContentType) return Results.Json(new { ok = false, message = "Send the answers as application/x-www-form-urlencoded." }, statusCode: 415);
    Microsoft.AspNetCore.Http.IFormCollection form;
    try { form = await http.Request.ReadFormAsync(http.RequestAborted); }
    catch (Exception e) when (e is InvalidDataException or BadHttpRequestException or IOException) { return Results.StatusCode(413); }
    var values = form.Take(ProofCMS.Services.Learning.CheckQuiz.MaxQuestions + 10).ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.Ordinal);
    var r = await new ProofCMS.Services.Learning.CheckQuiz(http.RequestServices.GetRequiredService<CmsContext>())
        .ExecuteAsync(new(site, item, values), http.RequestAborted);
    if (http.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
        return Results.Json(new
        {
            ok = !r.NotFound, message = r.Message, right = r.Right, total = r.Total,
            marks = r.Marks.Select(m => new { number = m.Number, picked = m.Picked, answer = m.Answer, correct = m.Correct, explanation = m.Explanation }),
        }, statusCode: r.NotFound ? 404 : 200);
    // Without JavaScript: a small page with the score and each question's result.
    var referer = http.Request.Headers.Referer.ToString();
    var back = Uri.TryCreate(referer, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? u.ToString() : null;
    Func<string?, string> enc = System.Net.WebUtility.HtmlEncode;
    var list = r.Marks.Count == 0 ? "" : "<ol>" + string.Concat(r.Marks.Select(m =>
        $"<li>{(m.Correct ? "Right" : m.Picked is null ? $"Not answered: the answer is option {m.Answer + 1}" : $"Not quite: the answer is option {m.Answer + 1}")}" +
        (m.Explanation is null ? "" : $". {enc(m.Explanation)}") + "</li>")) + "</ol>";
    var html = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
               $"<meta name=\"robots\" content=\"noindex\"><title>Your answers</title></head><body style=\"font:17px/1.6 system-ui,sans-serif;max-width:640px;margin:48px auto;padding:0 16px\"><p>{enc(r.Message)}</p>{list}" +
               (back is null ? "" : $"<p><a href=\"{enc(back)}\">Back to the quiz</a></p>") + "</body></html>";
    return Results.Content(html, "text/html; charset=utf-8", statusCode: r.NotFound ? 404 : 200);
}
app.MapPost("/quiz/{site}/{item}", (HttpContext http, string site, string item) => CheckQuizAsync(http, site, item)).RequireRateLimiting("forms").DisableAntiforgery();

// llms.txt for AI assistants (published content only).
foreach (var (route, key) in new (string, Func<string, string>)[] { ("llms.txt", Keys.LlmsTxt), ("llms-full.txt", Keys.LlmsFullTxt) })
{
    app.MapGet($"/sites/{{site}}/{route}", async (string site, CancellationToken ct) =>
        await target.ReadAsync(key(site), ct) is { } b ? Results.Bytes(b, "text/plain; charset=utf-8") : Results.NotFound());
    app.MapGet($"/delivery/{{site}}/{route}", async (string site, CancellationToken ct) =>
        await target.ReadAsync(key(site), ct) is { } b ? Results.Bytes(b, "text/plain; charset=utf-8") : Results.NotFound());
}

// Published media (in production the CDN serves {site}/html/_media/ at /_media/).
app.MapGet("/sites/{site}/_media/{file}", async (string site, string file, HttpResponse res, CancellationToken ct) =>
{
    if (!MediaLibrary.IsValidFile(file) || await target.ReadAsync(Keys.Media(site, file), ct) is not { } bytes) return Results.NotFound();
    res.Headers["X-Content-Type-Options"] = "nosniff";
    res.Headers.CacheControl = "public, max-age=31536000, immutable";
    return Results.Bytes(bytes, MediaTypes.ContentTypeOf(file));
});

// Published theme assets (in production the CDN serves {site}/html/assets/theme/ at /assets/theme/). The hash in the path changes
// whenever the theme's files do, so they can be cached for good.
app.MapGet("/sites/{site}/assets/theme/{name}/{hash}/{**file}", async (string site, string name, string hash, string file, HttpResponse res, CancellationToken ct) =>
{
    if (!ThemeFiles.IsAssetPath(file) || await target.ReadAsync(Keys.ThemeAsset(site, name, hash, file), ct) is not { } bytes) return Results.NotFound();
    res.Headers["X-Content-Type-Options"] = "nosniff";
    res.Headers.CacheControl = "public, max-age=31536000, immutable";
    return Results.Bytes(bytes, ThemeFiles.ContentType(file));
});

// Built-in web renderer output, with the site's redirects applied.
app.MapGet("/sites/{site}/{**path}", async (string site, string? path, CancellationToken ct) =>
{
    var url = Paths.NormalizeUrl(path ?? "/");
    var html = await target.ReadAsync(Keys.Html(site, url), ct);
    if (html is not null) return Results.Bytes(html, "text/html; charset=utf-8");
    var manifest = await LiveManifest(site, ct);
    var redirect = manifest?.Redirects.FirstOrDefault(r => r.From == url);
    if (redirect is null) return Results.NotFound();
    // A site path stays under this host's /sites/{site}; an https target (settings.redirects) goes as is.
    var to = redirect.To.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? redirect.To : $"/sites/{site}{redirect.To}";
    return Results.Redirect(to, permanent: redirect.Status is 301 or 308, preserveMethod: redirect.Status is 307 or 308);
});

app.Run();

static class PreviewPicker
{
    public const string Script = """
<style>[data-block],[data-include]{cursor:pointer}.lc-pick-hover{outline:2px dashed #e4002b!important;outline-offset:-2px}.lc-pick-on{outline:2px solid #e4002b!important;outline-offset:-2px}
#lc-pick-tag{position:absolute;z-index:2147483647;pointer-events:none;background:#111;color:#fff;font:600 12px/1.6 system-ui,sans-serif;padding:1px 8px;border-radius:0 0 4px 0;display:none}</style>
<script>(function(){
  var last=null,tag=document.createElement('div');tag.id='lc-pick-tag';
  function blk(e){return e.target&&e.target.closest?e.target.closest('[data-block],[data-include]'):null}
  function typeOf(b){return (b.className.match(/\blc-(?!block\b|pick)([a-z0-9_-]+)/)||[])[1]||''}
  function name(b){var t=typeOf(b).replace(/[-_]+/g,' ');t=t?t.charAt(0).toUpperCase()+t.slice(1):'Block';return (b.hasAttribute('data-include')?'Shared: ':'')+t+' \u00b7 click to change'}
  document.addEventListener('mouseover',function(e){var b=blk(e);if(last&&last!==b)last.classList.remove('lc-pick-hover');
    if(!b){tag.style.display='none';return}b.classList.add('lc-pick-hover');last=b;
    if(!tag.parentNode)document.body.appendChild(tag);var r=b.getBoundingClientRect();tag.textContent=name(b);
    tag.style.left=(r.left+window.scrollX)+'px';tag.style.top=(r.top+window.scrollY)+'px';tag.style.display='block'});
  document.addEventListener('click',function(e){var b=blk(e);if(!b)return;e.preventDefault();e.stopPropagation();
    document.querySelectorAll('.lc-pick-on').forEach(function(x){x.classList.remove('lc-pick-on')});b.classList.add('lc-pick-on');
    var type=typeOf(b);
    var text=(b.innerText||'').replace(/\s+/g,' ').trim().slice(0,80);
    parent.postMessage({source:'proofcms-preview',kind:'block',block:b.getAttribute('data-block'),include:b.getAttribute('data-include'),type:type,text:text},'*')},true);
  // Studio reloads the preview after each save: it keeps where the author had scrolled to, and can bring the block being edited into view.
  var st=null;window.addEventListener('scroll',function(){clearTimeout(st);st=setTimeout(function(){parent.postMessage({source:'proofcms-preview',kind:'scroll',y:window.scrollY},'*')},150)},{passive:true});
  window.addEventListener('message',function(e){if(e.source!==parent||!e.data||e.data.source!=='proofcms-studio')return;
    if(e.data.kind==='scroll'&&typeof e.data.y==='number')window.scrollTo(0,e.data.y);
    if(e.data.kind==='focus'&&typeof e.data.block==='string'){var b=null;document.querySelectorAll('[data-block]').forEach(function(x){if(x.getAttribute('data-block')===e.data.block)b=x});
      if(b){document.querySelectorAll('.lc-pick-on').forEach(function(x){x.classList.remove('lc-pick-on')});b.classList.add('lc-pick-on');b.scrollIntoView({block:'center'})}}});
  parent.postMessage({source:'proofcms-preview',kind:'ready'},'*');
})();</script>
""";
}
