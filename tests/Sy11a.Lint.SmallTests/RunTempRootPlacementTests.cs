using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Cli;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1379: check mode refuses a run temp root that equals or lies under the repository or the build working directory - both
/// writable binds of the restore and the build sandboxes - compared by the real paths (links resolved), and refuses a temp
/// root it cannot resolve, fail closed. The refusal is the sandbox's, so it holds on the sandboxed platform only.
/// </summary>
public sealed class RunTempRootPlacementTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-tmproot-").FullName;

    private readonly string _repository;

    public RunTempRootPlacementTests() => _repository = Dir("repo");

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private static void RequireSandboxedPlatform() =>
        Assert.SkipUnless(BuildSandboxProbe.IsSupportedPlatform, "the refusal belongs to the build sandbox, which is Linux only");

    private string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_base, .. parts])).FullName;

    // The refusal of a temp root that lies under a writable root (the repository unless the row names another working
    // directory): it names the temp root, then the root with what it is.
    private string AssertRefusedUnder(string tempRoot, string what, string root, string? workingDirectory = null)
    {
        RequireSandboxedPlatform();
        string? refusal = RunTempRootPlacement.CheckModeRefusal(tempRoot, _repository, workingDirectory ?? _repository);
        Assert.NotNull(refusal);
        Assert.StartsWith($"the run's temp root {tempRoot} is or lies under {what} {root},", refusal, StringComparison.Ordinal);
        return refusal;
    }

    [Fact]
    public void ATempRootThatIsTheRepository_IsRefusedNamingBoth()
    {
        string refusal = AssertRefusedUnder(_repository, "the repository", _repository);

        Assert.Contains("a root the restore or build sandbox may bind writable;", refusal, StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1379)", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ATempRootUnderTheRepository_IsRefused() =>
        _ = AssertRefusedUnder(Dir("repo", "tmp", "sy11a-lint-run"), "the repository", _repository);

    [Fact]
    public void ATempRootUnderTheBuildWorkingDirectoryOutsideTheRepository_IsRefusedNamingTheWorkingDirectory()
    {
        string workingDirectory = Dir("work");

        _ = AssertRefusedUnder(Dir("work", "sy11a-lint-run"), "the build working directory", workingDirectory, workingDirectory);
    }

    [Fact]
    public void ASiblingTempRoot_IsNotRefused()
    {
        RequireSandboxedPlatform();

        Assert.Null(RunTempRootPlacement.CheckModeRefusal(Dir("repo-tmp", "sy11a-lint-run"), _repository, _repository));
    }

    [Fact]
    public void ATempRootSpelledThroughALinkIntoTheRepository_IsRefused()
    {
        RequireSandboxedPlatform();
        string link = Path.Combine(_base, "tmp-link");
        _ = Directory.CreateSymbolicLink(link, Dir("repo", "tmp"));

        _ = AssertRefusedUnder(Directory.CreateDirectory(Path.Combine(link, "sy11a-lint-run")).FullName, "the repository", _repository);
    }

    [Fact]
    public void ATempRootUnderALinkCycle_IsTheCannotBeResolvedRefusal()
    {
        RequireSandboxedPlatform();
        string tempRoot = Path.Combine(LinkCycle.In(Dir("cycle")), "sy11a-lint-run");

        string? refusal = RunTempRootPlacement.CheckModeRefusal(tempRoot, _repository, _repository);

        Assert.StartsWith($"the run's temp root {tempRoot} cannot be resolved (", refusal, StringComparison.Ordinal);
        Assert.Contains("so it refuses the run;", refusal, StringComparison.Ordinal);
    }

    // #1379: a link at the path, to the target; returns the link's path.
    private string Link(string name, string target) => Directory.CreateSymbolicLink(Path.Combine(_base, name), target).FullName;

    // #1379: the restore's request over the fixture repository: the packages root and the SDK outside it and outside the
    // home the refusal is handed, so the packages root counts as a writable root.
    private BuildRequest Request()
    {
        string sdk = Dir("sdk");
        return BuildRequestBuilder.Full(_repository, Path.Combine(sdk, "dotnet"), new TrustRoots(Dir("packages"), sdk, sdkVersion: null, _repository));
    }

    // #1379: TMPDIR spelled <repo>/tmp, tmp a link out of the repository: the run's temp root (under the resolved TMPDIR)
    // lies outside, but the link sits inside a writable root and could be repointed from the sandbox, so both entries
    // refuse naming the spelled TMPDIR and the repository. The trailing separator is Path.GetTempPath()'s own spelling.
    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void ATempDirectorySpelledThroughALinkInTheRepository_IsRefusedByBothEntriesNamingTheSpelling(string trailing)
    {
        RequireSandboxedPlatform();
        string spelled = Directory.CreateSymbolicLink(Path.Combine(_repository, "tmp"), Dir("outside")).FullName + trailing;
        string tempRoot = Dir("outside", "sy11a-lint-run");
        string expected = $"the temp directory {spelled} (TMPDIR) is spelled at or under the repository {_repository}, a root the restore or build sandbox may bind writable;";

        string? check = RunTempRootPlacement.CheckModeRefusal(tempRoot, _repository, _repository, spelled);
        string? restore = RunTempRootPlacement.RestoreRefusal(Request(), tempRoot, Dir("home"), spelled);

        Assert.StartsWith(expected, check, StringComparison.Ordinal);
        Assert.StartsWith(expected, restore, StringComparison.Ordinal);
    }

    // #1379: TMPDIR resolves through a link inside the repository midway - outside link -> repo link -> outside target. The
    // resolved TMPDIR (where the temp root is created) is the outside target, the spelling names no repository path, yet
    // the repository's link on the way could be repointed from the sandbox.
    [Fact]
    public void ATempDirectoryResolvedThroughALinkInsideTheRepositoryMidway_IsRefused()
    {
        RequireSandboxedPlatform();
        string repositoryLink = Directory.CreateSymbolicLink(Path.Combine(_repository, "hop"), Dir("target")).FullName;
        string spelled = Link("tmp-link", repositoryLink);
        Assert.Null(RunTempRootPlacement.ResolveTempDirectory(spelled, out string resolved));
        string tempRoot = Directory.CreateDirectory(Path.Combine(resolved, "sy11a-lint-run")).FullName;

        Assert.Contains(_repository, RunTempRootPlacement.CheckModeRefusal(tempRoot, _repository, _repository, spelled), StringComparison.Ordinal);
        Assert.Contains(_repository, RunTempRootPlacement.RestoreRefusal(Request(), tempRoot, Dir("home"), spelled), StringComparison.Ordinal);
    }

    // #1379: a `..` after a link is resolved lexically by the path walk, not the way the kernel does, so a TMPDIR spelled
    // with one is refused before any resolution.
    [Fact]
    public void ATempDirectoryWithADotDotAfterALink_IsTheUntrustedSpellingRefusal()
    {
        RequireSandboxedPlatform();
        string spelled = Path.Combine(Link("l", Dir("deep", "er")), "..", "x");

        string? refusal = RunTempRootPlacement.ResolveTempDirectory(spelled, out string resolved);

        Assert.StartsWith($"the temp directory {spelled} (TMPDIR) contains a '.' or '..' segment; the gate does not create its own run tree under a spelling it cannot resolve the way the kernel does,", refusal, StringComparison.Ordinal);
        Assert.Empty(resolved);
    }

    [Fact]
    public void ATempDirectoryUnderALinkCycle_IsTheCannotBeResolvedRefusal()
    {
        RequireSandboxedPlatform();
        string spelled = Path.Combine(LinkCycle.In(Dir("cycle")), "tmp");

        string? refusal = RunTempRootPlacement.ResolveTempDirectory(spelled, out string resolved);

        Assert.StartsWith($"the temp directory {spelled} (TMPDIR) cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know where its own run tree would live,", refusal, StringComparison.Ordinal);
        Assert.Empty(resolved);
    }

    // #1379: a plain TMPDIR outside every writable root, and one spelled through a link outside them, pass both entries;
    // the run's temp root is created under the RESOLVED directory, never under the link.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATempDirectoryOutsideEveryWritableRoot_PassesAndTheTempRootLivesUnderTheResolvedDirectory(bool throughALink)
    {
        RequireSandboxedPlatform();
        string real = Dir("plain-tmp");
        string spelled = throughALink ? Link("plain-link", real) : real;

        Assert.Null(RunTempRootPlacement.ResolveTempDirectory(spelled, out string resolved));
        string tempRoot = CheckCommand.CreateTempRoot(resolved);

        Assert.Equal(PathHelper.ResolveFinal(real), resolved);
        Assert.Equal(resolved, Path.GetDirectoryName(tempRoot));
        Assert.StartsWith("sy11a-lint-", Path.GetFileName(tempRoot), StringComparison.Ordinal);
        Assert.True(Directory.Exists(tempRoot));
        Assert.Null(RunTempRootPlacement.CheckModeRefusal(tempRoot, _repository, _repository, spelled));
        Assert.Null(RunTempRootPlacement.RestoreRefusal(Request(), tempRoot, Dir("home"), spelled));
    }
}
