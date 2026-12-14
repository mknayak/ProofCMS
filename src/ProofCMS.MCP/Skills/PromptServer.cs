using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ProofCMS.Core;
using ProofCMS.Services;
using ProofCMS.Services.Prompts;

namespace ProofCMS.MCP.Skills;

/// <summary>
/// MCP prompts on every endpoint, scoped like the tools:
/// <list type="bullet">
/// <item>Prompt templates (built-in by key, a site's own as "{site}.{key}"), filled from their {placeholders} as arguments. Replaces the
/// list_prompt_templates / use_prompt_template tools; using one still counts the use (counter only).</item>
/// <item>Skills, for clients without the skills extension: the SKILL.md body as the prompt, plus an optional request.</item>
/// </list>
/// _meta carries proofcms/kind (template|skill), and for templates proofcms/id, proofcms/key, proofcms/site, proofcms/starter and proofcms/roles (Studio's buttons).
/// </summary>
public static class PromptServer
{
    public static void Configure(McpServerOptions o, IHttpContextAccessor http)
    {
        o.Capabilities ??= new();
        o.Capabilities.Prompts ??= new();

        CmsContext Cms() => http.HttpContext!.RequestServices.GetRequiredService<CmsContext>();

        o.Handlers.ListPromptsHandler = async (_, ct) =>
        {
            var (endpoint, caller) = SkillServer.Current(http);
            var prompts = new List<Prompt>();
            var templates = await Run(() => new ListPromptMenu(Cms()).ExecuteAsync(caller, endpoint.Role, ct));
            foreach (var t in templates)
                prompts.Add(new Prompt
                {
                    Name = t.Name,
                    Title = t.Prompt.Title,
                    Description = t.Prompt.Body,
                    Arguments = t.Prompt.Placeholders.Select(p => new PromptArgument
                    {
                        Name = p,
                        Description = p == "site" ? "Site key, e.g. 'demo'." : $"Fills {{{p}}} in the prompt.",
                        Required = false,
                    }).ToList(),
                    Meta = new JsonObject
                    {
                        ["proofcms/kind"] = "template",
                        ["proofcms/id"] = t.Prompt.Id,
                        ["proofcms/key"] = t.Prompt.Key,
                        ["proofcms/site"] = t.Site,
                        ["proofcms/starter"] = t.Prompt.Starter,
                        ["proofcms/roles"] = new JsonArray(t.Prompt.Roles.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
                    },
                });
            var taken = prompts.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var s in SkillCatalog.For(endpoint, caller.AllRoles()).Where(s => !taken.Contains(s.Name)))
                prompts.Add(new Prompt
                {
                    Name = s.Name,
                    Description = s.Description,
                    Arguments = [new PromptArgument { Name = "request", Description = "What you want to do, in your own words (optional).", Required = false }],
                    Meta = new JsonObject { ["proofcms/kind"] = "skill", ["proofcms/uri"] = s.Uri },
                });
            return new ListPromptsResult { Prompts = prompts };
        };

        o.Handlers.GetPromptHandler = async (request, ct) =>
        {
            var (endpoint, caller) = SkillServer.Current(http);
            var name = request.Params?.Name ?? "";
            var args = (request.Params?.Arguments ?? new Dictionary<string, JsonElement>())
                .Where(kv => kv.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(kv => kv.Key, kv => kv.Value.GetString() ?? "", StringComparer.Ordinal);

            var templates = await Run(() => new ListPromptMenu(Cms()).ExecuteAsync(caller, endpoint.Role, ct));
            if (templates.FirstOrDefault(t => t.Name == name) is { } template)
            {
                if (template.Site is not null && !args.ContainsKey("site")) args["site"] = template.Site;
                var used = await Run(() => new UsePromptTemplate(Cms()).ExecuteAsync(caller, template.Prompt.Id, args, ct));
                return new GetPromptResult
                {
                    Description = used.Title,
                    Messages = [new PromptMessage { Role = ModelContextProtocol.Protocol.Role.User, Content = new TextContentBlock { Text = used.Text } }],
                };
            }

            var skill = SkillCatalog.For(endpoint, caller.AllRoles()).FirstOrDefault(s => s.Name == name)
                ?? throw new McpProtocolException($"Unknown prompt '{name}'. List prompts on this endpoint.", McpErrorCode.InvalidParams);
            var text = $"Follow this ProofCMS skill ({skill.Uri}).\n\n{skill.Body.Trim()}";
            if (args.TryGetValue("request", out var ask) && !string.IsNullOrWhiteSpace(ask)) text += $"\n\n---\nThe request: {ask.Trim()}";
            return new GetPromptResult
            {
                Description = skill.Description,
                Messages = [new PromptMessage { Role = ModelContextProtocol.Protocol.Role.User, Content = new TextContentBlock { Text = text } }],
            };
        };
    }

    private static async Task<T> Run<T>(Func<Task<T>> run)
    {
        try { return await run(); }
        catch (CmsException ex) { throw new McpException(ex.Fix is null ? ex.Message : $"{ex.Message}\nFix: {ex.Fix}"); }
    }
}
