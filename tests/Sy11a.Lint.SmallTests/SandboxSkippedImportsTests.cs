using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #482: the host-side verdict on the imports the sandbox tmpfs hid (SY-SANDBOX), and the host probe it asks.
/// </summary>
public sealed class SandboxSkippedImportsTests : IDisposable
{
    private const string Importer = "/work/App/App.csproj";

    private static readonly BuildSandbox _sandbox = new(["/usr/share/dotnet", "/tmp/policy"], ["/work/repo", "/tmp/run"], "/usr/bin/bwrap");

    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-skipped-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static BuildEvidenceSkippedImport Skip(string path, string kind = "FalseCondition", int line = 4, int column = 3)
        => new(kind, Importer, line, column, path);

    private static ToolProblem? Problem(Func<string, bool> existsOnHost, params BuildEvidenceSkippedImport[] skipped)
        => SandboxSkippedImports.Problem(_sandbox, skipped, existsOnHost);

    [Theory]
    [InlineData("/tmp/policy")]
    [InlineData("/tmp/policy/shared/a.props")]
    [InlineData("/tmp/run/x/a.props")]
    [InlineData("/work/repo/a.props")]
    public void APathUnderAReadOnlyOrWritableBind_IsNoProblem(string path)
        => Assert.Null(Problem(static _ => true, Skip(path)));

    [Fact]
    public void AnUncoveredPathThatExistsOnTheHost_IsASandboxProblemNamingEverythingTheFixNeeds()
    {
        ToolProblem? problem = Problem(static _ => true, Skip("/tmp/shared/policy.props", "NoMatches", line: 12, column: 5));

        Assert.NotNull(problem);
        // #1465: the sandbox closes all of /run, so the remedy names it, not /run/user alone.
        Assert.EndsWith(
            ". The file exists on the host under /tmp or /run, which the sandbox replaces with an empty tmpfs, so the build ran without it; move it under a bound root (the repository or the packages folder), or remove it",
            problem.Message,
            StringComparison.Ordinal);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.Contains("'/tmp/shared/policy.props'", problem.Message, StringComparison.Ordinal);
        Assert.Contains("(NoMatches)", problem.Message, StringComparison.Ordinal);
        Assert.Contains(Importer + "(12,5)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("move it under a bound root", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALookalikeOfABindRoot_IsNotCovered()
    {
        ToolProblem? problem = Problem(static _ => true, Skip("/tmp/policyx/a.props"));

        Assert.NotNull(problem);
    }

    [Fact]
    public void AnUncoveredPathThatDoesNotExistOnTheHost_IsNoProblem()
        => Assert.Null(Problem(static _ => false, Skip("/tmp/shared/policy.props")));

    [Fact]
    public void SeveralImports_AreListedInOneProblem_AndCoveredOrAbsentOnesAreLeftOut()
    {
        ToolProblem? problem = Problem(
            static path => !path.Contains("absent", StringComparison.Ordinal),
            Skip("/tmp/a/one.props", line: 1),
            Skip("/tmp/policy/covered.props", line: 2),
            Skip("/tmp/a/absent.props", line: 3),
            Skip("/run/user/1000/two.props", "MissingFile", line: 4));

        Assert.NotNull(problem);
        Assert.Contains("'/tmp/a/one.props'", problem.Message, StringComparison.Ordinal);
        Assert.Contains("'/run/user/1000/two.props' (MissingFile)", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("covered.props", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("absent.props", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANullList_IsNoProblem_AndAnEmptyOneToo()
    {
        Assert.Null(SandboxSkippedImports.Problem(_sandbox, skipped: null, static _ => true));
        Assert.Null(SandboxSkippedImports.Problem(_sandbox, [], static _ => true));
    }

    [Fact]
    public void ExistsOnHost_ALiteralFile_IsTrueOnlyWhenItExists()
    {
        string file = Path.Combine(_directory, "a.props");
        File.WriteAllText(file, "<Project />");

        Assert.True(SandboxSkippedImports.ExistsOnHost(file));
        Assert.False(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "b.props")));
    }

    [Fact]
    public void ExistsOnHost_ALiteralDirectory_CountsAsExisting()
    {
        string directory = Directory.CreateDirectory(Path.Combine(_directory, "dir")).FullName;

        Assert.True(SandboxSkippedImports.ExistsOnHost(directory));
    }

    [Fact]
    public void ExistsOnHost_AGlob_IsTrueOnlyWhenSomethingMatches()
    {
        File.WriteAllText(Path.Combine(_directory, "a.props"), "<Project />");

        Assert.True(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "*.props")));
        Assert.True(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "?.props")));
        Assert.False(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "*.targets")));
    }

    [Fact]
    public void ExistsOnHost_ADoubleStarDirectory_FallsBackToTheLiteralAncestor()
    {
        Assert.True(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "**", "x.props")));
        Assert.False(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "missing", "**", "x.props")));
    }

    [Fact]
    public void ExistsOnHost_AMissingDirectory_IsFalse()
    {
        Assert.False(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "nope", "a.props")));
        Assert.False(SandboxSkippedImports.ExistsOnHost(Path.Combine(_directory, "nope", "*.props")));
    }
}
