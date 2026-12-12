using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1396, the Opus review's M1: a build working directory that no bound writable root of the plan contains keeps a writable
/// bind of its own, which bwrap resolves by its spelling in every sandbox of the plan. Its parents lie outside every root, yet
/// they may be writable to the sandboxed code (<c>&lt;root&gt;/vt/w/b</c>: the first sandbox swaps <c>w</c> for a link into
/// $HOME), so the plan and every recheck before a sandbox that reuses the plan refuse such a working directory once its real
/// path is not its spelling - the build's retry over the plan it reuses (the real-$HOME refusal with the plan's $HOME, the
/// own-bind refusal without one; end to end in BuildRetryWorkingDirectoryRecheckTests), and both plans for a working directory spelled through a link outside every root or below a
/// run temp root spelled through one (the temp root is walked, but not bound).
/// </summary>
public sealed partial class RestoreHomeSandboxPlanTests
{
    // The build plan is made (with the run's $HOME plan or without one), the first build swaps the working directory's parent
    // for a link into $HOME, and the retry's recheck over that plan refuses: with the $HOME plan the real-$HOME rule (#1023)
    // meets it first, without one the own-bind rule names where the spelling now resolves.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheBuildRetryRecheck_AnOwnBindWorkingDirectoryWhoseParentWasSwappedIntoTheHome_IsRefused(bool withHome)
    {
        RequireLinux();
        (BuildRequest request, string work) = ArrangeOwnBind();
        BuildSandbox plan = BuildSandboxPlan.For(request, _runDirectory, AnyBubblewrap, withHome ? new RestoreHome(_home, []) : null);
        Assert.Contains(work, plan.WritablePaths, StringComparer.Ordinal);
        SwapOnTheHost(work);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan));

        if (withHome)
        {
            AssertMentions(exception, $"the build working directory {work} lies under $HOME ({_home})", "the build sandbox would make a real $HOME path writable", "#1023");
            return;
        }

        AssertMentions(
            exception,
            $"the build working directory {work} lies outside every root the build sandbox binds writable",
            $"but it resolves to {Path.Combine(PathHelper.ResolveFinal(_home)!, ".config", "b")}",
            "#1396");
    }

    // The control of the row above: unswapped, the same plan passes the recheck with and without its $HOME plan.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheBuildRetryRecheck_AnUnswappedOwnBindWorkingDirectory_Passes(bool withHome)
    {
        RequireLinux();
        (BuildRequest request, string work) = ArrangeOwnBind();
        BuildSandbox plan = BuildSandboxPlan.For(request, _runDirectory, AnyBubblewrap, withHome ? new RestoreHome(_home, []) : null);

        BuildSandboxPlan.RecheckBuildWorkingDirectory(request, _runDirectory, plan);

        Assert.Contains(work, plan.WritablePaths, StringComparer.Ordinal);
    }

    // At plan time: a working directory outside every root, spelled through a link (<root>/vl -> <root>/vreal), keeps a bind
    // of its own whose real path is not its spelling - both plans refuse it, naming where it resolves.
    [Theory]
    [InlineData("build")]
    [InlineData("restore")]
    public void AnOwnBindWorkingDirectorySpelledThroughALinkOutsideEveryRoot_IsRefusedByBothPlans(string plan)
    {
        RequireLinux();
        string real = Directory.CreateDirectory(Path.Combine(_root, "vreal", "b")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(_root, "vl"), Path.Combine(_root, "vreal"));
        string work = Path.Combine(_root, "vl", "b");

        BuildSandboxException exception = RefuseOwnBind(SpellingRequest(work), plan);

        AssertOwnBindRefusal(exception, work, real, plan);
    }

    // A working directory under the run's temp root but outside the run directory is not under any bound root (the plan binds
    // only the run directory of the temp root): spelled through a temp root that is itself a link, nothing below the root is a
    // link and the real path matches the root's real path plus the rest, yet its own bind follows the link - both plans refuse.
    [Theory]
    [InlineData("build")]
    [InlineData("restore")]
    public void AWorkingDirectoryUnderTheTempRootOutsideTheRunDirectorySpelledThroughALink_IsRefusedByBothPlans(string plan)
    {
        RequireLinux();
        string realTempRoot = TempRootOfTheRun();
        string real = Directory.CreateDirectory(Path.Combine(realTempRoot, "x", "b")).FullName;
        string tempRoot = Directory.CreateSymbolicLink(Path.Combine(_root, "tmplink"), realTempRoot).FullName;
        string work = Path.Combine(tempRoot, "x", "b");
        BuildRequest request = SpellingRequest(work) with { TempRoot = tempRoot };

        BuildSandboxException exception = RefuseOwnBind(request, plan);

        AssertOwnBindRefusal(exception, work, real, plan);
    }

    // The fixture of the own-bind rows: the working directory <root>/vt/w/b, outside the repository, the run directory, the
    // run's temp root and $HOME, under a parent the user can write; the swap target <home>/.config/b exists like any config
    // folder.
    private (BuildRequest Request, string Work) ArrangeOwnBind()
    {
        string work = Directory.CreateDirectory(Path.Combine(_root, "vt", "w", "b")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(_home, ".config", "b"));
        return (SpellingRequest(work), work);
    }

    private BuildSandboxException RefuseOwnBind(BuildRequest request, string plan)
    {
        RestoreHome home = new(_home, []);
        return plan is "build" ? RefuseBuild(request, home) : RefuseRestore(request, home);
    }

    private static void AssertOwnBindRefusal(BuildSandboxException exception, string work, string real, string plan)
    {
        AssertMentions(
            exception,
            $"the build working directory {work} lies outside every root the {plan} sandbox binds writable",
            $"but it resolves to {PathHelper.ResolveFinal(real)}",
            "#1396");
    }
}
