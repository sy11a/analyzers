using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The PATH a gate's git child runs with (#921): <see cref="GitExecutable.SafePath"/> keeps the process PATH's entries in
/// order and drops the empty, the not fully qualified, those at or below the current directory or the repository root
/// (lexically or after resolving links) and the links that cannot be resolved; an unset PATH is the empty string. The rules
/// are <see cref="GitExecutable.Resolve"/>'s own. The PATH and the current directory are process wide: every test sets both
/// and puts them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitSafePathTests : IDisposable
{
    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-safepath-").FullName);

    public GitSafePathTests()
    {
        _ = Directory.CreateDirectory(Outside);
        _ = Directory.CreateDirectory(Cwd);
        Directory.SetCurrentDirectory(Cwd);
    }

    private static readonly string[] _droppedNames =
    [
        "empty",
        "dot",
        "relative",
        "dot-relative",
        "root",
        "root-bin",
        "below-root",
        "cwd",
        "below-cwd",
        "link-into-root",
        "link-below-root",
        "unresolvable-link",
    ];

    public static TheoryData<string> DroppedEntries => [.. _droppedNames];

    public static TheoryData<string> Methods => [nameof(GitEnvironment.Apply), nameof(GitEnvironment.ApplyAllowingFetch), nameof(GitEnvironment.ApplyEnvironment)];

    private static string GitName => OperatingSystem.IsWindows() ? "git.exe" : "git";

    private string Repository => Path.Combine(_base, "repo");

    private string Outside => Path.Combine(_base, "outside");

    private string Cwd => Path.Combine(_base, "cwd");

    private string Tools => Path.Combine(_base, "tools");

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private static void SkipWithoutSymbolicLinks()
        => Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

    private void CreateRepository()
    {
        _ = Directory.CreateDirectory(Path.Combine(Repository, ".git"));
        _ = Directory.CreateDirectory(Path.Combine(Repository, "bin"));
        _ = Directory.CreateDirectory(Path.Combine(Repository, "sub", "deep"));
    }

    private string Link(string name, string target)
    {
        string link = Path.Combine(_base, name);
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    // The PATH entry the name stands for. Each is an entry SafePath must drop for the repository of this fixture.
    private string EntryFor(string name)
    {
        CreateRepository();
        _ = Directory.CreateDirectory(Path.Combine(Cwd, "bin"));
        switch (name)
        {
            case "empty":
                return string.Empty;
            case "dot":
                return ".";
            case "relative":
                return "bin";
            case "dot-relative":
                return "." + Path.DirectorySeparatorChar + "bin";
            case "root":
                return Repository;
            case "root-bin":
                return Path.Combine(Repository, "bin");
            case "below-root":
                return Path.Combine(Repository, "sub", "deep");
            case "cwd":
                return Cwd;
            case "below-cwd":
                return Path.Combine(Cwd, "bin");
            case "link-into-root":
                {
                    SkipWithoutSymbolicLinks();
                    return Link("link-root", Repository);
                }

            case "link-below-root":
                {
                    SkipWithoutSymbolicLinks();
                    return Link("link-bin", Path.Combine(Repository, "bin"));
                }

            case "unresolvable-link":
                {
                    SkipWithoutSymbolicLinks();
                    _ = Directory.CreateSymbolicLink(Path.Combine(_base, "loop-a"), Path.Combine(_base, "loop-b"));
                    _ = Directory.CreateSymbolicLink(Path.Combine(_base, "loop-b"), Path.Combine(_base, "loop-a"));
                    return Path.Combine(_base, "loop-a", "bin");
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "unknown entry");
        }
    }

    [Theory]
    [MemberData(nameof(DroppedEntries))]
    public void AnEntryThatIsNotSafeIsDropped_TheOutsideOneAfterItIsKept(string name)
    {
        string entry = EntryFor(name);
        ProcessStateScope.SetPath(entry, Outside);

        Assert.Equal(Outside, GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    // The trusted fallback of a PATH that filters to empty: /usr/bin then /bin (the system directory on Windows), each as the
    // real directory the rules check, so a host where /bin links to /usr/bin keeps both as /usr/bin.
    private static string Fallback()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fallback is the system directory on Windows");
        return string.Join(Path.PathSeparator, RealPath.Of("/usr/bin"), RealPath.Of("/bin"));
    }

    private static void ApplyMethod(string method, ProcessStartInfo startInfo, string root)
    {
        if (method is nameof(GitEnvironment.Apply))
        {
            GitEnvironment.Apply(startInfo, root);
        }
        else if (method is nameof(GitEnvironment.ApplyAllowingFetch))
        {
            GitEnvironment.ApplyAllowingFetch(startInfo, root);
        }
        else
        {
            GitEnvironment.ApplyEnvironment(startInfo, root);
        }
    }

    [Fact]
    public void WhenEveryEntryIsDropped_ThePathIsTheTrustedFallback()
    {
        string[] entries = [.. _droppedNames.Select(name => EntryFor(name))];
        ProcessStateScope.SetPath(entries);

        Assert.Equal(Fallback(), GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    [Fact]
    public void OutsideEntriesAreKeptInTheirOrder()
    {
        string first = Path.Combine(_base, "zeta");
        string second = Path.Combine(_base, "alpha");
        string third = Path.Combine(_base, "mid");
        foreach (string directory in new[] { first, second, third })
        {
            _ = Directory.CreateDirectory(directory);
        }

        ProcessStateScope.SetPath(first, EntryFor("root-bin"), second, EntryFor("empty"), third, EntryFor("cwd"));

        Assert.Equal(string.Join(Path.PathSeparator, first, second, third), GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    [Fact]
    public void AnOutsideEntryHoldingNoGitIsKept()
    {
        ProcessStateScope.SetPath(Outside);

        Assert.Equal(Outside, GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    [Fact]
    public void ALinkOutsideThatPointsOutsideIsKept()
    {
        SkipWithoutSymbolicLinks();
        string link = Link("tools-link", Outside);
        ProcessStateScope.SetPath(link);

        string safe = GitExecutable.SafePath(Repository);

        Assert.Contains(safe, new[] { link, Outside }, StringComparer.Ordinal);
    }

    [Fact]
    public void WithoutARepositoryRoot_OnlyTheCurrentDirectoryAndTheNotQualifiedAreDropped()
    {
        string bin = EntryFor("root-bin");
        ProcessStateScope.SetPath(string.Empty, bin, Cwd, Outside);

        Assert.Equal(string.Join(Path.PathSeparator, bin, Outside), GitExecutable.SafePath(), StringComparer.Ordinal);
    }

    [Fact]
    public void AnUnsetPathIsTheTrustedFallback()
    {
        Environment.SetEnvironmentVariable("PATH", value: null);

        Assert.Equal(Fallback(), GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    [Fact]
    public void AnEmptyPathIsTheTrustedFallback()
    {
        Environment.SetEnvironmentVariable("PATH", string.Empty);

        Assert.Equal(Fallback(), GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(DroppedEntries))]
    public void AGitPlantedInADroppedEntryIsNeverTheOneResolveAnswers(string name)
    {
        string entry = EntryFor(name);
        if (entry.Length > 0 && Path.IsPathFullyQualified(entry))
        {
            PlantGitBehind(entry);
        }
        else
        {
            _ = PlantedGit.Plant(Cwd, "#!/bin/sh\nexit 0\n");
            _ = PlantedGit.Plant(Path.Combine(Cwd, "bin"), "#!/bin/sh\nexit 0\n");
        }

        string toolsGit = PlantedGit.Plant(Tools, "#!/bin/sh\nexit 0\n");
        ProcessStateScope.SetPath(entry, Tools);

        Assert.Equal(toolsGit, GitExecutable.Resolve(Repository), StringComparer.Ordinal);
        Assert.Equal(Tools, GitExecutable.SafePath(Repository), StringComparer.Ordinal);
    }

    // A git in the directory the entry leads to; an unresolvable entry leads nowhere, so there is nothing to plant.
    private static void PlantGitBehind(string entry)
    {
        try
        {
            if (Directory.Exists(entry))
            {
                _ = PlantedGit.Plant(entry, "#!/bin/sh\nexit 0\n");
            }
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void TheApplyMethodsSetExactlyTheSafePathOfTheRoot(string method)
    {
        CreateRepository();
        ProcessStateScope.SetPath(string.Empty, Path.Combine(Repository, "bin"), Outside, Cwd, Tools);
        ProcessStartInfo startInfo = new("git") { UseShellExecute = false };
        startInfo.Environment["PATH"] = "inherited-before-apply";

        switch (method)
        {
            case nameof(GitEnvironment.Apply):
                {
                    GitEnvironment.Apply(startInfo, Repository);
                    break;
                }

            case nameof(GitEnvironment.ApplyAllowingFetch):
                {
                    GitEnvironment.ApplyAllowingFetch(startInfo, Repository);
                    break;
                }

            default:
                {
                    GitEnvironment.ApplyEnvironment(startInfo, Repository);
                    break;
                }
        }

        string expected = string.Join(Path.PathSeparator, Outside, Tools);
        Assert.Equal(expected, GitExecutable.SafePath(Repository), StringComparer.Ordinal);
        Assert.Equal(expected, startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    [Fact]
    public void AnEntryWhoseDotDotLeadsThroughALinkIntoTheRepositoryIsNeverKept()
    {
        SkipWithoutSymbolicLinks();
        string entry = DotDotThroughLink();
        ProcessStateScope.SetPath(entry, Tools);

        AssertNoEntryReachesTheRepository(GitExecutable.SafePath(Repository));
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void TheDotDotThroughALinkEntryDoesNotReachTheRepositoryInThePathAnApplyMethodSets(string method)
    {
        SkipWithoutSymbolicLinks();
        ProcessStateScope.SetPath(DotDotThroughLink(), Tools);
        ProcessStartInfo startInfo = new("git") { UseShellExecute = false };

        if (method is nameof(GitEnvironment.Apply))
        {
            GitEnvironment.Apply(startInfo, Repository);
        }
        else if (method is nameof(GitEnvironment.ApplyAllowingFetch))
        {
            GitEnvironment.ApplyAllowingFetch(startInfo, Repository);
        }
        else
        {
            GitEnvironment.ApplyEnvironment(startInfo, Repository);
        }

        AssertNoEntryReachesTheRepository(startInfo.Environment["PATH"]!);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void WhenEveryEntryIsDropped_TheStartInfoHasTheTrustedFallbackAfterAnApplyMethod(string method)
    {
        CreateRepository();
        ProcessStateScope.SetPath(string.Empty, Path.Combine(Repository, "bin"), Cwd, ".");
        ProcessStartInfo startInfo = new("git") { UseShellExecute = false };
        Assert.True(startInfo.Environment.ContainsKey("PATH"), "the start info does not inherit the PATH it is to lose");

        ApplyMethod(method, startInfo, Repository);

        Assert.Equal(Fallback(), startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void WhenThePathIsUnset_TheStartInfoHasTheTrustedFallbackAfterAnApplyMethod(string method)
    {
        CreateRepository();
        Environment.SetEnvironmentVariable("PATH", value: null);
        ProcessStartInfo startInfo = new("git") { UseShellExecute = false };
        startInfo.Environment["PATH"] = "inherited-before-apply";

        ApplyMethod(method, startInfo, Repository);

        Assert.Equal(Fallback(), startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    // The root "/" is a parent of every entry, the fallback's too: nothing is left to keep, and the last resort is the
    // sentinel PATH that searches nothing.
    [Theory]
    [MemberData(nameof(Methods))]
    public void WhenEvenTheFallbackIsDropped_TheStartInfoHasTheDevNullSentinelAfterAnApplyMethod(string method)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no /dev/null: the variable is removed there");
        ProcessStateScope.SetPath("/usr/bin", "/bin", Outside);
        ProcessStartInfo startInfo = new("git") { UseShellExecute = false };

        ApplyMethod(method, startInfo, "/");

        Assert.Equal(string.Empty, GitExecutable.SafePath("/"), StringComparer.Ordinal);
        Assert.Equal("/dev/null", startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    // #921 M2: <base>/outside/l2 leads to the directory "<base>/a:<repo>/bin", whose name holds the PATH separator. Kept as
    // it is, the entry splits into <base>/a and <repo>/bin and a lookup by name runs the repository's file.
    private string SeparatorLink()
    {
        CreateRepository();
        string target = Path.Combine(_base, "a" + Path.PathSeparator + Path.Combine(Repository, "bin"));
        _ = Directory.CreateDirectory(target);
        string link = Path.Combine(Outside, "l2");
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    private void AssertNothingAtOrBelowTheRepository(string path)
    {
        foreach (string kept in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.False(
                string.Equals(kept, Repository, StringComparison.Ordinal)
                || kept.StartsWith(Repository + Path.DirectorySeparatorChar, StringComparison.Ordinal),
                kept + " is at or below the repository");
        }
    }

    [Fact]
    public void ALinkWhoseTargetNameHoldsThePathSeparatorIsDropped()
    {
        SkipWithoutSymbolicLinks();
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the separator is not a legal file name character on Windows");
        string link = SeparatorLink();
        ProcessStateScope.SetPath(link, Tools);

        string safe = GitExecutable.SafePath(Repository);

        Assert.Equal(Tools, safe, StringComparer.Ordinal);
        AssertNothingAtOrBelowTheRepository(safe);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void TheSeparatorLinkIsNotInThePathAnApplyMethodSets(string method)
    {
        SkipWithoutSymbolicLinks();
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the separator is not a legal file name character on Windows");
        ProcessStateScope.SetPath(SeparatorLink(), Tools);
        ProcessStartInfo startInfo = new("git") { UseShellExecute = false };

        if (method is nameof(GitEnvironment.Apply))
        {
            GitEnvironment.Apply(startInfo, Repository);
        }
        else if (method is nameof(GitEnvironment.ApplyAllowingFetch))
        {
            GitEnvironment.ApplyAllowingFetch(startInfo, Repository);
        }
        else
        {
            GitEnvironment.ApplyEnvironment(startInfo, Repository);
        }

        string path = startInfo.Environment["PATH"]!;
        Assert.Equal(Tools, path, StringComparer.Ordinal);
        AssertNothingAtOrBelowTheRepository(path);
    }

    // <base>/outside2/bin exists outside the repository; <base>/outside2/link leads to <repo>/sub. The entry
    // <base>/outside2/link/../bin is <base>/outside2/bin lexically, but the kernel resolves the ".." after the link: it is
    // <repo>/bin. A file planted there is found through the entry.
    private string DotDotThroughLink()
    {
        CreateRepository();
        string outside = Path.Combine(_base, "outside2");
        _ = Directory.CreateDirectory(Path.Combine(outside, "bin"));
        _ = Directory.CreateSymbolicLink(Path.Combine(outside, "link"), Path.Combine(Repository, "sub"));
        File.WriteAllText(Path.Combine(Repository, "bin", "planted-tool"), "x");
        return Path.Combine(outside, "link", "..", "bin");
    }

    private void AssertNoEntryReachesTheRepository(string path)
    {
        string outsideBin = Path.Combine(_base, "outside2", "bin");
        foreach (string kept in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.False(File.Exists(Path.Combine(kept, "planted-tool")), "a lookup in " + kept + " reaches the repository's bin");
            Assert.DoesNotContain(".." + Path.DirectorySeparatorChar, kept, StringComparison.Ordinal);
            if (kept.Contains("outside2", StringComparison.Ordinal))
            {
                Assert.Equal(outsideBin, kept, StringComparer.Ordinal);
            }
        }
    }
}
