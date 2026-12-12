using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The #1023 invariant over the BUILD plan's real argument list (decision 0009, the maintainer's ruling of 2026-11-08):
/// no bind of the build sandbox makes a real-$HOME path writable. Every writable bind whose destination lies at or under
/// the $HOME has a source under the run's temp root (a per-run throwaway), the M-3 echo is a read-only bind, and the
/// $HOME itself is never bound writably.
/// </summary>
public sealed partial class RestoreHomeSandboxPlanTests
{
    // The bwrap switches that make their destination writable: one set for the destinations list and the invariant.
    private static readonly string[] _writableFlags = ["--bind", "--dev-bind", "--bind-try"];

    // The warm home: no throwaway of the three paths and, since N13 item 6, no http-cache cover either: the build's NuGet
    // writes its cache into the run's own directory, so the empty per-run fallback the restore mounts is not in the list.
    [Fact]
    public void TheBuildPlanOnAWarmHome_MakesNoRealHomePathWritable()
    {
        _ = CreateHttpCache();
        WarmThePathsBesideTheHttpCache();
        _ = Directory.CreateDirectory(Path.Combine(_root, "packages"));
        RestoreHome home = Prepare();
        Assert.Empty(home.ThrowawayBinds);
        Assert.NotNull(home.HttpCacheThrowaway);

        List<string> list = BuildArguments(PlanBuild(Request(), home));

        AssertNoRealHomePathWritable(list);
        Assert.Empty(IndexesOfBind(list, "--bind", home.HttpCacheThrowaway.Source, home.HttpCacheThrowaway.Destination));
        Assert.DoesNotContain(home.HttpCacheThrowaway.Source, list, StringComparer.Ordinal);
    }

    // The cold home with the covering .nuget throwaway: the echo is the read-only bind, and no writable bind names the
    // throwaway as a source.
    [Fact]
    public void TheBuildPlanOnAColdHomeWithTheEcho_BindsTheEchoReadOnlyAndMakesNoRealHomePathWritable()
    {
        (_, RestoreHome home, BuildRequest request) = PrepareNuGetRun(createPackages: false, warm: false);
        ThrowawayBind echo = Assert.IsType<ThrowawayBind>(home.PackagesThrowaway);

        List<string> list = BuildArguments(PlanBuild(request, home));

        AssertNoRealHomePathWritable(list);
        _ = Assert.Single(IndexesOfBind(list, "--ro-bind", echo.Source, echo.Destination));
        Assert.Empty(IndexesOfBind(list, "--bind", echo.Source, echo.Destination));
        Assert.DoesNotContain(echo.Destination, WritableDestinations(list), StringComparer.Ordinal);
    }

    // A home that carries the http-cache cover (the overlay, or the empty per-run throwaway): the build plan drops the
    // cover (N13 item 6), so no overlay or throwaway of the cache reaches the build list and no real home path is writable.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheBuildPlanOfAHomeWithTheHttpCacheCover_MountsNoCoverAndMakesNoRealHomePathWritable(bool overlay)
    {
        string cache = CreateHttpCache();
        _ = Directory.CreateDirectory(Path.Combine(_root, "packages"));
        string emptyCover = Directory.CreateDirectory(Path.Combine(_runDirectory, "restore-home", "http-cache")).FullName;
        RestoreHome home = overlay
            ? new RestoreHome(_home, [], HttpCacheOverlay: new ThrowawayBind(cache, cache))
            : new RestoreHome(_home, [], HttpCacheThrowaway: new ThrowawayBind(emptyCover, cache));

        List<string> list = BuildArguments(PlanBuild(Request(), home));

        AssertNoRealHomePathWritable(list);
        Assert.DoesNotContain("--tmp-overlay", list, StringComparer.Ordinal);
        Assert.DoesNotContain("--overlay-src", list, StringComparer.Ordinal);
        Assert.DoesNotContain(emptyCover, list, StringComparer.Ordinal);
    }

