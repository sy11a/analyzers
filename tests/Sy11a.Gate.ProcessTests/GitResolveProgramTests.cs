using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="GitExecutable.ResolveProgram"/> (#951): the full path of a program the gate starts (bwrap, tar, docker), found
/// by the rules of <see cref="GitExecutable.Resolve"/> (#921): the first PATH entry that is fully qualified and neither at nor
/// below the current directory or the repository root (lexically or after resolving links) and holds the program. Not found
/// is null; a name that holds a directory separator is refused. The PATH and the current directory are process wide: every
/// test sets both and puts them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class GitResolveProgramTests : IDisposable
{
    private const string Tool = "sy11a-resolve-program-tool";

    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-resolveprog-").FullName);

    public GitResolveProgramTests()
    {
        _ = Directory.CreateDirectory(Outside);
        _ = Directory.CreateDirectory(Cwd);
        _ = Directory.CreateDirectory(Path.Combine(Repository, ".git"));
        _ = Directory.CreateDirectory(Path.Combine(Repository, "bin"));
        Directory.SetCurrentDirectory(Cwd);
    }

    public static TheoryData<string> SkippedEntries => ["root-bin", "root", "empty", "dot", "relative", "dot-relative", "below-cwd", "link-into-root"];

    public static TheoryData<string> PathLookalikes => ["a/b", "/usr/bin/true", "../" + Tool, "./" + Tool, "bin/", "/"];

    private string Repository => Path.Combine(_base, "repo");

    private string Outside => Path.Combine(_base, "outside");

    private string Cwd => Path.Combine(_base, "cwd");

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private static string Plant(string directory, string name = Tool)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    // The PATH entry the name stands for, with the program planted where that entry leads and the current directory set the
    // way the entry needs. Each is an entry the rules must skip for the repository of this fixture.
    private string EntryWithTool(string name)
    {
        switch (name)
        {
            case "root-bin":
                {
                    _ = Plant(Path.Combine(Repository, "bin"));
                    return Path.Combine(Repository, "bin");
                }

            case "root":
                {
                    _ = Plant(Repository);
                    return Repository;
                }

            case "empty":
                {
                    _ = Plant(Repository);
                    Directory.SetCurrentDirectory(Repository);
                    return string.Empty;
                }

            case "dot":
                {
                    _ = Plant(Repository);
                    Directory.SetCurrentDirectory(Repository);
                    return ".";
                }

            case "relative":
                {
                    _ = Plant(Path.Combine(Repository, "bin"));
                    Directory.SetCurrentDirectory(Repository);
                    return "bin";
                }

            case "dot-relative":
                {
                    _ = Plant(Path.Combine(Repository, "bin"));
                    Directory.SetCurrentDirectory(Repository);
                    return "." + Path.DirectorySeparatorChar + "bin";
                }

            case "below-cwd":
                {
                    _ = Plant(Path.Combine(Cwd, "bin"));
                    return Path.Combine(Cwd, "bin");
                }

            case "link-into-root":
                {
                    _ = Plant(Path.Combine(Repository, "bin"));
                    string link = Path.Combine(_base, "link-bin");
                    _ = Directory.CreateSymbolicLink(link, Path.Combine(Repository, "bin"));
                    return link;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "unknown entry");
        }
    }

    [Fact]
    public void AProgramInATrustedDirectory_IsFoundByItsFullPath()
    {
        string planted = Plant(Outside);
        ProcessStateScope.SetPath(Outside);

        Assert.Equal(planted, GitExecutable.ResolveProgram(Tool, Repository), StringComparer.Ordinal);
    }

    [Fact]
    public void AProgramNoEntryHolds_IsNull()
    {
        ProcessStateScope.SetPath(Outside, Path.Combine(_base, "missing"));

        Assert.Null(GitExecutable.ResolveProgram(Tool, Repository));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AnUnsetOrEmptyPath_IsNull(string? path)
    {
        _ = Plant(Outside);
        Environment.SetEnvironmentVariable("PATH", path);

        Assert.Null(GitExecutable.ResolveProgram(Tool, Repository));
    }

    [Fact]
    public void WhenTwoTrustedDirectoriesHoldIt_TheFirstOneWins()
    {
        string second = Path.Combine(_base, "second");
        string first = Plant(Outside);
        _ = Plant(second);
        ProcessStateScope.SetPath(Outside, second);

        Assert.Equal(first, GitExecutable.ResolveProgram(Tool, Repository), StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(SkippedEntries))]
    public void AProgramBehindAnEntryThatIsNotTrusted_IsNotFound(string name)
    {
        string entry = EntryWithTool(name);
        ProcessStateScope.SetPath(entry);

        Assert.Null(GitExecutable.ResolveProgram(Tool, Repository));
    }

    [Theory]
    [MemberData(nameof(SkippedEntries))]
    public void AProgramBehindAnEntryThatIsNotTrusted_LeavesTheTrustedOneAfterIt(string name)
    {
        string entry = EntryWithTool(name);
        string trusted = Plant(Outside);
        ProcessStateScope.SetPath(entry, Outside);

        Assert.Equal(trusted, GitExecutable.ResolveProgram(Tool, Repository), StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(PathLookalikes))]
    public void ANameThatHoldsADirectorySeparator_IsRefused(string name)
    {
        _ = Plant(Outside);
        ProcessStateScope.SetPath(Outside);

        _ = Assert.Throws<ArgumentException>(() => GitExecutable.ResolveProgram(name, Repository));
    }

    [Fact]
    public void AnEmptyName_IsRefused()
    {
        ProcessStateScope.SetPath(Outside);

        _ = Assert.ThrowsAny<ArgumentException>(() => GitExecutable.ResolveProgram(string.Empty, Repository));
    }

    [Fact]
    public void ForGit_ItIsTheAnswerOfResolve()
    {
        string trusted = Plant(Outside, "git");
        _ = Plant(Path.Combine(Repository, "bin"), "git");
        ProcessStateScope.SetPath(Path.Combine(Repository, "bin"), Outside);

        Assert.Equal(trusted, GitExecutable.Resolve(Repository), StringComparer.Ordinal);
        Assert.Equal(GitExecutable.Resolve(Repository), GitExecutable.ResolveProgram("git", Repository), StringComparer.Ordinal);
    }

    [Fact]
    public void ForGitNoEntryHolds_BothAreNull()
    {
        _ = Plant(Path.Combine(Repository, "bin"), "git");
        ProcessStateScope.SetPath(Path.Combine(Repository, "bin"), Outside);

        Assert.Null(GitExecutable.Resolve(Repository));
        Assert.Null(GitExecutable.ResolveProgram("git", Repository));
    }

    [Fact]
    public void WithoutARepositoryRoot_OnlyTheCurrentDirectoryAndTheNotQualifiedAreSkipped()
    {
        string inRepository = Plant(Path.Combine(Repository, "bin"));
        ProcessStateScope.SetPath(Path.Combine(Cwd, "bin"), "bin", string.Empty, Path.Combine(Repository, "bin"));
        _ = Plant(Path.Combine(Cwd, "bin"));

        Assert.Equal(inRepository, GitExecutable.ResolveProgram(Tool), StringComparer.Ordinal);
    }

    [Fact]
    public void ARepositoryRootBelowTheGitDirectory_IsWalkedUpToTheCheckout()
    {
        _ = Plant(Path.Combine(Repository, "bin"));
        string deep = Directory.CreateDirectory(Path.Combine(Repository, "sub", "deep")).FullName;
        ProcessStateScope.SetPath(Path.Combine(Repository, "bin"));

        Assert.Null(GitExecutable.ResolveProgram(Tool, deep));
    }
}
