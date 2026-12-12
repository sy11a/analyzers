using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class MutateInputsTests
{
    private const string WithModules = """
        version: 1
        modules:
          Core: ["Acme.Core", "Acme.Core.*"]
          Web: ["Acme.Web"]
        rules: []
        """;

    [Fact]
    public void A_missing_manifest_gives_no_modules()
    {
        using TempDirectory temp = new();

        Assert.Empty(MutateInputs.LoadManifestModules(temp.Path));
    }

    [Fact]
    public void An_unparseable_manifest_gives_no_modules()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("architecture.yaml", "modules: [unclosed\n  : :");

        Assert.Empty(MutateInputs.LoadManifestModules(temp.Path));
    }

    [Fact]
    public void A_manifest_without_modules_gives_no_modules()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("architecture.yaml", "version: 1\nrules: []\n");

        Assert.Empty(MutateInputs.LoadManifestModules(temp.Path));
    }

    [Fact]
    public void A_manifest_with_modules_gives_them_in_declared_order()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("architecture.yaml", WithModules);

        IReadOnlyList<ManifestModule> modules = MutateInputs.LoadManifestModules(temp.Path);

        Assert.Equal(["Core", "Web"], [.. modules.Select(static m => m.Name)]);
        Assert.Equal(["Acme.Core", "Acme.Core.*"], [.. modules[0].Patterns.Select(static p => p.Pattern)]);
    }

    [Fact]
    public void A_null_repository_root_throws()
        => _ = Assert.Throws<ArgumentNullException>(() => MutateInputs.LoadManifestModules(null!));
}
