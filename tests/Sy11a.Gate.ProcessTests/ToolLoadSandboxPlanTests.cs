using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The sandbox plan of sy11a-arch's workspace load (#1369 S2b, <see cref="ToolLoadSandbox"/>): read-only the real <c>$HOME</c>,
/// the trusted dotnet's real directory, the run's packages folder and the host packages root (#1369 S3, <see cref="ToolPackages"/>)
/// and the tool directory (by its real path);
/// writable only the repository and the run directory; the <see cref="ToolRestoreHome"/> throwaways as in the restore; no
/// <c>http-cache</c>. The refusals are the restore plan's (<see cref="ToolSandboxPlan"/>) in the words "the load sandbox", plus
/// the tool directory's (unresolvable, a file system root, not a directory, is or contains <c>$HOME</c>, the repository or the
/// run directory), and a refused plan creates nothing. <see cref="ToolLoadSandbox.Prepare"/> answers the tool directory's real
/// path with the sandbox. The rows point <c>HOME</c> at a fixture; it is process wide and is put back. One row runs a real bwrap and skips on a host without a trusted, working one.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolLoadSandboxPlanTests : IDisposable
{
    // Any path: the plan stamps the bwrap it is given, it never resolves one.
    private const string AnyBubblewrap = "/usr/bin/bwrap";

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly ProcessStateScope _state = new("HOME");

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-tool-load-plan-").FullName);

    public ToolLoadSandboxPlanTests() => Environment.SetEnvironmentVariable("HOME", Folder("home"));

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_root);
    }

    private string Home => Path.Combine(_root, "home");

    private string Repository => Folder("repo");

    private string Run => Folder("run");

    private string Sdk => Folder("dotnet");

    private string Tool => Folder("tool");

    // The run's packages folder exists (ToolPackages.ForRun creates it before the plans); the host packages root is missing
    // until a plan creates it, so a refused plan that leaves none created nothing.
    private string RunFolder => Folder("run-packages");

    private string HostRoot => Path.Combine(_root, "host-packages");

    private ToolPackages Packages => new(RunFolder, HostRoot);

    // A directory under the fixture root, created 0700 when missing (the sandboxed run's umask is 077 either way).
    private string Folder(string relative)
    {
        string path = Path.Combine(_root, relative);
        if (!Directory.Exists(path))
        {
            _ = Directory.CreateDirectory(path);
            File.SetUnixFileMode(path, Private);
        }

        return path;
    }

    private static string DotnetIn(string directory)
    {
        string dotnet = Path.Combine(directory, "dotnet");
        File.WriteAllText(dotnet, "stand-in");
        return dotnet;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private BuildSandbox Plan(string? repository = null, string? run = null, string? dotnet = null, ToolPackages? packages = null, string? tool = null)
        => Prepared(repository, run, dotnet, packages, tool).Sandbox;

    private ToolLoadPlan Prepared(string? repository = null, string? run = null, string? dotnet = null, ToolPackages? packages = null, string? tool = null, string bubblewrap = AnyBubblewrap)
        => ToolLoadSandbox.Prepare(bubblewrap, repository ?? Repository, run ?? Run, dotnet ?? DotnetIn(Sdk), packages ?? Packages, tool ?? Tool, workspace: null);

    private string Link(string name, string target)
    {
        string link = Path.Combine(_root, name);
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    // #1369 S3: the run folder and the host root are both read-only in the load (the child reads what the restore wrote and
    // what NuGet's fallback folder holds), before the tool directory. On the base commit the load bound the gate-owned packages
    // folder and its NuGet scratch (ToolPackages had neither RunFolder nor HostRoot: the row does not compile).
    [Fact]
    public void ThePlan_KeepsTheRunFolderTheHostRootAndTheToolReadOnly_AndOnlyTheRepositoryAndTheRunDirectoryWritable()
    {
        BuildSandbox sandbox = Plan();

        Assert.Equal([Home, Sdk, RunFolder, HostRoot, Tool], sandbox.ReadOnlyPaths);
        Assert.Equal([Repository, Run], sandbox.WritablePaths);
        Assert.Equal(AnyBubblewrap, sandbox.BubblewrapPath);
        Assert.False(Directory.Exists(ToolRestoreSandbox.HttpCacheDirectory(Run)), "the load plan created an http-cache");
        Assert.Equal(Path.Combine(Run, "restore-home"), Assert.Single(Directory.EnumerateFileSystemEntries(Run)));

        // The restore's cold-home throwaways, nothing more; the missing host root is created (0700) for its read-only bind.
        string throwawayRoot = Path.Combine(Run, "restore-home");
        ThrowawayBind[] throwaways =
        [
            new(Path.Combine(throwawayRoot, ".dotnet"), Path.Combine(Home, ".dotnet")),
            new(Path.Combine(throwawayRoot, ".nuget"), Path.Combine(Home, ".nuget")),
        ];
        RestoreHome home = Assert.IsType<RestoreHome>(sandbox.RestoreHome);
        Assert.Equal(throwaways, home.ThrowawayBinds);
        Assert.Equal(new RestoreHome(Home, home.ThrowawayBinds, ThrowawayRoot: throwawayRoot), home);
        Assert.Null(sandbox.ReadOnlyThrowawayBinds);
        Assert.Equal(Private, File.GetUnixFileMode(HostRoot));
    }

    // #1437, #1438 part b: the workspace load does not restore, so its plan keeps the default - no network of its own, no
    // network at all - and the argument list carries --unshare-net right after --unshare-ipc: the loaded repository code cannot reach the host's
    // abstract unix sockets.
    [Fact]
    public void ThePlan_DoesNotShareTheNetwork_AndItsArgumentListUnsharesIt()
    {
        BuildSandbox sandbox = Plan();

        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, Repository, DotnetIn(Sdk), ["build"])];

        Assert.Null(sandbox.OwnNetwork);
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session"], arguments.GetRange(0, 4));
    }

    // The self-check runs the tool from the repository's bin/: the tool directory stays read-only there, and its --ro-bind
    // mounts after the repository's --bind, so the writable repository cannot uncover it.
    [Fact]
    public void AToolDirectoryInsideTheRepository_StaysReadOnly_AndMountsAfterTheRepository()
    {
        string tool = Folder(Path.Combine("repo", "bin", "tool"));

        BuildSandbox sandbox = Plan(tool: tool);

        Assert.Equal(tool, sandbox.ReadOnlyPaths[^1]);
        Assert.DoesNotContain(sandbox.WritablePaths, path => PathHelper.EqualsOrUnder(path, tool, StringComparison.Ordinal));
        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, Repository, DotnetIn(Sdk), ["build"])];
        int repositoryBind = IndexOfBind(arguments, "--bind", Repository);
        int toolBind = IndexOfBind(arguments, "--ro-bind", tool);
        Assert.InRange(repositoryBind, 0, toolBind - 1);
        Assert.Equal(-1, IndexOfBind(arguments, "--bind", tool));
    }

    // Where the bind `option path path` starts in the bwrap arguments, or -1.
    internal static int IndexOfBind(List<string> arguments, string option, string path) => IndexOfBind(arguments, option, path, path);

    // Where the bind `option source destination` starts in the bwrap arguments, or -1.
    private static int IndexOfBind(List<string> arguments, string option, string source, string destination)
    {
        string[] bind = [option, source, destination];
        return Enumerable.Range(0, Math.Max(0, arguments.Count - 2))
            .FirstOrDefault(start => arguments.Skip(start).Take(3).SequenceEqual(bind, StringComparer.Ordinal), -1);
    }

    // A read-only bind of a linked spelling would leave the real directory writable through --dev-bind / /: the tool directory
    // and the SDK are bound by their real paths.
    [Theory]
    [InlineData("tool")]
    [InlineData("sdk")]
    public void AReadOnlyRootSpelledThroughALink_IsBoundByItsRealPath(string root)
    {
        BuildSandbox sandbox = root is "tool"
            ? Plan(tool: Link("linked-tool", Tool))
            : Plan(dotnet: DotnetIn(Link("linked-dotnet", Sdk)));

        Assert.Equal([Home, Sdk, RunFolder, HostRoot, Tool], sandbox.ReadOnlyPaths);
    }

    // Every refusal, the shared ones in this plan's words and the tool directory's own: a BuildSandboxException with the exact
    // message, and nothing created - no host packages root, no mount point in $HOME, no throwaway tree.
    [Theory]
    [InlineData("repository is home")]
    [InlineData("repository contains home")]
    [InlineData("run is home")]
    [InlineData("run contains home")]
    [InlineData("run folder is home")]
    [InlineData("run folder contains home")]
    [InlineData("sdk loop")]
    [InlineData("sdk root")]
    [InlineData("tool loop")]
    [InlineData("tool root")]
    [InlineData("tool file")]
    [InlineData("tool is home")]
    [InlineData("tool contains home")]
    [InlineData("tool is repository")]
    [InlineData("tool contains repository")]
    [InlineData("tool is run")]
    [InlineData("tool contains run")]
    public void ARefusedPlan_NamesTheRefusalInTheLoadSandboxsWords_AndCreatesNothing(string refusal)
    {
        string loop = Link("loop", Path.Combine(_root, "loop"));
        string file = Path.Combine(_root, "tool-file");
        File.WriteAllText(file, "not a folder");
        (Func<BuildSandbox> Plan, string Expected) row = refusal switch
        {
            "repository is home" => (() => Plan(repository: Home), Covering(Home, "the repository")),
            "repository contains home" => (() => Plan(repository: _root), Covering(_root, "the repository")),
            "run is home" => (() => Plan(run: Home), Covering(Home, "the run directory")),
            "run contains home" => (() => Plan(run: _root), Covering(_root, "the run directory")),
            "run folder is home" => (() => Plan(packages: Packages with { RunFolder = Home }), Covering(Home, "the run's packages folder")),
            "run folder contains home" => (() => Plan(packages: Packages with { RunFolder = _root }), Covering(_root, "the run's packages folder")),
            "sdk loop" => (() => Plan(dotnet: Path.Combine(loop, "dotnet")), Unresolvable("the trusted dotnet's directory", loop, "the SDK")),
            "sdk root" => (() => Plan(dotnet: "/dotnet"), FileSystemRoot("the trusted dotnet's directory")),
            "tool loop" => (() => Plan(tool: loop), Unresolvable("the tool directory", loop, "the tool")),
            "tool root" => (() => Plan(tool: "/"), FileSystemRoot("the tool directory")),
            "tool file" => (() => Plan(tool: file), $"the tool directory {file} is not a directory; the load sandbox cannot keep the tool read-only (decision 0009, #1369)"),
            "tool is home" => (() => Plan(tool: Home), ToolCovering(Home, "$HOME", Home)),
            "tool contains home" => (() => Plan(tool: _root), ToolCovering(_root, "$HOME", Home)),
            "tool is repository" => (() => Plan(tool: Repository), ToolCovering(Repository, "the repository", Repository)),
            "tool contains repository" => (() => Plan(repository: Folder(Path.Combine("outer", "repo")), tool: Folder("outer")),
                ToolCovering(Path.Combine(_root, "outer"), "the repository", Path.Combine(_root, "outer", "repo"))),
            "tool is run" => (() => Plan(tool: Run), ToolCovering(Run, "the run directory", Run)),
            _ => (() => Plan(run: Folder(Path.Combine("outer", "run")), tool: Folder("outer")),
                ToolCovering(Path.Combine(_root, "outer"), "the run directory", Path.Combine(_root, "outer", "run"))),
        };

        BuildSandboxException thrown = Assert.Throws<BuildSandboxException>(row.Plan);

        Assert.Equal(row.Expected, thrown.Message);
        Assert.False(Directory.Exists(HostRoot), "a refused plan created the host packages root");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Home));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Run));
    }

    private string Covering(string root, string what)
        => $"sandbox writable root {root} ({what}) is $HOME ({Home}) or contains it; the load sandbox cannot keep $HOME read-only (decision 0009, #962)";

    // A read-only tool directory over $HOME or a writable root would close it (the read-only binds mount last).
    private static string ToolCovering(string tool, string what, string root)
        => $"the tool directory {tool} is or contains {what} ({root}); the load sandbox cannot bind it read-only without closing {what} (decision 0009, #1369)";

    private static string Unresolvable(string what, string spelled, string kept)
        => $"{what} ({spelled}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the load sandbox cannot keep {kept} read-only (decision 0009, #1369)";

    private static string FileSystemRoot(string what)
        => $"{what} / is a file system root; the load sandbox cannot bind it read-only without closing the repository (decision 0009, #1369)";

    // #1369 S4-2a: a plan in another tool's subject (sy11a-test's load sandbox) names that subject in its refusals where the
    // default names "the load sandbox": the roots' (ToolSandboxPlan.Resolve), the tool directory's (ClosePaths) and the
    // throwaway root's (ToolRestoreHome.Prepare), through Plan and Prepare alike. Vacuity: the row does not compile on
    // c17649e6c (Plan and Prepare have no sandboxSubject parameter).
    [Theory]
    [InlineData("repository is home", false)]
    [InlineData("repository is home", true)]
    [InlineData("tool is home", false)]
    [InlineData("restore-home", true)]
    public void ARefusalOfAPlanInAnotherSubject_NamesThatSubject(string refusal, bool prepare)
    {
        const string subject = "the test sandbox";
        if (refusal is "restore-home")
        {
            _ = Directory.CreateDirectory(Path.Combine(Run, "restore-home"));
        }

        string repository = refusal is "repository is home" ? Home : Repository;
        string tool = refusal is "tool is home" ? Home : Tool;
        string dotnet = DotnetIn(Sdk);
        string inTheLoadsWords = Assert.Throws<BuildSandboxException>(() => Prepared(repository: repository, dotnet: dotnet, tool: tool)).Message;

        BuildSandboxException thrown = prepare
            ? Assert.Throws<BuildSandboxException>(() => ToolLoadSandbox.Prepare(AnyBubblewrap, repository, Run, dotnet, Packages, tool, workspace: null, subject))
            : Assert.Throws<BuildSandboxException>(() => ToolLoadSandbox.Plan(AnyBubblewrap, repository, Run, dotnet, Packages, tool, workspace: null, subject));

        Assert.Contains(ToolLoadSandbox.SandboxSubject, inTheLoadsWords, StringComparison.Ordinal);
        Assert.Equal(inTheLoadsWords.Replace(ToolLoadSandbox.SandboxSubject, subject, StringComparison.Ordinal), thrown.Message, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankToolDirectory_IsAnArgumentError(string? toolDirectory)
    {
        _ = Assert.ThrowsAny<ArgumentException>(() => ToolLoadSandbox.Prepare(AnyBubblewrap, Repository, Run, DotnetIn(Sdk), Packages, toolDirectory!, workspace: null).Sandbox);

        Assert.False(Directory.Exists(HostRoot), "a refused plan created the host packages root");
    }

    // The caller starts the child from the path the sandbox binds read-only, never from its own spelling: a tool directory
    // spelled through a link answers its real path.
    [Fact]
    public void Prepare_AnswersTheToolDirectorysRealPath_WhenItIsSpelledThroughALink()
    {
        ToolLoadPlan plan = Prepared(tool: Link("linked-tool", Tool));

        Assert.Equal(Tool, plan.ToolDirectory);
        Assert.Equal(Tool, plan.Sandbox.ReadOnlyPaths[^1]);
    }

    // The restore-home refusals the load plan shares speak for the load sandbox: a linked ~/.dotnet or ~/.nuget, and a leftover
    // throwaway root of an earlier run.
    [Theory]
    [InlineData(".dotnet")]
    [InlineData(".nuget")]
    [InlineData("restore-home")]
    public void ARefusedRestoreHome_IsNamedInTheLoadSandboxsWords(string planted)
    {
        string elsewhere = Folder("elsewhere");
        string path = planted is "restore-home" ? Path.Combine(Run, planted) : Path.Combine(Home, planted);
        _ = planted is "restore-home" ? Directory.CreateDirectory(path) : Directory.CreateSymbolicLink(path, elsewhere);
        string expected = planted is "restore-home"
            ? $"the load sandbox's throwaway root {path} already exists; the throwaway tree is created once per run and dies with it (decision 0009, #962, #1369)"
            : $"the load sandbox's home path {path} is a link; bwrap would mount a throwaway where it points, and the restore could write its target (decision 0009, #962, #1369)";

        BuildSandboxException thrown = Assert.Throws<BuildSandboxException>(() => Plan());

        Assert.Equal(expected, thrown.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    // The production layout: a global tool lives under $HOME/.dotnet/tools/.store, inside the ~/.dotnet throwaway. Its mount point
    // is created in the throwaway, and its --ro-bind mounts after the throwaway's --bind, so the throwaway cannot cover it.
    [Fact]
    public void AToolDirectoryUnderTheDotnetThrowaway_GetsItsMountPointThere_AndMountsAfterIt()
    {
        string relative = Path.Combine("tools", ".store", "sy11a-arch", "1.0.0", "sy11a-arch", "1.0.0", "tools", "net11.0", "any");
        string tool = Folder(Path.Combine("home", ".dotnet", relative));
        string throwaway = Path.Combine(Run, "restore-home", ".dotnet");

        BuildSandbox sandbox = Plan(tool: tool);

        Assert.Equal(tool, sandbox.ReadOnlyPaths[^1]);
        Assert.True(Directory.Exists(Path.Combine(throwaway, relative)), "the tool's mount point is missing in the throwaway");
        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, Repository, DotnetIn(Sdk), ["build"])];
        int throwawayBind = IndexOfBind(arguments, "--bind", throwaway, Path.Combine(Home, ".dotnet"));
        int toolBind = IndexOfBind(arguments, "--ro-bind", tool);
        Assert.InRange(throwawayBind, 0, toolBind - 1);
    }

    // The run folder and the host root outside $HOME (the read-only $HOME bind does not cover them): each gets its own
    // --ro-bind, never a --bind.
    [Fact]
    public void TheRunFolderAndTheHostRootOutsideHome_AreBoundReadOnly()
    {
        BuildSandbox sandbox = Plan();

        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, Repository, DotnetIn(Sdk), ["build"])];
        Assert.All((string[])[RunFolder, HostRoot], folder =>
        {
            Assert.InRange(IndexOfBind(arguments, "--ro-bind", folder), 0, arguments.Count);
            Assert.Equal(-1, IndexOfBind(arguments, "--bind", folder));
        });
    }

    // The plan in a real bwrap: a write into the run's packages folder, the host packages root or a tool directory inside the repository
    // fails read-only (EROFS); a write into the repository and the run directory lands on the host.
    [Fact]
    public async Task InARealBwrap_TheReadOnlyRootsRefuseWrites_AndTheWritableRootsTakeThemAsync()
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(Repository, Token);
        string tool = Folder(Path.Combine("repo", "bin", "tool"));
        BuildSandbox sandbox = Prepared(tool: tool, bubblewrap: bubblewrap).Sandbox;
        string[] readOnly = [RunFolder, HostRoot, tool];
        string[] writable = [Repository, Run];

        string[] lines = await ToolPlanFixture.WriteInBwrapAsync(sandbox, Repository, [.. readOnly.Concat(writable).Select(directory => Path.Combine(directory, "probe"))], Token);

        Assert.All(readOnly, directory =>
        {
            ToolPlanFixture.AssertRefusedReadOnly(lines, Path.Combine(directory, "probe"));
            Assert.False(File.Exists(Path.Combine(directory, "probe")), directory);
        });
        Assert.All(writable, directory =>
        {
            Assert.Contains("wrote " + Path.Combine(directory, "probe"), lines, StringComparer.Ordinal);
            Assert.Equal("x", File.ReadAllText(Path.Combine(directory, "probe")));
        });
    }
}
