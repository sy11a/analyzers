using Sy11a.Gate.Affected;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The allow-list check of the git reader against the lists the shared library runs (#1219 item 5): the check takes
/// <c>GitChanges.CatFileBlobArguments</c>, <c>LsTreePathArguments</c> and <c>LsTreeFilesArguments</c> as they are, accepts the
/// leading global option <c>--literal-pathspecs</c> and no other, and refuses a list that names no command.
/// </summary>
public sealed class GitCliReaderGlobalOptionTests
{
    [Fact]
    public void EnsureAllowed_TakesTheCatFileBlobListTheLibraryRuns()
        => GitCliReader.EnsureAllowed(GitChanges.CatFileBlobArguments("abc123", "src/a.cs"));

    [Fact]
    public void EnsureAllowed_TakesTheLsTreePathListTheLibraryRuns()
        => GitCliReader.EnsureAllowed(GitChanges.LsTreePathArguments("abc123", "src/a.cs"));

    [Fact]
    public void EnsureAllowed_TakesTheLsTreeFilesListTheLibraryRuns()
        => GitCliReader.EnsureAllowed(GitChanges.LsTreeFilesArguments("abc123"));

    [Fact]
    public void EnsureAllowed_StillChecksTheOptionsAfterTheGlobalOption()
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(
            () => GitCliReader.EnsureAllowed(["--literal-pathspecs", "ls-tree", "--bogus", "a"]));

        Assert.Contains("is not an allowed option", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureAllowed_StillChecksTheCommandAfterTheGlobalOption()
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(
            () => GitCliReader.EnsureAllowed(["--literal-pathspecs", "status"]));

        Assert.Contains("is not an allowed command", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureAllowed_StillRequiresTheQuietRefOfSymbolicRefAfterTheGlobalOption()
    {
        _ = Assert.Throws<GitCommandRefusedException>(
            () => GitCliReader.EnsureAllowed(["--literal-pathspecs", "symbolic-ref", "HEAD"]));
    }

    [Theory]
    [InlineData("-c", "core.fsmonitor=x", "ls-tree", "a")]
    [InlineData("--git-dir=x", "ls-tree", "a")]
    [InlineData("--no-pager", "ls-tree", "a")]
    [InlineData("--exec-path=x", "ls-tree", "a")]
    [InlineData("--literal-pathspecs", "-c", "core.fsmonitor=x", "ls-tree", "a")]
    [InlineData("--literal-pathspecs", "--git-dir=x", "ls-tree", "a")]
    [InlineData("--literal-pathspecs=false", "ls-tree", "a")]
    public void EnsureAllowed_RefusesAnyOtherLeadingOption(params string[] arguments)
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(arguments));

    [Theory]
    [InlineData]
    [InlineData("--literal-pathspecs")]
    [InlineData("--literal-pathspecs", "--literal-pathspecs")]
    public void EnsureAllowed_RefusesAListWithNoCommand(params string[] arguments)
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(arguments));

        Assert.Contains("needs a command name", ex.Message, StringComparison.Ordinal);
    }
}
