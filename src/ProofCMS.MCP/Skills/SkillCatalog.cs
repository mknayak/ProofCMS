using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ProofCMS.Core;

namespace ProofCMS.MCP.Skills;

/// <summary>One file of a skill, served as an MCP resource.</summary>
public sealed record SkillFile(string Uri, string MimeType, byte[] Bytes)
{
    public string Text => Encoding.UTF8.GetString(Bytes);
    public string Digest => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Bytes));
}

/// <summary>
/// A workflow skill (Agent Skills format: a folder with SKILL.md and optional supporting files) for one role.
/// Served per the MCP Skills extension (SEP-2640): each file is a resource under skill://{role}/{name}/..., listed by skills/list.
/// </summary>
public sealed record Skill(Role Role, string Name, string Description, IReadOnlyDictionary<string, string> Frontmatter, string Body, IReadOnlyList<SkillFile> Files)
{
    public string Path => $"{Role.ToString().ToLowerInvariant()}/{Name}";
    public string Uri => $"skill://{Path}/SKILL.md";

    /// <summary>The skills/list and skills/get entry.</summary>
    public JsonObject Entry() => new()
    {
        ["uri"] = Uri,
        ["frontmatter"] = new JsonObject(Frontmatter.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value)))),
        ["resources"] = new JsonArray(Files.Select(f => (JsonNode)new JsonObject
        {
            ["uri"] = f.Uri,
            ["digest"] = f.Digest,
            ["size"] = f.Bytes.Length,
        }).ToArray()),
    };
}

/// <summary>Skills embedded in this assembly from Skills/{role}/{name}/. Loaded once.</summary>
public static class SkillCatalog
{
    private const string Prefix = "skills/";

    public static readonly IReadOnlyList<Skill> All = Load();

    /// <summary>Skills an endpoint serves to a caller: the endpoint's role, or on /mcp every role the caller holds.</summary>
    public static IReadOnlyList<Skill> For(McpEndpoint endpoint, IReadOnlySet<Role> roles) =>
        All.Where(s => roles.Contains(s.Role) && (endpoint.Role is null || endpoint.Role == s.Role)).ToList();

    public static Skill? BySkillUri(McpEndpoint endpoint, IReadOnlySet<Role> roles, string uri) =>
        For(endpoint, roles).FirstOrDefault(s => s.Uri == uri);

    public static SkillFile? File(McpEndpoint endpoint, IReadOnlySet<Role> roles, string uri) =>
        For(endpoint, roles).SelectMany(s => s.Files).FirstOrDefault(f => f.Uri == uri);

    private static List<Skill> Load()
    {
        var asm = typeof(SkillCatalog).Assembly;
        var files = new Dictionary<string, List<(string Rel, byte[] Bytes)>>();
        foreach (var res in asm.GetManifestResourceNames())
        {
            var name = res.Replace('\\', '/');
            if (!name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            var parts = name[Prefix.Length..].Split('/', 3);
            if (parts.Length < 3) continue;
            using var stream = asm.GetManifestResourceStream(res)!;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var key = $"{parts[0]}/{parts[1]}";
            (files.TryGetValue(key, out var list) ? list : files[key] = []).Add((parts[2], ms.ToArray()));
        }

        var skills = new List<Skill>();
        foreach (var (key, list) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var (roleDir, dir) = (key.Split('/')[0], key.Split('/')[1]);
            if (!Enum.TryParse<Role>(roleDir, ignoreCase: true, out var role))
                throw new InvalidOperationException($"Skill folder '{key}': '{roleDir}' is not a role.");
            var md = list.FirstOrDefault(f => f.Rel == "SKILL.md");
            if (md.Bytes is null) throw new InvalidOperationException($"Skill folder '{key}' has no SKILL.md.");
            var (front, body) = ParseFrontmatter(Encoding.UTF8.GetString(md.Bytes), key);
            if (!front.TryGetValue("name", out var skillName) || skillName != dir)
                throw new InvalidOperationException($"Skill '{key}': frontmatter name must be '{dir}' (the folder name).");
            if (!front.TryGetValue("description", out var description) || description.Length == 0)
                throw new InvalidOperationException($"Skill '{key}': frontmatter needs a description.");
            var skillFiles = list.OrderBy(f => f.Rel == "SKILL.md" ? "" : f.Rel, StringComparer.Ordinal)
                .Select(f => new SkillFile($"skill://{key}/{f.Rel}", MimeOf(f.Rel), f.Bytes)).ToList();
            skills.Add(new Skill(role, dir, description, front, body, skillFiles));
        }
        return skills;
    }

    /// <summary>Reads the YAML frontmatter. Skills here use flat "key: value" lines only (values may be quoted).</summary>
    public static (Dictionary<string, string> Front, string Body) ParseFrontmatter(string text, string where)
    {
        text = text.Replace("\r\n", "\n");
        if (!text.StartsWith("---\n", StringComparison.Ordinal)) throw new InvalidOperationException($"Skill '{where}': SKILL.md must start with --- frontmatter.");
        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) throw new InvalidOperationException($"Skill '{where}': frontmatter is not closed with ---.");
        var front = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text[4..end].Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith('#')) continue;
            var colon = raw.IndexOf(':');
            if (colon <= 0 || char.IsWhiteSpace(raw[0])) throw new InvalidOperationException($"Skill '{where}': unsupported frontmatter line '{raw}'. Use flat key: value lines.");
            var value = raw[(colon + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'')) value = value[1..^1];
            front[raw[..colon].Trim()] = value;
        }
        var bodyStart = text.IndexOf('\n', end + 1);
        return (front, bodyStart < 0 ? "" : text[(bodyStart + 1)..].TrimStart('\n'));
    }

    private static string MimeOf(string file) => System.IO.Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".md" => "text/markdown",
        ".json" => "application/json",
        _ => "text/plain",
    };
}