    // The build working directory is bound writable as it is: under the real $HOME, outside the repository and
    // outside the run directory it would make a real-$HOME path writable (`cd ~/.local/bin && sy11a-lint check
    // /abs/repo`), so both plans refuse it at plan time, naming the path (the Opus final of PR #1212, MAJOR 2).
    [Fact]
    public void AWorkingDirectoryUnderTheHomeOutsideTheRepository_IsRefusedByBothPlans()
    {
        string workingDirectory = Directory.CreateDirectory(Path.Combine(_home, ".local", "bin")).FullName;
        RestoreHome home = Prepare();
        BuildRequest request = Request(workingDirectory: workingDirectory);

        BuildSandboxException build = RefuseBuild(request, home);
        BuildSandboxException restore = RefuseRestore(request, home);

        AssertMentions(build, workingDirectory, "the build sandbox", "outside $HOME");
        AssertMentions(restore, workingDirectory, "the restore sandbox", "outside $HOME");
    }

    // The two sanctioned writable places under $HOME: a working directory inside the repository (the checkout lies
    // under $HOME) and one inside the run directory.
    [Fact]
    public void AWorkingDirectoryInsideTheRepositoryOrTheRunDirectoryUnderTheHome_IsAllowed()
    {
        string repository = Directory.CreateDirectory(Path.Combine(_home, "repo")).FullName;
        string runDirectory = Directory.CreateDirectory(Path.Combine(_home, "run")).FullName;
        RestoreHome home = Prepare();

        BuildSandbox inRepository = PlanBuild(Request(repository: repository, workingDirectory: Directory.CreateDirectory(Path.Combine(repository, "sub")).FullName), home);
        string inRun = Directory.CreateDirectory(Path.Combine(runDirectory, "sub")).FullName;
        BuildSandbox inRunDirectory = BuildSandboxPlan.For(Request(workingDirectory: inRun), runDirectory, AnyBubblewrap, home);

        Assert.Contains(repository, inRepository.WritablePaths, StringComparer.Ordinal);
        Assert.Contains(inRun, inRunDirectory.WritablePaths, StringComparer.Ordinal);
    }

    // #1220 item 8: a working directory that cannot be resolved (a link loop) is refused, and the refusal names the
    // working directory as the path that did not resolve, not "it or $HOME". The writable-root guard meets it first
    // (the working directory is a writable root), so that is the refusal the row reads.
    [Fact]
    public void AWorkingDirectoryThatCannotBeResolved_IsRefusedNamingIt()
    {
        string loop = Path.Combine(_root, "loop");
        _ = File.CreateSymbolicLink(loop, loop);
        string workingDirectory = Path.Combine(loop, "sub");
        RestoreHome home = Prepare();

        BuildSandboxException build = RefuseBuild(Request(workingDirectory: workingDirectory), home);

        AssertMentions(build, $"sandbox writable root {workingDirectory} (the build working directory) cannot be resolved", "the build sandbox");
        AssertNotMentions(build, $"$HOME ({_home}) cannot be resolved");
        AssertNotMentions(build, " or $HOME");
    }

    // #1220 item 8: a $HOME that cannot be resolved is the path named, not the working directory.
    [Fact]
    public void AHomeThatCannotBeResolved_IsRefusedNamingTheHome()
    {
        string loop = Path.Combine(_root, "home-loop");
        _ = File.CreateSymbolicLink(loop, loop);
        string workingDirectory = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        RestoreHome home = new(loop, []);

        BuildSandboxException build = RefuseBuild(Request(workingDirectory: workingDirectory), home);

        AssertMentions(build, $"$HOME ({loop}) cannot be resolved", "the build sandbox");
        AssertNotMentions(build, " or $HOME");
        Assert.StartsWith($"$HOME ({loop}) cannot be resolved", build.Message, StringComparison.Ordinal);
    }

    // #1220 item 8 allowed a working directory in the run directory when the run directory was spelled through a link and
    // the working directory was its real path (getcwd). Since #1404 the run directory itself must resolve as spelled - the
    // plan binds it writable by that spelling in every sandbox, and a swapped link would reach what it names - so the plan
    // refuses the linked run directory before the working directory's exemption matters, fail closed.
    [Fact]
    public void AWorkingDirectoryInTheRunDirectoryReachedThroughALink_IsRefusedForTheLinkedRunDirectory()
    {
        string realRun = Directory.CreateDirectory(Path.Combine(_home, "run-real")).FullName;
        string linkedRun = Path.Combine(_home, "run-link");
        _ = Directory.CreateSymbolicLink(linkedRun, realRun);
        string workingDirectory = Directory.CreateDirectory(Path.Combine(realRun, "sub")).FullName;
        RestoreHome home = Prepare();

        BuildSandboxException build = RefuseBuild(Request(workingDirectory: workingDirectory), home, linkedRun);

        AssertMentions(build, $"the run directory {linkedRun} resolves to {PathHelper.ResolveFinal(realRun)}, not to its own spelling", "the build sandbox", "#1404");
    }

