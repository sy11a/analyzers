using System.Text.Json.Nodes;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>init</c>, <c>diagram</c> and <c>debt</c> with <c>--workspace</c> (0006 R-001 to R-005, R-050, R-051): the manifest lives in the workspace,
/// nothing is written in the repository, and the target comes from gate.json. Run in this process through the command tree with the console
/// captured (the environment collection, which runs alone: the console and the environment are process wide), so that the commands' code is covered.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchWorkspaceCommandTests
{
    private const string Manifest =
        "version: 1\n"
        + "modules:\n"
        + "  Billing: [\"Shop.Billing.*\"]\n"
        + "layers:\n"
        + "  Core:\n"
        + "    namespaces: [\"Shop.Core\"]\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [Core]\n"
        + "    principle: p\n"
        + "  - from: Core\n"
        + "    to: [Billing]\n"
        + "    principle: p\n";

    // Web uses Core and Core uses Billing (both allowed); Billing uses Web, which no rule allows.
    private const string Source =
        "namespace Shop.Core { public class Hub { public Shop.Billing.Invoice Invoice = null!; } }\n"
        + "namespace Shop.Billing { public class Invoice { public Shop.Web.Page Page = null!; } }\n"
        + "namespace Shop.Web { public class Page { public Shop.Core.Hub Hub = null!; } }\n";

    // No namespace cycle, so init can draft it.
    private const string InitSource =
        "namespace Shop.Core { public class Hub { } }\n"
        + "namespace Shop.Web { public class Page { public Shop.Core.Hub Hub = null!; } }\n";

    // A namespace cycle A <-> B.
    private const string CycleSource =
        "namespace A { public class X { public B.Y Other = null!; } }\n"
        + "namespace B { public class Y { public A.X Other = null!; } }\n";

    private const string CycleLine = "namespace cycle: A → B → A";

    private const string OtherPolicyProps = "<Project>\n  <PropertyGroup>\n    <Sy11aAnalyzersVersion>0.0.1-other</Sy11aAnalyzersVersion>\n  </PropertyGroup>\n</Project>\n";

    private const string RepositoryRootManifest = "version: 1\nrules: []\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The command, with the exit code it must end with.
    private static async Task<CommandRun> RunExpectingAsync(int expectedExit, params string[] arguments)
    {
        CommandRun run = await WorkspaceRunner.RunAsync(Token, arguments);

        Assert.True(run.ExitCode == expectedExit, run.Describe());
        return run;
    }

    private static string ManifestIn(string directory) => Path.Combine(directory, "architecture.yaml");

    private static bool HasManifest(string directory) => File.Exists(ManifestIn(directory));

    // A fixture whose workspace holds the shared manifest.
    private static async Task<ProfileWorkspaceFixture> WithWorkspaceManifestAsync(string source)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, source, Token);
        await File.WriteAllTextAsync(ManifestIn(fixture.Workspace), Manifest, Token);
        return fixture;
    }

    [Fact]
    public async Task Diagram_WithADirectoryHoldingOneSolutionResolvesItAsync()
    {
        using TempDirectory directory = new();
        _ = FixtureSolutions.LayeredWithManifest(directory);

        CommandRun run = await RunExpectingAsync(0, "diagram", directory.Path);

        Assert.Contains("flowchart LR", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckFull_WithADirectoryHoldingOneSolutionIsNotALoadFailureAsync()
    {
        using TempDirectory directory = new();
        _ = FixtureSolutions.LayeredWithManifest(directory);

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--full", directory.Path);

        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        Assert.DoesNotContain("SY-LOAD", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Solution file not found", run.Error + run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_WithADirectoryWithoutASolutionIsExitTwoAndNamesNoneAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("architecture.yaml", RepositoryRootManifest);

        CommandRun run = await RunExpectingAsync(2, "diagram", directory.Path);

        Assert.Contains(
            $"sy11a-arch: SY-LOAD: the directory has no / several project or solution files; name one ({directory.Path}); found: none",
            run.Error,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_WithADirectoryHoldingTwoSolutionsIsExitTwoAndNamesBothAsync()
    {
        using TempDirectory directory = new();
        _ = FixtureSolutions.LayeredWithManifest(directory);
        _ = directory.WriteFile("Other.slnx", "<Solution />");

        CommandRun run = await RunExpectingAsync(2, "diagram", directory.Path);

        Assert.Contains("found: App.slnx, Other.slnx", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_WithAWorkspaceWritesOnlyTheWorkspaceManifestAndSkipsThePolicyVersionAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, InitSource, Token);
        // The repository pins another Sy11a.Analyzers version: a repository run would end with SY-POLICYVERSION, a profile run must not.
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository, "Directory.Build.props"), OtherPolicyProps, Token);
        IReadOnlyList<string> before = fixture.RepositoryListing();

        CommandRun run = await RunExpectingAsync(0, "init", "--workspace", fixture.Workspace);

        Assert.True(HasManifest(fixture.Workspace), run.Describe());
        Assert.False(HasManifest(fixture.Repository), run.Describe());
        Assert.Equal(before, fixture.RepositoryListing());
        Assert.DoesNotContain("SY-POLICYVERSION", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_WithAWorkspaceThatHoldsAManifestIsExitTwoAndLeavesItAloneAsync()
    {
        using ProfileWorkspaceFixture fixture = await WithWorkspaceManifestAsync(InitSource);
        string manifestPath = ManifestIn(fixture.Workspace);

        CommandRun run = await RunExpectingAsync(2, "init", "--workspace", fixture.Workspace);

        Assert.Contains("already exists", run.Error, StringComparison.Ordinal);
        Assert.Equal(Manifest, await File.ReadAllTextAsync(manifestPath, Token));
    }

    [Fact]
    public async Task Init_WithAWorkspaceInsideTheRepositoryIsExitTwoAndWritesNothingAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, InitSource, Token);
        string inside = Path.Combine(fixture.Repository, "ws");
        fixture.WriteGateJson(inside);
        IReadOnlyList<string> before = fixture.RepositoryListing();

        CommandRun run = await RunExpectingAsync(2, "init", "--workspace", inside);

        Assert.False(HasManifest(inside), run.Describe());
        Assert.False(HasManifest(fixture.Repository), run.Describe());
        Assert.Equal(before, fixture.RepositoryListing());
    }

    [Theory]
    [InlineData("init")]
    [InlineData("diagram")]
    public async Task WorkspaceWithATargetIsExitTwoAsync(string command)
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, InitSource, Token);
        string target = Path.Combine(fixture.Repository, "Fixture.slnx");

        CommandRun run = await RunExpectingAsync(2, command, "--workspace", fixture.Workspace, target);

        Assert.Contains("sy11a-arch: --workspace cannot be combined with a target; the target comes from gate.json", run.Error, StringComparison.Ordinal);
        Assert.False(HasManifest(fixture.Workspace), run.Describe());
    }

    [Fact]
    public async Task Diagram_WithATargetThatDoesNotExistIsExitTwoAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, Source, Token);
        string missing = Path.Combine(fixture.Repository, "Missing.slnx");

        CommandRun run = await RunExpectingAsync(2, "diagram", missing);

        Assert.Contains("sy11a-arch: target not found: " + missing, run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Diagram_WithAWorkspaceReadsTheWorkspaceManifestNotTheRepositorysAndSkipsThePolicyVersionAsync()
    {
        using ProfileWorkspaceFixture fixture = await WithWorkspaceManifestAsync(Source);
        // The repository's own manifest draws nothing; the other policy version would be SY-POLICYVERSION outside profile mode.
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository, "architecture.yaml"), RepositoryRootManifest, Token);
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository, "Directory.Build.props"), OtherPolicyProps, Token);
        IReadOnlyList<string> before = fixture.RepositoryListing();

        CommandRun run = await RunExpectingAsync(0, "diagram", "--workspace", fixture.Workspace);

        Assert.StartsWith("flowchart LR", run.Output, StringComparison.Ordinal);
        Assert.Contains("m_Billing[\"Billing\"]", run.Output, StringComparison.Ordinal);
        Assert.Contains("l_Web --> l_Core", run.Output, StringComparison.Ordinal);
        Assert.Contains("-->|forbidden|", run.Output, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RepositoryListing());
    }

    [Fact]
    public async Task Diagram_WithAWorkspaceInsideTheRepositoryIsExitTwoAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, Source, Token);
        string inside = Path.Combine(fixture.Repository, "ws");
        fixture.WriteGateJson(inside);
        await File.WriteAllTextAsync(Path.Combine(inside, "architecture.yaml"), Manifest, Token);

        CommandRun run = await RunExpectingAsync(2, "diagram", "--workspace", inside);

        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Diagram_WithAWorkspaceAppliesTheBuildPropertiesOfGateJsonAsync()
    {
        // In Release the project drops Code.cs, so no use is observed and no edge is forbidden.
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.ProjectDroppingCodeInRelease(), Source, Token);
        await File.WriteAllTextAsync(Path.Combine(fixture.Workspace, "architecture.yaml"), Manifest, Token);
        CommandRun debug = await WorkspaceRunner.RunAsync(Token, "diagram", "--workspace", fixture.Workspace);
        fixture.WriteGateJson(fixture.Workspace, gate => gate["build"]!["properties"] = new JsonObject { ["Configuration"] = "Release" });

        CommandRun release = await WorkspaceRunner.RunAsync(Token, "diagram", "--workspace", fixture.Workspace);

        Assert.True(debug.ExitCode is 0, debug.Describe());
        Assert.Contains("-->|forbidden|", debug.Output, StringComparison.Ordinal);
        Assert.True(release.ExitCode is 0, release.Describe());
        Assert.DoesNotContain("forbidden", release.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_WithAWorkspaceOnANamespaceCycleListsItOnStderrAndWritesTheManifestAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, CycleSource, Token);
        IReadOnlyList<string> before = fixture.RepositoryListing();

        CommandRun run = await RunExpectingAsync(0, "init", "--workspace", fixture.Workspace);

        Assert.Contains(CycleLine, run.Error, StringComparison.Ordinal);
        string manifest = await File.ReadAllTextAsync(Path.Combine(fixture.Workspace, "architecture.yaml"), Token);
        Assert.Contains("    debt: true\n", manifest, StringComparison.Ordinal);
        Assert.Equal(before, fixture.RepositoryListing());
    }

    [Fact]
    public async Task Init_WithATargetOnANamespaceCycleListsItOnStderrIsExitTwoAndWritesNothingAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, CycleSource, Token);
        IReadOnlyList<string> before = fixture.RepositoryListing();

        CommandRun run = await RunExpectingAsync(2, "init", Path.Combine(fixture.Repository, "Fixture.slnx"));

        Assert.Contains(CycleLine, run.Error, StringComparison.Ordinal);
        Assert.False(HasManifest(fixture.Repository), run.Describe());
        Assert.False(HasManifest(fixture.Workspace), run.Describe());
        Assert.Equal(before, fixture.RepositoryListing());
    }

    [Fact]
    public async Task Init_WithATargetDraftsTheManifestAtTheRepositoryRootAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, InitSource, Token);

        CommandRun run = await RunExpectingAsync(0, "init", Path.Combine(fixture.Repository, "Fixture.slnx"));

        Assert.True(HasManifest(fixture.Repository), run.Describe());
        Assert.False(HasManifest(fixture.Workspace), run.Describe());
    }

    [Fact]
    public async Task Diagram_WithATargetReadsTheRepositoryRootManifestAsync()
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, Source, Token);
        await File.WriteAllTextAsync(Path.Combine(fixture.Repository, "architecture.yaml"), Manifest, Token);

        CommandRun run = await RunExpectingAsync(0, "diagram", Path.Combine(fixture.Repository, "Fixture.slnx"));

        Assert.Contains("-->|forbidden|", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Debt_WithAWorkspaceIsExitTwoAndLeavesTheManifestAloneAsync()
    {
        using ProfileWorkspaceFixture fixture = await WithWorkspaceManifestAsync(Source);
        string manifestPath = ManifestIn(fixture.Workspace);

        CommandRun run = await RunExpectingAsync(2, "debt", "--workspace", fixture.Workspace);

        Assert.Contains("debt does not run in profile mode", run.Error, StringComparison.Ordinal);
        Assert.Equal(Manifest, await File.ReadAllTextAsync(manifestPath, Token));
    }

    [Fact]
    public void PathFor_IsTheWorkspaceManifestWithAWorkspaceAndTheRepositoryRootsWithout()
    {
        string repository = Path.Combine(Path.GetTempPath(), "repo");
        string workspace = Path.Combine(Path.GetTempPath(), "ws");

        Assert.Equal(Path.Combine(workspace, "architecture.yaml"), ManifestLocation.PathFor(repository, workspace));
        Assert.Equal(Path.Combine(repository, "architecture.yaml"), ManifestLocation.PathFor(repository, workspaceFullPath: null));
    }
}
