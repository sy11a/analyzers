using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1396: the build working directory is bound writable by its spelling after the repository (or the restore's writable
/// packages root outside $HOME) that contains it. With the working directory at <c>&lt;root&gt;/a/b</c>, <c>&lt;root&gt;/a</c>
/// is no mount point, so code in one sandbox can rename it and leave a link <c>&lt;root&gt;/a -&gt; $HOME/.config</c>; the
/// next sandbox of the run (the restore's retry, which reuses the plan, or the build, which plans again) would bind
/// <c>$HOME/.config/b</c> writable. Each row either sees the next sandbox refused (a <see cref="BuildSandboxException"/>,
/// SY-SANDBOX) or the write through the swapped spelling kept out of $HOME. The swap target is the fixture home's
/// <c>.config/b</c>, created beforehand like any existing config folder.
/// </summary>
public sealed partial class RestoreHomeSandboxPlanTests
{
    // The writable root that contains the working directory: the repository, or the restore's packages root outside $HOME.
    private const string InTheRepository = "repository";

    private const string InThePackagesRoot = "packages";

    // The next sandbox after the swap: the restore's retry (recheck, then the same plan) or the build (a new plan).
    private const string TheRetry = "retry";

    private const string TheBuild = "build";

    // The attack, live: the first restore sandbox renames the working directory's parent and leaves a link into $HOME; the
    // next sandbox writes into the working directory. The rename itself is the precondition (the kernel refuses to rename
    // a mount point, not its parent); after it, the next sandbox must be refused or keep the write out of $HOME. The link
    // is RELATIVE: bwrap resolves an absolute link on a bind's path inside its own setup root and fails ("Can't mkdir"),
    // while a relative one resolves inside the new root and reaches the target.
    [Theory]
    [InlineData(InTheRepository, TheRetry)]
    [InlineData(InTheRepository, TheBuild)]
    [InlineData(InThePackagesRoot, TheRetry)]
    public async Task ASwappedWorkingDirectoryParent_NeverMakesTheHomeWritableInTheNextSandboxAsync(string container, string next)
    {
        RequireLinux();
        string bubblewrap = await RequireUsableBubblewrapAsync();
        (BuildRequest request, string work, string planted) = ArrangeSwap(container);
        RestoreHome home = new(_home, []);
        BuildSandbox first = BuildSandboxPlan.ForRestore(request, _runDirectory, bubblewrap, AnyRestoreNetwork.Programs, home);
        string parent = Path.GetDirectoryName(work)!;
        string link = Path.GetRelativePath(Path.GetDirectoryName(parent)!, Path.Combine(_home, ".config"));
        string swap = $"mv '{parent}' '{parent}.moved' && ln -s '{link}' '{parent}'; echo swap-exit=$?";

        (_, string swapOutput) = await RunBwrapAsync(bubblewrap, BuildSandboxArguments.Build(first, work, "/bin/sh", ["-c", swap]));

        Assert.True(
            new DirectoryInfo(parent).LinkTarget is not null,
            "the first sandbox could not swap the working directory's parent for a link." + Environment.NewLine + swapOutput);
        BuildSandbox sandbox = first;
        Exception? refusal = Record.Exception(() => sandbox = NextSandbox(next, request, bubblewrap, home, first));
        refusal ??= Record.Exception(() => BuildSandboxArguments.Build(sandbox, work, "/bin/sh", ["-c", "true"]));
        string output = refusal is null ? await WriteThroughAsync(bubblewrap, sandbox, work) : string.Empty;

        Assert.False(
            File.Exists(planted),
            "the next sandbox bound $HOME/.config/b writable through the swapped link." + Environment.NewLine + swapOutput + output);
        Assert.True(refusal is null or BuildSandboxException, "the next sandbox failed with something other than the sandbox refusal: " + refusal);
    }

    // The plan side of the same swap, without bwrap: the build plan made after it either refuses or binds nothing writable
    // that resolves into $HOME.
    [Fact]
    public void TheBuildPlan_AfterTheWorkingDirectoryParentWasSwappedForALink_BindsNothingInTheHome()
    {
        RequireLinux();
        (BuildRequest request, string work, _) = ArrangeSwap(InTheRepository);
        SwapOnTheHost(work);

        BuildSandbox? build = null;
        Exception? refusal = Record.Exception(() => build = PlanBuild(request, new RestoreHome(_home, [])));

        AssertRefusedOrOutsideTheHome(refusal, build);
    }

    // The restore's retry reuses the first attempt's plan: after the swap, the recheck refuses, or that plan binds nothing
    // writable that now resolves into $HOME.
    [Theory]
    [InlineData(InTheRepository)]
    [InlineData(InThePackagesRoot)]
    public void TheRetryRecheck_AfterTheWorkingDirectoryParentWasSwappedForALink_RefusesOrBindsNothingInTheHome(string container)
    {
        RequireLinux();
        (BuildRequest request, string work, _) = ArrangeSwap(container);
        RestoreHome home = new(_home, []);
        BuildSandbox first = PlanRestore(request, home);
        SwapOnTheHost(work);

        Exception? refusal = Record.Exception(() => RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, first));

        AssertRefusedOrOutsideTheHome(refusal, first);
    }

    // The controls: without the swap the same fixture plans both sandboxes and passes the retry's recheck, so the rows above
    // are about the swap and not about a fixture the plan refuses anyway.
    [Theory]
    [InlineData(InTheRepository)]
    [InlineData(InThePackagesRoot)]
    public void AnUnswappedWorkingDirectory_IsPlannedAndPassesTheRetryRecheck(string container)
    {
        RequireLinux();
        (BuildRequest request, string work, _) = ArrangeSwap(container);
        RestoreHome home = new(_home, []);

        BuildSandbox restore = PlanRestore(request, home);
        RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, restore);

        Assert.Contains(work, restore.WritablePaths, StringComparer.Ordinal);
        if (container is not InTheRepository)
        {
            return;
        }

        Assert.Contains(work, PlanBuild(request, home).WritablePaths, StringComparer.Ordinal);
    }

    // The write the next sandbox's code makes into the working directory; the combined output comes back.
    private static async Task<string> WriteThroughAsync(string bubblewrap, BuildSandbox sandbox, string work)
    {
        (_, string output) = await RunBwrapAsync(bubblewrap, BuildSandboxArguments.Build(sandbox, work, "/bin/sh", ["-c", "echo planted > planted; echo write-exit=$?"]));
        return output;
    }

    private BuildSandbox NextSandbox(string next, BuildRequest request, string bubblewrap, RestoreHome home, BuildSandbox first)
    {
        if (next is TheBuild)
        {
            return BuildSandboxPlan.For(request, _runDirectory, bubblewrap, home);
        }

        RestoreHomeBinds.RecheckBeforeRetry(request, _runDirectory, home, first);
        return first;
    }

    // The fixture: the working directory <container>/a/b, the swap target <home>/.config/b and the file a write through the
    // swapped spelling would plant there; the request names the packages root outside $HOME and a temp root of its own.
    private (BuildRequest Request, string Work, string Planted) ArrangeSwap(string container)
    {
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        string work = Directory.CreateDirectory(Path.Combine(container is InThePackagesRoot ? packages : _repository, "a", "b")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(_home, ".config", "b")).FullName;
        return (SpellingRequest(work, packagesRoot: packages), work, Path.Combine(target, "planted"));
    }

    // What the first sandbox's code does, done on the host: <container>/a moves aside and a link into $HOME takes its place.
    private void SwapOnTheHost(string work)
    {
        string parent = Path.GetDirectoryName(work)!;
        Directory.Move(parent, parent + ".moved");
        _ = Directory.CreateSymbolicLink(parent, Path.Combine(_home, ".config"));
    }

    // Refused with the sandbox exception, or no writable path of the plan resolves at or under the real $HOME.
    private void AssertRefusedOrOutsideTheHome(Exception? refusal, BuildSandbox? sandbox)
    {
        if (refusal is not null)
        {
            _ = Assert.IsType<BuildSandboxException>(refusal);
            return;
        }

        string realHome = PathHelper.ResolveFinal(_home)!;
        foreach (string path in sandbox!.WritablePaths)
        {
            string real = PathHelper.ResolveFinal(path) ?? path;
            Assert.False(
                BuildSandboxPlan.PathEqualsOrUnder(real, realHome),
                $"the plan binds {path} writable, which resolves to {real} under $HOME {_home}.");
        }
    }
}