    // The production layout: the checkout and the run directory under the real $HOME. The writable destinations under
    // $HOME are then EXACTLY the repository and the run directory - no http-cache cover (N13 item 6), nothing else.
    [Fact]
    public void TheBuildPlanWithTheRepositoryAndTheRunDirectoryUnderTheHome_MakesNoOtherHomePathWritable()
    {
        string cache = CreateHttpCache();
        WarmThePathsBesideTheHttpCache();
        _ = Directory.CreateDirectory(Path.Combine(_root, "packages"));
        string repository = Directory.CreateDirectory(Path.Combine(_home, "repo")).FullName;
        string runDirectory = Directory.CreateDirectory(Path.Combine(_home, "run")).FullName;
        RestoreHome home = Prepare();
        ThrowawayBind cover = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);
        BuildSandbox build = BuildSandboxPlan.For(Request(repository: repository, workingDirectory: repository), runDirectory, AnyBubblewrap, home);

        List<string> list = BuildArguments(build, repository);

        AssertNoRealHomePathWritable(list, repository, runDirectory);
        Assert.Equal(
            [repository, runDirectory],
            [.. WritableDestinations(list).Where(destination => BuildSandboxPlan.PathEqualsOrUnder(destination, _home)).Order(StringComparer.Ordinal)]);
        Assert.Equal(cache, cover.Destination);
        Assert.DoesNotContain(cache, WritableDestinations(list), StringComparer.Ordinal);
    }

    // The invariant itself, over one built argument list. `allowedRoots` are the plan's own writable roots that may lie
    // under the $HOME (the repository, the run directory): identity binds only.
    private void AssertNoRealHomePathWritable(List<string> list, params string[] allowedRoots)
    {
        Assert.DoesNotContain(_home, WritableDestinations(list), StringComparer.Ordinal);
        int homeBind = IndexOfReadOnlyBind(list, _home, "the $HOME is not bound read-only.");
        string throwawayRoot = Path.Combine(_runDirectory, "restore-home");
        for (int index = 0; index < list.Count - 2; index++)
        {
            if (!_writableFlags.Contains(list[index]))
            {
                continue;
            }

            string source = list[index + 1];
            string destination = list[index + 2];
            if (index > homeBind)
            {
                Assert.False(BuildSandboxPlan.PathEqualsOrUnder(_home, destination), $"the writable bind of {destination} after the read-only $HOME bind covers the $HOME.");
            }

            if (destination is "/" || !BuildSandboxPlan.PathEqualsOrUnder(destination, _home))
            {
                continue;
            }

            bool sanctioned = allowedRoots.Contains(destination, StringComparer.Ordinal) && string.Equals(source, destination, StringComparison.Ordinal);
            Assert.True(
                sanctioned || BuildSandboxPlan.PathEqualsOrUnder(source, throwawayRoot),
                $"the writable bind {source} -> {destination} makes a real $HOME path writable; its source is not a per-run throwaway.");
            Assert.True(index > homeBind, "a writable bind under the $HOME must come after the read-only $HOME bind.");
        }

        for (int index = 0; index < list.Count - 1; index++)
        {
            if (list[index] is "--tmp-overlay")
            {
                Assert.True(index >= 2 && list[index - 2] is "--overlay-src" && list[index - 1] == list[index + 1], "a tmp-overlay must sit on its own read-only lower layer.");
            }
        }
    }

    private static List<string> WritableDestinations(List<string> list)
    {
        List<string> result = [];
        for (int index = 0; index < list.Count - 2; index++)
        {
            if (_writableFlags.Contains(list[index]))
            {
                result.Add(list[index + 2]);
            }
        }

        return result;
    }
}
