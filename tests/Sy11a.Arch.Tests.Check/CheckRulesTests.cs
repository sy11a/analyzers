using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch check</c> on small solutions against real MSBuild (R-071): the passes that read project files, the tool problems
/// (<c>SY-LOAD</c>, <c>SY-MANIFEST</c>, <c>SY-POLICYVERSION</c>) and <c>--affected</c> against <c>--full</c>.
/// </summary>
public sealed class CheckRulesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string SarifOf(TempDirectory directory) => directory.Combine("artifacts", "sy11a-arch", "check.sarif");

    [Fact]
    public async Task Check_AReferenceAddedForLaterIsSya1001AndSya1002WhenTheManifestDoesNotAllowItAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceForLater(directory, CheckFixtures.AppDoesNotUseCore);
        int line = CheckFixtures.LineOf(directory.Combine("App", "App.csproj"), "<ProjectReference");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        SarifResult unused = Assert.Single(report.Of("SYA1001"));
        Assert.Equal("App/App.csproj", unused.ArtifactPath);
        Assert.Equal(line, unused.Line);
        Assert.Contains("App references Core", unused.Message, StringComparison.Ordinal);
        SarifResult notAllowed = Assert.Single(report.Of("SYA1002"));
        Assert.Equal("App/App.csproj", notAllowed.ArtifactPath);
        Assert.Equal(line, notAllowed.Line);
        Assert.Contains("no rule in architecture.yaml allows App to use Core", notAllowed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_AReferenceThatARuleAllowsIsOnlySya1001WhenNoTypeIsUsedAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceForLater(directory, CheckFixtures.AppUsesCore);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        _ = Assert.Single(report.Of("SYA1001"));
        Assert.Empty(report.Of("SYA1002"));
    }

    [Fact]
    public async Task Check_AReferenceDeclaredInDirectoryBuildPropsIsLocatedThereAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceInProps(directory, CheckFixtures.AppUsesCore);
        int line = CheckFixtures.LineOf(directory.Combine("Directory.Build.props"), "<ProjectReference");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        SarifResult unused = Assert.Single(report.Of("SYA1001"));
        Assert.Equal("Directory.Build.props", unused.ArtifactPath);
        Assert.Equal(3, line);
        Assert.Equal(line, unused.Line);
    }

    [Fact]
    public async Task Check_AReferenceWithoutTheOutputAssemblyIsNeitherSya1001NorSya1002Async()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceWithoutOutputAssembly(directory, CheckFixtures.AppDoesNotUseCore);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Empty(report.Of("SYA1001"));
        Assert.Empty(report.Of("SYA1002"));
    }

    [Fact]
    public async Task Check_AProjectThatFailsEvaluationIsAToolProblemWithExitCodeTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.MalformedProject(directory, CheckFixtures.AppUsesCore);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-LOAD", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Contains("SY-LOAD", report.ProblemIds, StringComparer.Ordinal);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Check_WhenNoSdkCanBeLocatedItIsAToolProblemNamingTheSdkAndNeverASilentFallbackAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.PinnedToAMissingSdk(directory, CheckFixtures.AppDoesNotUseCore);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SDK", run.Output, StringComparison.OrdinalIgnoreCase);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.NotEmpty(report.ProblemIds);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Check_AMissingManifestIsAToolProblemWithExitCodeTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceForLater(directory, manifest: null);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-MANIFEST", run.Output, StringComparison.Ordinal);
        Assert.Contains("architecture.yaml not found", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Contains("SY-MANIFEST", report.ProblemIds, StringComparer.Ordinal);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Check_AManifestWithTwoParseProblemsListsBothAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceForLater(directory, "version: 1\nbogus: 1\nrules: []\nextra: 2\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-MANIFEST", run.Output, StringComparison.Ordinal);
        Assert.Contains("2:1 unknown key 'bogus'", run.Output, StringComparison.Ordinal);
        Assert.Contains("4:1 unknown key 'extra'", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Equal(["SY-MANIFEST"], report.ProblemIds);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Check_APolicyVersionOtherThanTheToolsIsAToolProblemWithoutFindingsAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.WithPolicyVersion(directory, "0.0.1-other", CheckFixtures.AppDoesNotUseCore);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-POLICYVERSION", run.Output, StringComparison.Ordinal);
        Assert.Contains("0.0.1-other", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("SYA1", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Equal(["SY-POLICYVERSION"], report.ProblemIds);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Check_APolicyVersionOtherThanTheToolsIsAToolProblemWithAffectedAsWellAsync()
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.WithPolicyVersion(directory, "0.0.1-other", CheckFixtures.AppDoesNotUseCore);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-POLICYVERSION", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Equal(["SY-POLICYVERSION"], report.ProblemIds);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Check_TheToolsOwnPolicyVersionAndNoPolicyVersionAreNotTrippedAsync()
    {
        using TempDirectory pinned = new();
        using TempDirectory unpinned = new();
        string pinnedSolution = CheckFixtures.WithPolicyVersion(pinned, EmbeddedPackageVersion.PackageVersion, CheckFixtures.AppDoesNotUseCore);
        string unpinnedSolution = CheckFixtures.ReferenceForLater(unpinned, CheckFixtures.AppDoesNotUseCore);

        CommandRun withVersion = await ArchTool.RunAsync(pinned.Path, Token, "check", "--full", pinnedSolution);
        CommandRun withoutVersion = await ArchTool.RunAsync(unpinned.Path, Token, "check", "--full", unpinnedSolution);

        Assert.True(withVersion.ExitCode is 1, withVersion.Describe());
        Assert.True(withoutVersion.ExitCode is 1, withoutVersion.Describe());
        Assert.DoesNotContain("SY-POLICYVERSION", withVersion.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-POLICYVERSION", withoutVersion.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_AffectedNarrowsTheReferenceChecksButNotTheNamespaceCyclesAsync()
    {
        using TempDirectory directory = new();
        string solution = await CheckFixtures.SplitNamespaceRepositoryAsync(directory, Token);
        string lonely = directory.Combine("Standalone", "Lonely.cs");
        await File.AppendAllTextAsync(lonely, "// changed\n", Token);

        CommandRun full = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);
        SarifReport fullReport = await SarifReport.ReadAsync(SarifOf(directory), Token);
        CommandRun affected = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);
        SarifReport affectedReport = await SarifReport.ReadAsync(SarifOf(directory), Token);

        Assert.True(full.ExitCode is 1, full.Describe());
        Assert.True(affected.ExitCode is 1, affected.Describe());
        SarifResult unused = Assert.Single(fullReport.Of("SYA1001"));
        Assert.Equal("Orders/Orders.csproj", unused.ArtifactPath);
        Assert.Empty(affectedReport.Of("SYA1001"));
        _ = Assert.Single(fullReport.Of("SYA1003"));
        SarifResult cycle = Assert.Single(affectedReport.Of("SYA1003"));
        Assert.Contains("Acme.Orders", cycle.Message, StringComparison.Ordinal);
        Assert.Contains("Acme.Shipping", cycle.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("version: 1\nbogus: 1\nrules: []\n")]
    [InlineData(null)]
    public async Task Check_AffectedReportsAnInvalidOrMissingManifestOnceWithExitCodeTwoAsync(string? manifest)
    {
        using TempDirectory directory = new();
        string solution = await CheckFixtures.SplitNamespaceRepositoryAsync(directory, Token);
        await File.AppendAllTextAsync(directory.Combine("Standalone", "Lonely.cs"), "// changed\n", Token);
        string manifestPath = directory.Combine("architecture.yaml");
        if (manifest is null)
        {
            File.Delete(manifestPath);
        }
        else
        {
            await File.WriteAllTextAsync(manifestPath, manifest, Token);
        }

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.DoesNotContain("Unhandled exception", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("NullReferenceException", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("NullReferenceException", run.Error, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Equal(["SY-MANIFEST"], report.ProblemIds);
        Assert.Empty(report.Results);
        Assert.Equal(1, CountOf(run.Output, "SY-MANIFEST"));
    }

    private static int CountOf(string text, string fragment)
    {
        int count = 0;
        for (int index = text.IndexOf(fragment, StringComparison.Ordinal); index >= 0; index = text.IndexOf(fragment, index + fragment.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
