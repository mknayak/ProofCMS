using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProofCMS.Core;

/// <summary>
/// The redirect list in site settings, for addresses that never were ProofCMS pages (an old site's URLs, say):
/// <c>settings.redirects = { "/old-path": "/new-path", "/older": { "to": "https://example.com/x", "status": 302 } }</c>.
/// An object, not an array, so a settings merge adds one entry (<c>{ "/a": "/b" }</c>) or removes one (<c>{ "/a": null }</c>)
/// without resending the rest. Published together with the 301s that <c>move_page</c> creates.
/// </summary>
public static class SiteRedirects
{
    public const int MaxCount = 10_000;
    public const int MaxFromLength = 500;
    public const int MaxToLength = 2000;
    public static readonly IReadOnlySet<int> Statuses = new HashSet<int> { 301, 302, 307, 308 };

    /// <summary>One redirect. <see cref="From"/> is a normalised path; <see cref="To"/> a site path (it may keep ?query or #fragment) or an https URL.</summary>
    public sealed record Entry(string From, string To, int Status);

    /// <summary>Reads and checks <c>settings.redirects</c>. Problems are in plain words, one per bad entry.</summary>
    public static (IReadOnlyList<Entry> Entries, IReadOnlyList<string> Problems) Parse(JsonNode? node)
    {
        var entries = new List<Entry>();
        var problems = new List<string>();
        if (node is null) return (entries, problems);
        if (node is not JsonObject obj)
        {
            problems.Add("settings.redirects must be an object of old path to new path, e.g. { \"/old-post\": \"/blog/new-post\" }.");
            return (entries, problems);
        }
        if (obj.Count > MaxCount) problems.Add($"settings.redirects has {obj.Count} entries; the limit is {MaxCount}.");

        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in obj)
        {
            if (!key.StartsWith('/') || key.StartsWith("//", StringComparison.Ordinal) || key.Contains("://", StringComparison.Ordinal))
            { problems.Add($"'{key}': the old address must be a path on this site starting with /, such as /blogs/old-post."); continue; }
            if (key.IndexOfAny(['?', '#']) >= 0)
            { problems.Add($"'{key}': leave out ?query and #fragment; redirects match the path only."); continue; }
            if (key.Length > MaxFromLength) { problems.Add($"'{key[..40]}…': the old address is longer than {MaxFromLength} characters."); continue; }
            var from = Paths.NormalizeUrl(key);
            if (from == "/") { problems.Add("'/': the home page can't be redirected."); continue; }
            if (seen.TryGetValue(from, out var twin)) { problems.Add($"'{key}' and '{twin}' are the same address ({from}); keep one."); continue; }
            seen[from] = key;

            string? to = null;
            var status = 301;
            switch (value)
            {
                case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                    to = v.GetValue<string>();
                    break;
                case JsonObject o:
                    if (o.Select(p => p.Key).FirstOrDefault(k => k is not ("to" or "status")) is { } extra)
                    { problems.Add($"'{key}': unknown field '{extra}'; an entry takes only to and status."); continue; }
                    if (o["to"] is JsonValue tv && tv.GetValueKind() == JsonValueKind.String) to = tv.GetValue<string>();
                    if (o["status"] is { } sv)
                    {
                        if (sv is JsonValue n && n.GetValueKind() == JsonValueKind.Number && n.TryGetValue<int>(out var code)) status = code;
                        else { problems.Add($"'{key}': status must be a number: 301, 302, 307 or 308."); continue; }
                    }
                    break;
            }
            if (to is null) { problems.Add($"'{key}': give the new address as a string, or as {{ \"to\": \"/new\", \"status\": 301 }}."); continue; }
            if (!Statuses.Contains(status)) { problems.Add($"'{key}': status {status} isn't a redirect; use 301 (permanent), 302, 307 or 308."); continue; }
            var target = Target(to, out var problem);
            if (target is null) { problems.Add($"'{key}': {problem}"); continue; }
            if (target == from) { problems.Add($"'{key}' redirects to itself."); continue; }
            entries.Add(new Entry(from, target, status));
        }

        // A loop would send visitors round in circles: name each one once.
        var map = entries.ToDictionary(e => e.From, e => e.To, StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            var path = new List<string> { e.From };
            var at = e.To;
            while (map.TryGetValue(at, out var next) && path.Count <= map.Count)
            {
                if (path.Contains(at))
                {
                    var loop = path[path.IndexOf(at)..];
                    if (loop.All(reported.Add)) problems.Add($"Redirect loop: {string.Join(" → ", loop.Append(at))}. Point one of them at a page.");
                    break;
                }
                path.Add(at);
                at = next;
            }
        }
        return (entries, problems);
    }

    /// <summary>The new address, normalised: a site path keeps any ?query or #fragment; other sites must be https.</summary>
    private static string? Target(string raw, out string? problem)
    {
        problem = null;
        var to = raw.Trim();
        if (to.Length == 0) { problem = "the new address is empty."; return null; }
        if (to.Length > MaxToLength) { problem = $"the new address is longer than {MaxToLength} characters."; return null; }
        if (to.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(to, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0 || to.Any(char.IsWhiteSpace))
            { problem = $"'{to}' isn't a valid https address."; return null; }
            return to;
        }
        if (to.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { problem = "use an https address for other sites."; return null; }
        if (!to.StartsWith('/') || to.StartsWith("//", StringComparison.Ordinal) || to.StartsWith("/\\", StringComparison.Ordinal) || to.Any(char.IsWhiteSpace))
        { problem = $"the new address must be a path on this site (/blog/post) or an https address, not '{to}'."; return null; }
        var cut = to.IndexOfAny(['?', '#']);
        return cut < 0 ? Paths.NormalizeUrl(to) : Paths.NormalizeUrl(to[..cut]) + to[cut..];
    }

    /// <summary>
    /// The redirects a publish writes: <c>move_page</c>'s plus the settings list (which wins on the same address), minus
    /// addresses that are live pages (the page is served), each pointed straight at its final address (no chains; loops dropped).
    /// </summary>
    public static IReadOnlyList<Entry> Resolve(IEnumerable<Entry> moved, IEnumerable<Entry> settings, IReadOnlySet<string> livePaths)
    {
        var all = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var e in moved) all[e.From] = e;
        foreach (var e in settings) all[e.From] = e;
        foreach (var p in livePaths) all.Remove(p);
        var result = new List<Entry>();
        foreach (var e in all.Values.OrderBy(e => e.From, StringComparer.Ordinal))
        {
            var to = e.To;
            var seen = new HashSet<string>(StringComparer.Ordinal) { e.From };
            while (all.TryGetValue(to, out var next) && seen.Add(to)) to = next.To;
            if (seen.Contains(to)) continue; // part of a loop: serving nothing beats a loop
            result.Add(e with { To = to });
        }
        return result;
    }
}
