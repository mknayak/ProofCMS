using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ProofCMS.MCP;

/// <summary>Which profile a tool class belongs to. Shared tools are listed for every signed-in role.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ToolProfileAttribute(params Role[] roles) : Attribute
{
    public IReadOnlyList<Role> Roles { get; } = roles;
}

/// <summary>
/// Narrows a shared tool (one whose class has no roles) to some role endpoints, e.g. /author/mcp.
/// Without it a shared tool is on every endpoint. The combined /mcp endpoint ignores it.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ShownOnAttribute(params Role[] endpoints) : Attribute
{
    public IReadOnlyList<Role> Endpoints { get; } = endpoints;
}

/// <summary>Maps tool names to the roles that see them and the role endpoints that list them. Built once from the tool classes.</summary>
public static class ToolCatalog
{
    private sealed record Entry(IReadOnlyList<Role> Roles, IReadOnlyList<Role>? ShownOn);

    private static readonly IReadOnlyDictionary<string, Entry> Entries = Build();

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<Role>> RolesByTool =
        Entries.ToDictionary(kv => kv.Key, kv => kv.Value.Roles);

    private static Dictionary<string, Entry> Build()
    {
        var map = new Dictionary<string, Entry>();
        foreach (var type in typeof(ToolCatalog).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<McpServerToolTypeAttribute>() is null) continue;
            var roles = type.GetCustomAttribute<ToolProfileAttribute>()?.Roles ?? [];
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (m.GetCustomAttribute<McpServerToolAttribute>()?.Name is string name)
                    map[name] = new(roles, m.GetCustomAttribute<ShownOnAttribute>()?.Endpoints);
        }
        return map;
    }

    /// <summary>A caller sees a tool if any of their roles (on any site) is in the tool's profile; empty profile = everyone.</summary>
    public static bool Visible(string toolName, IReadOnlySet<Role> roles) =>
        !RolesByTool.TryGetValue(toolName, out var need) || need.Count == 0 || need.Any(roles.Contains);

    /// <summary>Whether a role endpoint (e.g. /developer/mcp) lists the tool: its profile includes the role, or it is shared and not narrowed away.</summary>
    public static bool OnEndpoint(string toolName, Role endpoint)
    {
        if (!Entries.TryGetValue(toolName, out var e)) return false;
        if (e.Roles.Count > 0) return e.Roles.Contains(endpoint);
        return e.ShownOn is null || e.ShownOn.Contains(endpoint);
    }

    /// <summary>The tools a caller gets on an endpoint. Null endpoint = the combined /mcp endpoint.</summary>
    public static bool Listed(string toolName, McpEndpoint endpoint, IReadOnlySet<Role> roles) =>
        endpoint.Role is { } role ? roles.Contains(role) && OnEndpoint(toolName, role) : Visible(toolName, roles);

    public static IReadOnlyList<string> ToolsFor(McpEndpoint endpoint, IReadOnlySet<Role> roles) =>
        Entries.Keys.Where(t => Listed(t, endpoint, roles)).Order().ToList();

    /// <summary>
    /// Why a real tool is not available to this caller on this endpoint, with the fix; null when the tool is listed or does not exist.
    /// Used when a call names a tool the list filter removed, so the agent hears "needs the Author role" rather than "unknown tool".
    /// </summary>
    public static string? HiddenReason(string toolName, McpEndpoint endpoint, IReadOnlySet<Role> roles)
    {
        if (!Entries.TryGetValue(toolName, out var e) || Listed(toolName, endpoint, roles)) return null;
        if (e.Roles.Count > 0 && !e.Roles.Any(roles.Contains))
        {
            var need = string.Join(" or ", e.Roles.Select(r => r.ToString()));
            var article = e.Roles.Count == 1 ? McpEndpoint.Article(e.Roles[0]) + " " : "";
            return $"{toolName} is {article}{need} tool, and you are not {article}{need} on any site. " +
                   $"Fix: ask an Admin to add you to the {e.Roles[0]}s group (manage_users), or ask {article}{need} to make this change.";
        }
        var endpoints = McpEndpoint.Roles.Where(r => roles.Contains(r.Role!.Value) && OnEndpoint(toolName, r.Role.Value)).Select(r => r.Path);
        return $"{toolName} is not on {endpoint.Path}. Fix: connect to {string.Join(" or ", [McpEndpoint.All.Path, .. endpoints])} instead.";
    }
}

/// <summary>
/// Base for tool classes: thin by convention — check input, call one use case, format the reply.
/// Authorisation is enforced again inside every use case; hiding tools is for convenience, not security.
/// </summary>
public abstract class ToolBase(IHttpContextAccessor http, IStore store)
{
    public const string CallerKey = "proofcms.caller";
    public const string EndpointKey = "proofcms.endpoint";

    /// <summary>The endpoint this request came in on (/mcp, /author/mcp, ...).</summary>
    protected McpEndpoint Endpoint => http.HttpContext?.Items[EndpointKey] as McpEndpoint ?? McpEndpoint.All;

    protected CallerContext Caller =>
        http.HttpContext?.Items[CallerKey] as CallerContext ?? throw new McpException("Not signed in.");

    protected static WriteOptions Opts(bool dryRun, string? idempotencyKey) => new(dryRun, idempotencyKey);

    protected async Task<string> Read<T>(Func<CallerContext, Task<T>> run)
    {
        try { return Serialize(await run(Caller)); }
        catch (CmsException ex) { throw Error(ex); }
    }

    /// <summary>Runs a write with idempotency: the same key from the same user returns the first response.</summary>
    protected async Task<string> Write<T>(string action, bool dryRun, string? idempotencyKey, Func<CallerContext, WriteOptions, Task<T>> run)
    {
        var caller = Caller;
        if (!dryRun && !string.IsNullOrWhiteSpace(idempotencyKey))
        {
            await using var s = await store.OpenAsync();
            if (await s.Idempotency.GetAsync(caller.UserId, idempotencyKey) is string cached) return cached;
        }
        try
        {
            var json = Serialize(await run(caller, Opts(dryRun, idempotencyKey)));
            if (!dryRun && !string.IsNullOrWhiteSpace(idempotencyKey))
            {
                await using var s = await store.OpenAsync();
                await s.Idempotency.SaveAsync(caller.UserId, idempotencyKey, action, json);
                await s.CommitAsync();
            }
            return json;
        }
        catch (CmsException ex) { throw Error(ex); }
    }

    protected static JsonObject? Obj(JsonElement? e) =>
        e is null || e.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null
        : JsonNode.Parse(e.Value.GetRawText()) as JsonObject ?? throw new McpException("Expected a JSON object.");

    protected static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json.Options);

    /// <summary>Errors say how to fix the problem; McpException text reaches the client verbatim.</summary>
    private static McpException Error(CmsException ex)
    {
        var msg = $"{ex.Code}: {ex.Message}";
        if (ex.Fix is not null) msg += $"\nFix: {ex.Fix}";
        if (ex.Details.Count > 0) msg += "\n- " + string.Join("\n- ", ex.Details);
        return new McpException(msg);
    }
}
