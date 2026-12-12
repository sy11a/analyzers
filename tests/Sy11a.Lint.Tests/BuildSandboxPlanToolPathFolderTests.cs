using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.Tests;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1510, #1511: the lint's restore and build plans (<see cref="BuildSandboxPlan"/>) run from a global or <c>--tool-path</c>
/// layout (<c>&lt;path&gt;/.store/sy11a.lint/&lt;ver&gt;/sy11a.lint/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) bind <c>&lt;path&gt;</c>
/// read-only as a whole (GateToolDirectories.ToolPathFolder), right after the tool directory and ahead of the
/// <c>.store/&lt;id&gt;</c> folders, so the launcher shims there and a gate id absent from its <c>.store</c> stay read-only: in
/// <see cref="BuildSandboxPlan.ForRestore"/>, <see cref="BuildSandboxPlan.For"/> and the restore list the writable-home-root
/// refusals judge (RestoreReadOnlyPaths), with or without a prepared <c>$HOME</c>, and with no home even under the home folder.
/// Under a prepared <c>$HOME</c> it is bound only inside a writable root of the plan (the repository); in
/// <c>~/.dotnet/tools</c> or elsewhere in <c>$HOME</c> the read-only <c>$HOME</c> bind holds it. The gate stores stay
/// <c>&lt;path&gt;/.store</c>. Refused by both plans, each in its own words, before the restore creates its placeholders: a
/// file system root (<c>/.store/...</c>), a <c>&lt;path&gt;</c> that contains <c>$HOME</c>, one above the repository, and one
/// reached through a link. The plans read the tool directory from <see cref="AppContext.BaseDirectory"/>, so the class shares
/// <see cref="BuildSandboxPlanGateToolFoldersTests"/>' serial collection. A temp root under /tmp or /run (a <c>&lt;path&gt;</c>
/// there is exempt) skips the rows that need one in it; local-ci's TMPDIR does not lie there. Vacuity: the binding rows and
/// the refusal rows fail on HEAD~1, which bound only the <c>.store/&lt;id&gt;</c> folders and refused none of these (its link
/// refusal named <c>&lt;path&gt;/.store/sy11a.lint</c>, not <c>&lt;path&gt;</c>); the not-listed rows under the prepared home
/// guard what HEAD~1 already did and pass there.
/// </summary>
[Collection(BuildSandboxPlanGateToolFoldersTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxPlanToolPathFolderTests : IDisposable
{
    private const string NetCore = GateToolFolderPlans.NetCore;

    private const string Root = "root";

    private const string ContainsHome = "contains $HOME";

    private const string AboveTheRepository = "above the repository";

    private const string Linked = "linked";

    private readonly object? _baseDirectory = AppContext.GetData(GateToolFolderPlans.BaseDirectoryKey);

    private readonly string _root = PathHelper.ResolveFinal(Directory.CreateTempSubdirectory("sy11a-tool-path-folder-").FullName)!;

    public void Dispose()
    {
        AppContext.SetData(GateToolFolderPlans.BaseDirectoryKey, _baseDirectory);
        Directory.Delete(_root, recursive: true);
    }

    private string RunDirectory => Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;

    // The packages root outside any home: the restore binds it writable and creates its placeholders.
    private string Packages => Path.Combine(_root, "nuget", "packages");

    private string HomeFolder => Path.Combine(_root, "home");

    // The lint's tool directory in the --tool-path layout under `toolPath`, spelled (not created).
    internal static string LintUnder(string toolPath) =>
        Path.Combine(toolPath, ".store", "sy11a.lint", "1.0.0", "sy11a.lint", "1.0.0", "tools", "net10.0", "any");

    // The lint runs from its tool directory under `toolPath`, created; answers the tool directory.
    private static string RunFromToolPath(string toolPath)
    {
        string tool = Directory.CreateDirectory(LintUnder(toolPath)).FullName;
        GateToolFolderPlans.RunFrom(tool);
        return tool;
    }

    // The read-only tail the plans bind for the lint under `toolPath`: the tool directory, `<path>` when `listed`, then the
    // store's sy11a.lint folder.
    private static string[] GateTail(string tool, string toolPath, bool listed = true) =>
        listed ? [tool, toolPath, Path.Combine(toolPath, ".store", "sy11a.lint")] : [tool, Path.Combine(toolPath, ".store", "sy11a.lint")];

    // A prepared $HOME in the class's root (GateToolFolderPlans.APreparedHome), over `repository`.
    private (RestoreHome Home, BuildRequest Request) APreparedHome(string repository = GateToolFolderPlans.Repo) =>
        GateToolFolderPlans.APreparedHome(HomeFolder, repository);

    // The two plans over the prepared `home`, their read-only lists checked (GateToolFolderPlans.PlansBindingUnderTheHome).
    private (BuildSandbox Restore, BuildSandbox Build) PlansBindingUnderTheHome(RestoreHome home, BuildRequest request, string[] gate) =>
        GateToolFolderPlans.PlansBindingUnderTheHome(home, request, RunDirectory, gate);

    // A --tool-path layout outside the prepared $HOME: `<path>` follows the tool directory in both plans and in the restore
    // list the writable-home-root refusals judge; the gate stores are `<path>/.store` alone, as before.
    [Fact]
    public void AToolPathOutsideThePreparedHome_IsBoundReadOnly_RightAfterTheToolDirectory()
    {
        GateToolFolderPlans.SkipWhenClosed(_root);
        string toolPath = Path.Combine(_root, "opt", "tools");
        string[] gate = GateTail(RunFromToolPath(toolPath), toolPath);
        (RestoreHome home, BuildRequest request) = APreparedHome();

        (BuildSandbox restore, BuildSandbox build) = PlansBindingUnderTheHome(home, request, gate);

        Assert.Equal([home.Home, NetCore, .. gate], BuildSandboxPlan.RestoreReadOnlyPaths(request, RunDirectory, home), StringComparer.Ordinal);
        Assert.DoesNotContain(toolPath, restore.WritablePaths, StringComparer.Ordinal);
        Assert.Equal([Path.Combine(toolPath, ".store")], restore.GateStores, StringComparer.Ordinal);
        Assert.Equal([Path.Combine(toolPath, ".store")], build.GateStores, StringComparer.Ordinal);
    }

    // With no prepared $HOME nothing holds a `<path>`: one outside the home folder and one in its ~/.dotnet/tools are both
    // bound, ahead of the store folder and the packages root's ids.
    [Theory]
    [InlineData("opt/tools")]
    [InlineData("home/.dotnet/tools")]
    public void WithNoPreparedHome_AToolPathIsBoundReadOnly_WhereverItLies(string relative)
    {
        GateToolFolderPlans.SkipWhenClosed(_root);
        string toolPath = Path.Combine(_root, relative);
        string[] gate = GateTail(RunFromToolPath(toolPath), toolPath);

        _ = GateToolFolderPlans.PlansWithNoHome(Packages, RunDirectory, gate);
    }

    // Under the prepared $HOME: in ~/.dotnet/tools or elsewhere in $HOME the read-only $HOME bind holds `<path>`, and no plan
    // names it; inside the repository (a writable root of both plans) it is bound.
    [Theory]
    [InlineData(".dotnet/tools", false)]
    [InlineData("apps/gate", false)]
    [InlineData("src/repo/.tools", true)]
    public void UnderThePreparedHome_AToolPathIsBoundOnlyInsideAWritableRoot(string relative, bool listed)
    {
        GateToolFolderPlans.SkipWhenClosed(_root);
        string repository = Directory.CreateDirectory(Path.Combine(HomeFolder, "src", "repo", "src")).Parent!.FullName;
        (RestoreHome home, BuildRequest request) = APreparedHome(repository);
        string toolPath = Path.Combine(home.Home, relative);
        string[] gate = GateTail(RunFromToolPath(toolPath), toolPath, listed);

        _ = PlansBindingUnderTheHome(home, request, gate);
    }

    // A `<path>` neither plan can bind: each refuses it in its own words, and the restore creates none of its placeholders.
    [Theory]
    [InlineData(Root)]
    [InlineData(ContainsHome)]
    [InlineData(AboveTheRepository)]
    [InlineData(Linked)]
    public void AToolPathThePlansCannotBind_IsRefusedByBoth_AndTheRestoreCreatesNothing(string shape)
    {
        (RestoreHome? home, BuildRequest request, Func<string, string> refusal) = Refused(shape);

        GateToolFolderPlans.AssertRefusedByBoth(request, RunDirectory, home, refusal, Packages);
    }

    // The lint run from the layout of `shape`, the home and request it is planned with, and its refusal in a sandbox's words.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) Refused(string shape)
    {
        if (shape is Root)
        {
            GateToolFolderPlans.RunFrom(LintUnder("/"));
            return (null, GateToolFolderPlans.Request(Packages), subject =>
                $"the gate's tool-path folder / is a file system root; {subject} cannot bind it read-only to keep the gate's launchers and store read-only without closing the repository (decision 0009, #1510)");
        }

        GateToolFolderPlans.SkipWhenClosed(_root);
        return shape switch
        {
            ContainsHome => AboveTheHome(),
            AboveTheRepository => AboveARepository(),
            _ => ThroughALink(),
        };
    }

    // `<path>` is the class's root, which holds the prepared $HOME.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) AboveTheHome()
    {
        _ = RunFromToolPath(_root);
        string home = Directory.CreateDirectory(HomeFolder).FullName;
        return (new RestoreHome(home, []), GateToolFolderPlans.Request(Packages), subject =>
            $"the gate's tool-path folder {_root} is or contains $HOME ({home}); {subject} cannot bind it read-only to keep the gate's launchers and store read-only without covering $HOME (decision 0009, #1510)");
    }

    // `<path>` is `<root>/work`, which holds the repository `<root>/work/repo`, the plans' first writable root.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) AboveARepository()
    {
        string toolPath = Path.Combine(_root, "work");
        _ = RunFromToolPath(toolPath);
        string repository = Path.Combine(toolPath, "repo");
        return (null, GateToolFolderPlans.Request(Packages, repository), subject =>
            $"the gate's tool folder {toolPath} is or contains the writable root {repository}; {subject} cannot keep the gate's tools read-only without closing that root (decision 0009, #1369 S3)");
    }

    // `<path>` is spelled `<root>/linked`, a link to `<root>/real`, and the tool directory below it does not resolve (a link
    // cycle at `.store/sy11a.lint`), so the plans keep the linked spelling and refuse it.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) ThroughALink()
    {
        (string real, string linked) = ToolPathLinkLayouts.OverAnUnresolvableToolDirectory(_root);
        GateToolFolderPlans.RunFrom(LintUnder(linked));
        return (null, GateToolFolderPlans.Request(Packages), subject =>
            $"the gate's tool folder {linked} is reached through a link ({real}); {subject} binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep the gate's tools read-only (decision 0009, #1369 S3)");
    }
}
