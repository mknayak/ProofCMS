#pragma warning disable MCPEXP002 // McpServerRequestHandler: experimental in SDK 2.1; needed for the skills/list and skills/get methods.
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ProofCMS.Identity;
using Role = ProofCMS.Core.Role;

namespace ProofCMS.MCP.Skills;

/// <summary>
/// Serves skills on every MCP endpoint, scoped to the endpoint's role and the caller's roles, per the MCP Skills extension (SEP-2640):
/// capability io.modelcontextprotocol/skills, skills/list and skills/get, and each file as a skill:// resource.
/// Skills are also offered as MCP prompts (see PromptServer), for clients without skills support.
/// </summary>
public static class SkillServer
{
    public const string Extension = "io.modelcontextprotocol/skills";

    /// <summary>The endpoint and signed-in caller of the current MCP request (set by the auth middleware).</summary>
    public static (McpEndpoint Endpoint, CallerContext Caller) Current(IHttpContextAccessor http)
    {
        var ctx = http.HttpContext ?? throw new McpException("No HTTP request.");
        var caller = ctx.Items[ToolBase.CallerKey] as CallerContext ?? throw new McpException("Not signed in.");
        return (ctx.Items[ToolBase.EndpointKey] as McpEndpoint ?? McpEndpoint.All, caller);
    }

    public static void Configure(McpServerOptions o, IHttpContextAccessor http)
    {
        (McpEndpoint Endpoint, IReadOnlySet<Role> Roles) Scope()
        {
            var (endpoint, caller) = Current(http);
            return (endpoint, caller.AllRoles());
        }

        o.Capabilities ??= new();
        o.Capabilities.Extensions ??= new Dictionary<string, object>();
        o.Capabilities.Extensions[Extension] = new JsonObject();
        o.Capabilities.Resources ??= new();

        o.Handlers.ListResourcesHandler = (_, _) =>
        {
            var (endpoint, roles) = Scope();
            var list = SkillCatalog.For(endpoint, roles).SelectMany(s => s.Files.Select(f => new Resource
            {
                Uri = f.Uri,
                Name = f.Uri.EndsWith("/SKILL.md", StringComparison.Ordinal) ? s.Name : $"{s.Name}/{f.Uri[(f.Uri.LastIndexOf('/') + 1)..]}",
                Description = f.Uri == s.Uri ? s.Description : null,
                MimeType = f.MimeType,
                Size = f.Bytes.Length,
            })).ToList();
            return ValueTask.FromResult(new ListResourcesResult { Resources = list });
        };

        o.Handlers.ReadResourceHandler = (request, _) =>
        {
            var (endpoint, roles) = Scope();
            var uri = request.Params?.Uri ?? "";
            var file = SkillCatalog.File(endpoint, roles, uri)
                ?? throw new McpProtocolException($"Resource not found: {uri}. List resources or call skills/list on this endpoint.", McpErrorCode.InvalidParams);
            return ValueTask.FromResult(new ReadResourceResult
            {
                Contents = [new TextResourceContents { Uri = file.Uri, MimeType = file.MimeType, Text = file.Text }],
            });
        };

        o.RequestHandlers ??= [];
        o.RequestHandlers.Add(new McpServerRequestHandler
        {
            Method = "skills/list",
            Handler = (_, _) =>
            {
                var (endpoint, roles) = Scope();
                JsonNode result = new JsonObject { ["skills"] = new JsonArray(SkillCatalog.For(endpoint, roles).Select(s => (JsonNode)s.Entry()).ToArray()) };
                return ValueTask.FromResult(result);
            },
        });
        o.RequestHandlers.Add(new McpServerRequestHandler
        {
            Method = "skills/get",
            Handler = (request, _) =>
            {
                var (endpoint, roles) = Scope();
                var uri = request.Params?["uri"]?.GetValue<string>() ?? "";
                var skill = SkillCatalog.BySkillUri(endpoint, roles, uri)
                    ?? throw new McpProtocolException($"Not a skill on this endpoint: {uri}. Call skills/list.", McpErrorCode.InvalidParams);
                JsonNode result = new JsonObject { ["resultType"] = "complete", ["skill"] = skill.Entry() };
                return ValueTask.FromResult(result);
            },
        });
    }
}
