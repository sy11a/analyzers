using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1368 C3 and #1372: the empty change set test the short-circuit of the lint's and the test tool's <c>--affected</c> runs takes
/// (<see cref="EmptyChangeSet.Holds"/>: no changed file at all, nothing else), its opt-in phase line, and the artifacts root a
/// gate tool leaves its own untracked output under (<see cref="ToolArtifactsRoot.RelativePrefixOf"/>: one path segment under
/// <c>artifacts/</c>, a name that is not one segment refused).
/// </summary>
public sealed class EmptyChangeSetTests
{
    [Fact]
    public void Holds_ForAChangeSetWithNoChangedFile()
        => Assert.True(EmptyChangeSet.Holds(new ChangeSet("origin/master", "abc123", [])));

    // One changed file of any kind is not empty: a build file, the lock file and a file under another tool's artifacts root
    // all go the full way.
    [Theory]
    [InlineData("src/Lib/A.cs")]
    [InlineData("Directory.Build.props")]
    [InlineData("packages.lock.json")]
    [InlineData("global.json")]
    [InlineData("artifacts/sy11a-arch/check.sarif")]
    public void DoesNotHold_ForAChangeSetWithOneChangedFile(string path)
        => Assert.False(EmptyChangeSet.Holds(new ChangeSet("origin/master", "abc123", [path])));

    [Fact]
    public void DoesNotHold_ForAChangeSetWithTwoChangedFiles()
        => Assert.False(EmptyChangeSet.Holds(new ChangeSet("origin/master", "abc123", ["a.txt", "b.txt"])));

    [Fact]
    public void Holds_RefusesANullChangeSet()
        => _ = Assert.Throws<ArgumentNullException>(() => EmptyChangeSet.Holds(null!));

    // The report the short-circuit writes is the writer's own result (the exit code), with one phase line under the
    // short-circuit's name on the named writer.
    [Fact]
    public void Report_ReturnsTheWritersResultAndWritesTheShortCircuitsPhaseLine()
    {
        using StringWriter error = new();
        int writes = 0;

        int exitCode = EmptyChangeSet.Report(
            () =>
            {
                writes++;
                return 0;
            },
            error);

        Assert.Equal((0, 1), (exitCode, writes));
        string line = Assert.Single(error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("phase: short-circuit-empty-change-set ", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sy11a-lint", "artifacts/sy11a-lint/")]
    [InlineData("sy11a-test", "artifacts/sy11a-test/")]
    [InlineData("sy11a-arch", "artifacts/sy11a-arch/")]
    public void RelativePrefixOf_IsTheToolsFolderUnderArtifacts(string tool, string expected)
        => Assert.Equal(expected, ToolArtifactsRoot.RelativePrefixOf(tool));

    // A tool name that is not one path segment would widen the root the run leaves out (`..` is the repository's parent,
    // `.` is all of artifacts/, a separator reaches another folder): refused.
    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("sy11a-test/run")]
    [InlineData("../sy11a-test")]
    [InlineData("sy11a-test\\run")]
    [InlineData("/")]
    [InlineData("\\")]
    public void RelativePrefixOf_RefusesANameThatIsNotOneSegment(string tool)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => ToolArtifactsRoot.RelativePrefixOf(tool));

        Assert.Equal("toolName", exception.ParamName);
        Assert.Contains("a tool name is one path segment", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void RelativePrefixOf_RefusesAnEmptyOrWhiteSpaceName(string tool)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => ToolArtifactsRoot.RelativePrefixOf(tool));

        Assert.Equal("toolName", exception.ParamName);
    }

    [Fact]
    public void RelativePrefixOf_RefusesANullName()
        => _ = Assert.Throws<ArgumentNullException>(() => ToolArtifactsRoot.RelativePrefixOf(null!));
}
