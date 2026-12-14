using Microsoft.Extensions.Configuration;
using ProofCMS.Hosting;
using Xunit;

namespace ProofCMS.Tests;

/// <summary>Settings written under the pre-rename LiteCMS names keep working after the ProofCMS rename.</summary>
public class LegacySettingsTests
{
    private static ConfigurationManager Config(params IEnumerable<KeyValuePair<string, string?>>[] layers)
    {
        var config = new ConfigurationManager();
        foreach (var layer in layers) config.AddInMemoryCollection(layer);
        return config;
    }

    [Theory]
    [InlineData("LiteCMS:Publish:Target", "ProofCMS:Publish:Target")]
    [InlineData("LITECMS:Publish:S3:Bucket", "ProofCMS:Publish:S3:Bucket")]
    [InlineData("ConnectionStrings:LiteCMS", "ConnectionStrings:ProofCMS")]
    [InlineData("LITECMS_REVIEW_API_KEY", "PROOFCMS_REVIEW_API_KEY")]
    [InlineData("ProofCMS:Publish:Target", null)]
    [InlineData("STUDIO_ANTHROPIC_API_KEY", null)]
    public void Maps_legacy_names(string key, string? expected) => Assert.Equal(expected, LegacySettings.NewName(key));

    [Fact]
    public void Legacy_value_fills_a_missing_key()
    {
        var config = Config(new Dictionary<string, string?> { ["ConnectionStrings:LiteCMS"] = "Host=old", ["LITECMS_REVIEW_MODEL"] = "m" });
        var used = config.AddLegacyLiteCmsSettings(config);
        Assert.Equal("Host=old", config.GetConnectionString("ProofCMS"));
        Assert.Equal("m", config["PROOFCMS_REVIEW_MODEL"]);
        Assert.Equal(2, used.Count);
    }

    [Fact]
    public void Legacy_env_var_beats_new_name_in_appsettings()
    {
        var config = Config(
            new Dictionary<string, string?> { ["ProofCMS:Publish:Target"] = "FileSystem" },   // appsettings.json
            new Dictionary<string, string?> { ["LiteCMS:Publish:Target"] = "S3" });           // LiteCMS__Publish__Target env var
        config.AddLegacyLiteCmsSettings(config);
        Assert.Equal("S3", config["ProofCMS:Publish:Target"]);
    }

    [Fact]
    public void New_name_beats_legacy_name_from_a_lower_source()
    {
        var config = Config(
            new Dictionary<string, string?> { ["LiteCMS:Publish:Target"] = "FileSystem" },    // an old appsettings.json
            new Dictionary<string, string?> { ["ProofCMS:Publish:Target"] = "S3" });          // ProofCMS__Publish__Target env var
        var used = config.AddLegacyLiteCmsSettings(config);
        Assert.Equal("S3", config["ProofCMS:Publish:Target"]);
        Assert.Empty(used);
    }
}
