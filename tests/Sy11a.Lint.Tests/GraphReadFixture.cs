using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The fixture of the graph-read sandbox rows (GraphReadSandboxTests, GraphReadSandboxNetworkTests): a temp root with a
/// fixture home, a repository, a packages root, a temp root and a tool copy of the lint targets; the request of one App
/// project over them; the host conditions (a usable bwrap, setpriv, unshare and pasta) and the two shapes of the sandbox decision the
/// rows read - the restore's plan the decision grants, and the SY-SANDBOX refusal under a PATH that offers no usable bwrap.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GraphReadFixture : IDisposable
{
    public const string LintTargets = "sy11a-lint.targets";

    public const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    public GraphReadFixture()
    {
        Root = Directory.CreateTempSubdirectory("sy11a-graph-sandbox-").FullName;
        TestDirectories.Create(Home, Path.Combine(Repository, ".git"), Packages, TempRoot, ToolCopy);
    }

    public string Root { get; }

    public string Home => Path.Combine(Root, "home");

    public string Repository => Path.Combine(Root, "repo");

    public string Packages => Path.Combine(Root, "packages");

    public string TempRoot => Path.Combine(Root, "temp");

    public string ToolCopy => Path.Combine(Root, "tool");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox, and with it the sandboxed graph read, is Linux only");

    // A bwrap the decision accepts (a trusted PATH entry, user namespaces work) with the setpriv, unshare and pasta it accepts too
    // (#1438 part b: the decision refuses a host without them), or the row skips with the reason.
    public async Task RequireBwrapAsync()
    {
        RequireLinux();
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(Repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: not null }, "bwrap is not on a trusted PATH entry of this host");
        Assert.SkipUnless(
            await BuildSandboxProbe.IsAvailableAsync(resolution.Path, BuildSandboxProbe.ProbeTimeout, Token),
            "bwrap is missing or user namespaces are blocked on this host");
        _ = await AnyRestoreNetwork.RequireUsableAsync(Repository, resolution.Path, Token);
    }

    // A host with a usable sandbox, and the fixture HOME for the row; the row skips otherwise.
    public async Task<EnvironmentScope> SandboxHomeAsync()
    {
        await RequireBwrapAsync();
        return new EnvironmentScope(("HOME", Home));
    }

    // A PATH that holds no bwrap at all: the decision finds none and fails closed.
    public string PathWithoutBwrap() => Directory.CreateDirectory(Path.Combine(Root, "bin-without-bwrap")).FullName;

    // A PATH whose first entry is a user-owned directory holding a `program` ("bwrap", or since #1438 part b "pasta"): the
    // ownership check refuses it (#961), and the host's own programs after it are never reached.
    public string PathWithAPlanted(string program = "bwrap")
    {
        string bin = Directory.CreateDirectory(Path.Combine(Root, "bin-planted")).FullName;
        string planted = Path.Combine(bin, program);
        File.WriteAllText(planted, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(planted, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return bin + ":" + Environment.GetEnvironmentVariable("PATH");
    }

    public string WriteProject(string name, string content)
    {
        string path = Path.Combine(Repository, name, name + ".csproj");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    // The lint targets the graph read imports, copied out of the shared test output into a directory of the row's own.
    public string CopyLintTargets(string name = LintTargets)
    {
        string path = Path.Combine(ToolCopy, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, LintTargets), path, overwrite: true);
        return path;
    }

    public BuildRequest Request(string target, string? targetsPath = null, PolicyResolution? policy = null)
    {
        string dotnet = RealPackages.RealDotnet();
        return BuildRequestBuilder.Full(
            Repository,
            dotnet,
            new TrustRoots(Packages, Path.GetDirectoryName(dotnet)!, sdkVersion: null, Repository),
            target: target,
            tempRoot: TempRoot,
            targetsPath: targetsPath ?? CopyLintTargets(),
            policy: policy);
    }

    // The request for one App project with `content`.
    public BuildRequest AppRequest(string content) => Request(WriteProject("App", content));

    // The restore's plan for one App project over the run directory <TempRoot>/reads, which the decision grants: no problem,
    // a sandbox. The row holds the scope (SandboxHomeAsync) the plan is made under.
    public async Task<(string RunDirectory, BuildRequest Request, BuildSandbox Plan)> AppRestorePlanAsync()
    {
        string runDirectory = Directory.CreateDirectory(Path.Combine(TempRoot, "reads")).FullName;
        BuildRequest request = AppRequest(Project);

        (BuildSandbox? sandbox, ToolProblem? problem) = await BuildSandboxStage.PrepareRestorePlanAsync(request, runDirectory, Token);

        Assert.Null(problem);
        return (runDirectory, request, Assert.IsType<BuildSandbox>(sandbox));
    }

    // The graph read's plan under `path`, which the decision refuses: no sandbox, the SY-SANDBOX problem.
    public async Task<ToolProblem> RefusedPlanAsync(string path)
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", Home), ("PATH", path));
        BuildRequest request = AppRequest(Project);

        (BuildSandbox? sandbox, ToolProblem? problem) = await BuildSandboxStage.PrepareRestorePlanAsync(request, Path.Combine(TempRoot, "reads"), Token);

        Assert.Null(sandbox);
        ToolProblem refusal = Assert.IsType<ToolProblem>(problem);
        Assert.Equal("SY-SANDBOX", refusal.Id);
        return refusal;
    }
}
