using Sy11a.Arch.Tests;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.ProcessTests;

// `CheckCommand.RunAsync --affected` end to end in this process (#1233, the miss of #1206), on a real git repository read by the real `dotnet restore` and
// `dotnet msbuild` of the affected graph read: the run prepares its context, then resolves the selection with the graph run dir of its own temp root, where the
// declared-read widening finds the declarations. A change set of a file no project owns (a catalog file) is the Nothing-affected exit unless a test project
// declares a read of it; the project that does is selected with its own reason. The rows of CheckCommandDeclaredReadTests reach the selection step directly;
// these rows go through the run that hands it the run dir. The declared row fails on the base commit: there the run takes the Nothing-affected exit and the
// report selects no project. The undeclared row is its control (the exit the base commit takes too). Since #1369 S4-1b the run's
// restore is sandboxed (TestRestore), so the rows skip on a host without a trusted, working bwrap, setpriv, unshare and pasta
// (RestoreSandboxHost), where the run would end in SYT-PREFLIGHT before its selection.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandAffectedRunTests : IDisposable
{
    private const string TestTierProperties = GraphReadRepository.SmallTestProperties;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // A repository of one small test project that declares `catalog/rules.json` (or `catalog/other.json`) as a read, a base commit, and a second commit that
    // changes `catalog/rules.json`: the change set against `HEAD~1` is that one file.
    private async Task<string> CommitChangeAsync(string declared)
    {
        string repository = _temp.Combine("repo");
        await Git.InitAsync(repository);
        _ = _temp.WriteFile("repo/Fixture.slnx", "<Solution>\n  <Project Path=\"src/Reads.Tests/Reads.Tests.csproj\" />\n</Solution>\n");
        _ = _temp.WriteFile(
            "repo/src/Reads.Tests/Reads.Tests.csproj",
            GraphReadRepository.ProjectXml(TestTierProperties, $"<Sy11aTestRepositoryReads Include=\"../../catalog/{declared}\" />"));
        _ = _temp.WriteFile("repo/src/Reads.Tests/Reads.cs", "namespace Reads { public static class Marker { } }\n");
        _ = _temp.WriteFile("repo/catalog/rules.json", "{}");
        _ = _temp.WriteFile("repo/catalog/other.json", "{}");
        await InProcessRun.CommitAllAsync(repository, "base");
        _ = _temp.WriteFile("repo/catalog/rules.json", "{ \"changed\": true }");
        await InProcessRun.CommitAllAsync(repository, "change");
        return _temp.Combine("repo", "Fixture.slnx");
    }

    // The run with the tier filter on `large`: the small project is selected but not run, so the row needs no build and no test host.
    private async Task<(int ExitCode, string Output, string Report)> RunAsync(string solution)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Path.GetDirectoryName(solution)!);
        (int exitCode, string stdout, string stderr, string report) = await InProcessRun.CheckAsync(solution, _temp.Combine("out", "check.sarif"), affected: true, baseRef: "HEAD~1");
        return (exitCode, stdout + stderr, report);
    }

    // The changed catalog file is declared by the test project: the run does not take the Nothing-affected exit, and the project is selected as a declared read.
    [Fact]
    public async Task AChangedFileATestProjectDeclares_SelectsTheDeclaringProjectAsync()
    {
        string solution = await CommitChangeAsync("rules.json");

        (int exitCode, string output, string report) = await RunAsync(solution);

        Assert.True(exitCode is 0, output);
        Assert.DoesNotContain("nothing-affected", report, StringComparison.Ordinal);
        Assert.Contains("Reads.Tests", report, StringComparison.Ordinal);
        Assert.Contains("declared read", report, StringComparison.Ordinal);
    }

    // The same change with the declaration on another file: nothing selects the project, the Nothing-affected exit is taken and no project is selected.
    [Fact]
    public async Task AChangedFileNoTestProjectDeclares_TakesTheNothingAffectedExitAsync()
    {
        string solution = await CommitChangeAsync("other.json");

        (int exitCode, string output, string report) = await RunAsync(solution);

        Assert.True(exitCode is 0, output);
        Assert.Contains("nothing-affected", report, StringComparison.Ordinal);
        Assert.DoesNotContain("declared read", report, StringComparison.Ordinal);
    }
}
