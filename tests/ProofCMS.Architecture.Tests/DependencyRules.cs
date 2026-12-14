using System.Reflection;
using Xunit;

namespace ProofCMS.Architecture.Tests;

/// <summary>Enforces the dependency rules from the design doc on compiled assemblies.</summary>
public class DependencyRules
{
    private static readonly string[] All =
    [
        "ProofCMS.Core", "ProofCMS.Contracts", "ProofCMS.Repository", "ProofCMS.Schema", "ProofCMS.Workflow", "ProofCMS.Identity",
        "ProofCMS.Search.Core", "ProofCMS.Publishing", "ProofCMS.Services", "ProofCMS.Repository.PostgreSql", "ProofCMS.Search.Db",
        "ProofCMS.Publishing.FileSystem", "ProofCMS.Publishing.S3",
    ];

    private static HashSet<string> RefsOf(string assembly) =>
        Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("ProofCMS.")).ToHashSet();

    [Fact]
    public void Core_depends_on_nothing() => Assert.Empty(RefsOf("ProofCMS.Core"));

    [Theory]
    [InlineData("ProofCMS.Repository")]
    [InlineData("ProofCMS.Schema")]
    [InlineData("ProofCMS.Workflow")]
    [InlineData("ProofCMS.Identity")]
    [InlineData("ProofCMS.Search.Core")]
    public void Inner_libraries_depend_only_on_core(string assembly) =>
        Assert.True(RefsOf(assembly).IsSubsetOf(["ProofCMS.Core"]), $"{assembly} → {string.Join(", ", RefsOf(assembly))}");

    [Theory]
    [InlineData("ProofCMS.Services")]
    [InlineData("ProofCMS.Publishing")]
    public void Services_and_publishing_never_reference_implementations(string assembly)
    {
        var refs = RefsOf(assembly);
        Assert.DoesNotContain("ProofCMS.Repository.PostgreSql", refs);
        Assert.DoesNotContain("ProofCMS.Search.Db", refs);
        Assert.DoesNotContain("ProofCMS.Publishing.FileSystem", refs);
        Assert.DoesNotContain("ProofCMS.Publishing.S3", refs);
    }

    [Fact]
    public void No_library_references_a_database_driver_or_mcp_sdk()
    {
        foreach (var a in All)
        {
            var refs = Assembly.Load(a).GetReferencedAssemblies().Select(r => r.Name!).ToList();
            Assert.DoesNotContain(refs, r => r.StartsWith("Npgsql") || r.StartsWith("ModelContextProtocol"));
        }
    }

    [Fact]
    public void Search_vector_depends_only_on_core_and_search_core()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ProofCMS.Search.Vector.dll");
        if (!File.Exists(path)) return; // not referenced by this test build
        var refs = Assembly.LoadFrom(path).GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("ProofCMS.")).ToHashSet();
        Assert.True(refs.IsSubsetOf(["ProofCMS.Core", "ProofCMS.Search.Core"]), string.Join(", ", refs));
    }

    [Fact]
    public void AI_provider_stays_outside_the_libraries()
    {
        // The review model is chosen by hosts; no library may depend on a provider implementation.
        foreach (var a in All) Assert.DoesNotContain("ProofCMS.AI", RefsOf(a));
        var path = Path.Combine(AppContext.BaseDirectory, "ProofCMS.AI.dll");
        if (!File.Exists(path)) return;
        var refs = Assembly.LoadFrom(path).GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.DoesNotContain(refs, r => r.StartsWith("Npgsql") || r.StartsWith("ModelContextProtocol") || r == "ProofCMS.Repository.PostgreSql");
    }

    [Fact]
    public void Publish_targets_depend_only_on_core_and_publishing()
    {
        foreach (var a in new[] { "ProofCMS.Publishing.FileSystem", "ProofCMS.Publishing.S3" })
            Assert.True(RefsOf(a).IsSubsetOf(["ProofCMS.Core", "ProofCMS.Publishing"]), $"{a} → {string.Join(", ", RefsOf(a))}");
    }

    [Fact]
    public void Workflow_and_identity_never_call_services()
    {
        Assert.DoesNotContain("ProofCMS.Services", RefsOf("ProofCMS.Workflow"));
        Assert.DoesNotContain("ProofCMS.Services", RefsOf("ProofCMS.Identity"));
    }
}
