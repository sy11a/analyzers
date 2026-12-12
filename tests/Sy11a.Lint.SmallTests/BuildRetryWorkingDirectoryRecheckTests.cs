using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1396's review, M1, end to end through the build's retry (BuildRetry.RunAsync over a build plan): the build working
/// directory <c>&lt;root&gt;/vt/w/b</c> lies outside every root the plan binds writable, so it keeps a bind of its own, and its
/// parent <c>w</c> is writable to the first build's code. The first attempt - a stand-in sandbox program that runs the first
/// build's code on the host and ignores the sandbox arguments - leaves a valid build record, swaps <c>w</c> for a link into the
/// fixture $HOME and fails the way a retry is earned; the retry's recheck over the reused plan then refuses the swapped working
/// directory, and the second attempt never starts. The control without the swap runs both attempts. Unix only: the stand-in is
/// a shell script, and the swap a real link.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildRetryWorkingDirectoryRecheckTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-retry-wd-").FullName;

    private string Home => Path.Combine(_root, "home");

    private string Repository => Path.Combine(_root, "repo");

    private string RunDirectory => Path.Combine(_root, "run");

    private string Work => Path.Combine(_root, "vt", "w", "b");

    private string Attempts => Path.Combine(_root, "attempts.log");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task TheRetry_AfterTheFirstBuildSwappedAnOwnBindWorkingDirectoryIntoTheHome_NeverStartsTheSecondAttemptAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string parent = Path.GetDirectoryName(Work)!;
        (BuildRequest request, BuildSandbox plan) = await ArrangeAsync($"mv '{parent}' '{parent}.moved' && ln -s '{Path.Combine(Home, ".config")}' '{parent}'");

        (CheckReport report, _) = await BuildRetry.RunAsync(request, RunDirectory, plan, inject: null, Token);

        Assert.Equal(["attempt"], await File.ReadAllLinesAsync(Attempts, Token));
        Assert.True(new DirectoryInfo(parent).LinkTarget is not null, "the first attempt did not swap the working directory's parent.");
        Assert.Equal(2, report.ExitCode);
        ToolProblem sandbox = Assert.Single(report.Problems, problem => problem.Id is "SY-SANDBOX");
        Assert.Contains($"the build working directory {Work} lies under $HOME ({Home})", sandbox.Message, StringComparison.Ordinal);
        Assert.Contains("#1023", sandbox.Message, StringComparison.Ordinal);
    }

    // The control: the same failing first attempt without the swap earns the retry, and the second attempt runs.
    [Fact]
    public async Task TheRetry_WithoutASwap_RunsTheSecondAttemptAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        (BuildRequest request, BuildSandbox plan) = await ArrangeAsync("true");

        (CheckReport report, _) = await BuildRetry.RunAsync(request, RunDirectory, plan, inject: null, Token);

        Assert.Equal(["attempt", "attempt"], await File.ReadAllLinesAsync(Attempts, Token));
        Assert.DoesNotContain(report.Problems, problem => problem.Id is "SY-SANDBOX");
    }

    // The fixture: the working directory, the fixture $HOME with the swap target .config/b, the repository, the trust roots, the
    // stand-in sandbox program (count the attempt, copy the record into the run directory, run `firstBuild` on the first
    // attempt only, exit 1) and the build plan made with the run's $HOME plan.
    private async Task<(BuildRequest Request, BuildSandbox Plan)> ArrangeAsync(string firstBuild)
    {
        _ = Directory.CreateDirectory(Work);
        _ = Directory.CreateDirectory(Path.Combine(Home, ".config", "b"));
        _ = Directory.CreateDirectory(RunDirectory);
        string sdk = Directory.CreateDirectory(Path.Combine(_root, "sdk")).FullName;
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        string tempRoot = Directory.CreateDirectory(Path.Combine(_root, "tmproot")).FullName;
        _ = Directory.CreateDirectory(Repository);
        string target = Path.Combine(Repository, "App.csproj");
        string targets = Path.Combine(Repository, "lint.targets");
        await File.WriteAllTextAsync(target, "<Project />", Token);
        await File.WriteAllTextAsync(targets, "<Project />", Token);
        string record = Path.Combine(_root, "record.json");
        await File.WriteAllTextAsync(record, JsonSerializer.Serialize(EvidenceBuilder.Record([]), BuildEvidence.SerializerOptions), Token);
        string program = FakeDotnets.Install(
            Path.Combine(_root, "sandbox-program"),
            $"""
            [ -f '{Attempts}' ] && first=no || first=yes
            echo attempt >> '{Attempts}'
            cp '{record}' '{Path.Combine(RunDirectory, "build-evidence.json")}'
            if [ "$first" = yes ]; then {firstBuild}; fi
            exit 1
            """);
        BuildRequest request = BuildRequestBuilder.Full(
            Repository,
            Path.Combine(sdk, "dotnet"),
            new TrustRoots(packages, sdk, sdkVersion: null, Repository),
            target: target,
            tempRoot: tempRoot,
            targetsPath: targets,
            workingDirectory: Work);
        return (request, BuildSandboxPlan.For(request, RunDirectory, program, new RestoreHome(Home, [])));
    }
}
