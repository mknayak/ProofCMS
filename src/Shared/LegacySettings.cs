using Microsoft.Extensions.Configuration;

namespace ProofCMS.Hosting;

/// <summary>
/// Keeps settings written under the pre-rename LiteCMS names working: the <c>LiteCMS:*</c> section (appsettings, or
/// <c>LiteCMS__*</c> / <c>LITECMS__*</c> environment variables), <c>ConnectionStrings:LiteCMS</c> and the
/// <c>LITECMS_*</c> variables are copied to their ProofCMS names. A legacy value wins only over a new-name value
/// from a lower-precedence source, so a <c>LITECMS__Publish__Target</c> variable still beats appsettings.json,
/// while a <c>PROOFCMS__Publish__Target</c> variable beats both.
/// Shared by ProofCMS.MCP and ProofCMS.Worker (linked source file).
/// </summary>
public static class LegacySettings
{
    /// <summary>Adds the mapped values on top of <paramref name="config"/> and returns the ProofCMS keys that came from legacy names.</summary>
    public static IReadOnlyList<string> AddLegacyLiteCmsSettings(this IConfigurationBuilder builder, IConfigurationRoot config)
    {
        var providers = config.Providers.ToList();
        // Highest-precedence provider (last added) that supplies a key, or -1.
        int Source(string key)
        {
            for (var i = providers.Count - 1; i >= 0; i--)
                if (providers[i].TryGet(key, out _)) return i;
            return -1;
        }

        var mapped = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in config.AsEnumerable())
        {
            if (value is null || NewName(key) is not { } target) continue;
            if (Source(key) > Source(target)) mapped[target] = value;
        }
        if (mapped.Count > 0) builder.AddInMemoryCollection(mapped);
        return [.. mapped.Keys.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The ProofCMS name for a legacy key, or null when <paramref name="key"/> is not a legacy name.</summary>
    public static string? NewName(string key) =>
        key.StartsWith("LiteCMS:", StringComparison.OrdinalIgnoreCase) ? "ProofCMS:" + key["LiteCMS:".Length..]
        : key.Equals("ConnectionStrings:LiteCMS", StringComparison.OrdinalIgnoreCase) ? "ConnectionStrings:ProofCMS"
        : key.StartsWith("LITECMS_", StringComparison.OrdinalIgnoreCase) ? "PROOFCMS_" + key["LITECMS_".Length..]
        : null;

    /// <summary>Host start-up: applies the mapping and warns once on stderr when any legacy name was used.</summary>
    public static void UseLegacyLiteCmsSettings(this ConfigurationManager config)
    {
        var used = config.AddLegacyLiteCmsSettings(config);
        if (used.Count > 0)
            Console.Error.WriteLine($"warn: ProofCMS read {used.Count} setting(s) from pre-rename LiteCMS names ({string.Join(", ", used.Take(5))}{(used.Count > 5 ? ", …" : "")}). Rename them to ProofCMS / PROOFCMS_; the old names will stop working in a later release.");
    }
}
