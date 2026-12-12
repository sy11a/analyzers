using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The shipped package, not the build output: what <c>dotnet tool install Sy11a.Arch</c> puts on a consumer's machine.
/// </summary>
public sealed class PackedToolTests(PackedTool tool) : IClassFixture<PackedTool>
{
    private const string ToolFolder = "tools/net11.0/any/";

    [Fact]
    public void Nupkg_CarriesTheAssembliesTheToolLoadsAtRunTime()
    {
        using ZipArchive archive = ZipFile.OpenRead(tool.PackagePath);
        string[] entries = [.. archive.Entries.Select(e => e.FullName)];

        foreach (string required in new[] { "Microsoft.Build.Locator.dll", "YamlDotNet.dll", "Sy11a.Analyzers.Architecture.dll", "Sy11a.Metrics.dll", "Sy11a.Gate.Verdicts.dll", "Sy11a.Arch.dll" })
        {
            Assert.Contains(ToolFolder + required, entries, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Nupkg_LeavesTheMsBuildContractAssembliesToTheSdk()
    {
        using ZipArchive archive = ZipFile.OpenRead(tool.PackagePath);
        string[] entries = [.. archive.Entries.Select(e => e.FullName)];

        foreach (string forbidden in new[] { "Microsoft.Build.dll", "Microsoft.Build.Framework.dll", "Microsoft.Build.Utilities.Core.dll" })
        {
            Assert.DoesNotContain(ToolFolder + forbidden, entries, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Nupkg_DepsJsonListsTheLocator()
    {
        using ZipArchive archive = ZipFile.OpenRead(tool.PackagePath);
        ZipArchiveEntry deps = Assert.Single(archive.Entries, e => string.Equals(e.FullName, ToolFolder + "Sy11a.Arch.deps.json", StringComparison.Ordinal));
        using Stream stream = deps.Open();
        using JsonDocument json = JsonDocument.Parse(stream);

        string[] libraries = [.. json.RootElement.GetProperty("libraries").EnumerateObject().Select(p => p.Name)];

        Assert.Contains(libraries, name => name.StartsWith("Microsoft.Build.Locator/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstalledTool_InitDraftsTheLayeredSolutionAsync()
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.Layered(directory);

        CommandRun run = await CommandRunner.RunAsync(tool.Executable, ["init", solution], directory.Path, CommandRunner.NoEnvironment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(FixtureSolutions.LayeredDraftYaml, await File.ReadAllTextAsync(directory.Combine("architecture.yaml"), TestContext.Current.CancellationToken));
    }

    // Microsoft.Build is referenced with ExcludeAssets="runtime": the installed tool has to load it from the SDK through the locator.
    [Fact]
    public async Task InstalledTool_CheckReadsAProjectReferenceOfDirectoryBuildPropsThroughTheSdksMsBuildAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceInProps(directory, CheckFixtures.AppUsesCore);

        CommandRun run = await CommandRunner.RunAsync(tool.Executable, ["check", "--full", solution], directory.Path, CommandRunner.NoEnvironment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(directory.Combine("artifacts", "sy11a-arch", "check.sarif"), TestContext.Current.CancellationToken);
        SarifResult unused = Assert.Single(report.Of("SYA1001"));
        Assert.Equal("Directory.Build.props", unused.ArtifactPath);
        Assert.Equal(CheckFixtures.LineOf(directory.Combine("Directory.Build.props"), "<ProjectReference"), unused.Line);
    }

    [Fact]
    public async Task InstalledTool_CheckAppliesAVerdictFromVerdictsYamlAndRejectsAMalformedOneAsync()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using ProfileWorkspaceFixture fixture = await VerdictFixtures.DebtBaseAsync(VerdictFixtures.DebtProject(), VerdictFixtures.Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", VerdictFixtures.Sya0005Class("public Shop.DataAccess.Repo New = null!;"));

        CommandRun first = await CommandRunner.RunAsync(tool.Executable, ["check", "--changed", "--workspace", fixture.Workspace], fixture.Workspace, CommandRunner.NoEnvironment, token);
        Assert.True(first.ExitCode is 1, first.Describe());
        JsonNode failing = Assert.Single(JsonNode.Parse(await File.ReadAllTextAsync(VerdictFixtures.LatestReportPath(fixture.Workspace), token))!["failing"]!.AsArray())!;
        string verdicts = Path.Combine(fixture.Workspace, "verdicts.yaml");

        await File.WriteAllTextAsync(
            verdicts,
            VerdictFixtures.Yaml(("SYA0005", (string)failing["symbol"]!, (string)failing["bodyHash"]!, "forced", "2026-10-17")),
            token);
        CommandRun accepted = await CommandRunner.RunAsync(tool.Executable, ["check", "--changed", "--workspace", fixture.Workspace], fixture.Workspace, CommandRunner.NoEnvironment, token);
        Assert.True(accepted.ExitCode is 0, accepted.Describe());
        JsonNode acceptedReport = JsonNode.Parse(await File.ReadAllTextAsync(VerdictFixtures.LatestReportPath(fixture.Workspace), token))!;
        _ = Assert.Single(acceptedReport["accepted"]!.AsArray());

        await File.WriteAllTextAsync(verdicts, "verdicts:\n  - rule: SYA0005\n    colour: red\n", token);
        CommandRun malformed = await CommandRunner.RunAsync(tool.Executable, ["check", "--changed", "--workspace", fixture.Workspace], fixture.Workspace, CommandRunner.NoEnvironment, token);
        Assert.True(malformed.ExitCode is 2, malformed.Describe());
        JsonNode problem = Assert.Single(JsonNode.Parse(await File.ReadAllTextAsync(VerdictFixtures.LatestReportPath(fixture.Workspace), token))!["problems"]!.AsArray())!;
        Assert.Equal("SY-WORKSPACE", (string)problem["id"]!);
        Assert.Contains("colour", (string)problem["message"]!, StringComparison.Ordinal);
    }
}
