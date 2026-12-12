using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Sy11a.Arch.Cli;
using static Sy11a.Arch.Tests.ReportJson;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The SY-SANDBOX id of a load the restore sandbox refused (#1369) reaches every surface the SY-LOAD id reaches: the SARIF of
/// <c>check</c>, the <c>debt</c> error line (<c>sy11a-arch: SY-SANDBOX: ...</c>), the <c>init</c> line
/// (<c>load failed: SY-SANDBOX: ...</c>) and the profile-mode problem (ToProfileProblem keeps it); a restore that fails on its
/// own stays SY-LOAD with today's text. The refusal is made deterministic with a test-owned <c>NUGET_PACKAGES</c> that runs
/// through a link cycle (a host packages root <see cref="Sy11a.Gate.ToolPackages.ForRun"/> cannot resolve, #1369 S3; before S3 it
/// was a <c>XDG_CACHE_HOME</c> whose <c>sy11a-arch</c> directory is a link, which the retired gate-owned packages folder
/// refused); on a host without a usable bwrap the refusal is the missing sandbox instead, SY-SANDBOX all the same. The good rows
/// name a test-owned host packages root, so the host's own is never bound. The environment and the console are process wide:
/// the class runs in the non-parallel environment collection and puts the variable back.
/// </summary>
/// <remarks>
/// The SY-LOAD <c>debt</c> row moved here from Sy11a.Arch.SmallTests' DebtConsoleTests: the restore now runs in bwrap, which the
/// small tier's own sandbox cannot nest, so there it answered SY-SANDBOX (the probe fails inside the test sandbox) and no
/// longer pinned the failed restore. Here, with a working bwrap, it does.
/// </remarks>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class RestoreSandboxRuleIdTests : IDisposable
{
    private const string ValidManifest = "version: 1\nrules: []\n";

    private const string Refused = "the restore sandbox cannot run the restore: ";

    private readonly string? _nugetPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES");

    private readonly TempDirectory _temp = new();

    private readonly TempDirectory _caches = new();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", _nugetPackages);
        _temp.Dispose();
        _caches.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A host packages root under a link cycle: ToolPackages.ForRun cannot resolve it and refuses the load (SY-SANDBOX).
    private string RefusingHostRoot()
    {
        string loop = _caches.Combine("loop");
        _ = Directory.CreateSymbolicLink(loop, loop);
        return Path.Combine(loop, "packages");
    }

    private string GoodHostRoot() => Directory.CreateDirectory(_caches.Combine("good")).FullName;

    private static Dictionary<string, string> HostRootEnvironment(string cache) => new(StringComparer.Ordinal) { ["NUGET_PACKAGES"] = cache };

    private const string PlainProject = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n";

    // debt in this process on App/App.csproj (with a valid manifest beside it) under the given host packages root: the exit code, the
    // error stream, and whether the manifest is unchanged.
    private async Task<(int Exit, string Error, bool ManifestUntouched)> DebtAsync(string projectText, string cache)
    {
        string project = _temp.WriteFile("App/App.csproj", projectText);
        string manifest = _temp.WriteFile("App/architecture.yaml", ValidManifest);
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", cache);
        using ConsoleCapture console = new();
        int exit = await DebtCommand.RunAsync([project], addNew: false, Token);
        return (exit, console.Error, string.Equals(ValidManifest, await File.ReadAllTextAsync(manifest, Token), StringComparison.Ordinal));
    }

    // init as a child process on App/App.csproj under the given host packages root; the run is asserted to exit 2.
    private async Task<(CommandRun Run, string Project)> InitFailsAsync(string projectText, string cache)
    {
        string project = _temp.WriteFile("App/App.csproj", projectText);
        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "init", project], _temp.Path, HostRootEnvironment(cache), Token);
        Assert.True(run.ExitCode is 2, run.Describe());
        return (run, project);
    }

    // check --changed --workspace on a fixture with the given project and one changed file, under the given host packages root; exit 2
    // with exactly one problem, whose id is answered with the run and the report.
    private static async Task<(string Id, CommandRun Run, JsonNode Report)> ProfileProblemAsync(string project, string cache)
    {
        using ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(project, "namespace Shop.Web { public class Page { } }\n", Token);
        fixture.WriteManifest(ValidManifest);
        await fixture.CommitBaseAsync(Token);
        fixture.WriteRepositoryFile("App/Changed.cs", "namespace Shop.Web { public class Changed { } }\n");
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", cache);
        (CommandRun run, JsonNode report) = await fixture.CheckChangedAsync(2, Token);
        JsonNode problem = Assert.Single(Findings(report, "problems"));
        return (Text(problem, "id"), run, report);
    }

    [Fact]
    public async Task Check_ARefusedSandboxIsSySandboxInTheSarifAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();
        string solution = FixtureSolutions.LayeredWithManifest(_temp);

        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "check", "--full", solution], _temp.Path, HostRootEnvironment(RefusingHostRoot()), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SANDBOX", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(_temp.Combine("artifacts", "sy11a-arch", "check.sarif"), Token);
        Assert.Equal(["SY-SANDBOX"], report.ProblemIds);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Debt_ARefusedSandboxIsSySandboxOnStderrAndTheManifestStaysUntouchedAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();

        (int exit, string error, bool untouched) = await DebtAsync(PlainProject, RefusingHostRoot());

        Assert.Equal(2, exit);
        Assert.Contains("sy11a-arch: SY-SANDBOX: " + Refused, error, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-LOAD", error, StringComparison.Ordinal);
        Assert.True(untouched, "the manifest changed");
        Assert.False(Directory.Exists(_temp.Combine("App", "obj")), "a restore ran");
    }

    // Moved from DebtConsoleTests (see the remarks): a project that cannot be restored is exit 2, SY-LOAD with the restore's
    // own words, and the manifest stays untouched.
    [Fact]
    public async Task Debt_AProjectThatCannotBeRestoredIsExitCodeTwoAndStaysUntouchedAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);

        (int exit, string error, bool untouched) = await DebtAsync("<Project", GoodHostRoot());

        Assert.Equal(2, exit);
        Assert.Contains("sy11a-arch: SY-LOAD: dotnet restore " + _temp.Combine("App", "App.csproj") + " failed (exit 1). Output tail:", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-SANDBOX", error, StringComparison.Ordinal);
        Assert.True(untouched, "the manifest changed");
    }

    [Fact]
    public async Task Init_ARefusedSandboxNamesSySandboxAfterLoadFailedAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();

        (CommandRun run, _) = await InitFailsAsync(PlainProject, RefusingHostRoot());

        Assert.Contains("sy11a-arch: load failed: SY-SANDBOX: " + Refused, run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.Combine("App", "architecture.yaml")), "init wrote a manifest for a load that failed");
    }

    // The SY-LOAD line of init keeps today's text: no id between "load failed:" and the reason.
    [Fact]
    public async Task Init_AFailedRestoreKeepsTheLoadFailedTextWithNoIdAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);

        (CommandRun run, string project) = await InitFailsAsync("<Project", GoodHostRoot());

        Assert.Contains("sy11a-arch: load failed: dotnet restore " + project + " failed (exit 1). Output tail:", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-SANDBOX", run.Error, StringComparison.Ordinal);
    }

    // Profile mode (check --changed --workspace): the problem keeps the SY-SANDBOX id instead of folding into SY-LOAD.
    [Fact]
    public async Task ProfileCheck_ARefusedSandboxIsASySandboxProblemAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();

        (string id, CommandRun run, JsonNode report) = await ProfileProblemAsync(ProfileWorkspaceFixture.DefaultProject, RefusingHostRoot());

        Assert.Equal("SY-SANDBOX", id);
        Assert.Contains(Refused, report.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SY-LOAD", run.Error, StringComparison.Ordinal);
    }

    // The control of the profile row: a project that does not restore is still SY-LOAD there.
    [Fact]
    public async Task ProfileCheck_AFailedRestoreIsStillASyLoadProblemAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);

        (string id, _, _) = await ProfileProblemAsync("<Project", GoodHostRoot());

        Assert.Equal("SY-LOAD", id);
    }

    // LoadOutcome's ids, the words every surface above prints.
    [Fact]
    public void TheIdsAreSyLoadAndSySandbox()
    {
        Assert.Equal("SY-LOAD", LoadOutcome.LoadRuleId);
        Assert.Equal("SY-SANDBOX", LoadOutcome.SandboxRuleId);
        Assert.Equal(LoadOutcome.LoadRuleId, new LoadOutcome.Failed("reason").RuleId);
    }
}
