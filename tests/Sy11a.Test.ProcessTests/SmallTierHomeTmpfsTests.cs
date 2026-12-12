using System.Net.Sockets;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.ProcessTests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1485: the small tier's home tmpfs over a fixture $HOME. The class sets HOME (the sandbox reads it through
// Environment.SpecialFolder.UserProfile), TMPDIR and DOTNET_EnableDiagnostics, so it runs in the serial environment
// collection and puts all three back. The fixture home lies under the host's ~/.cache, outside /tmp: the seed's tmpfs on
// /tmp would hide a TMPDIR there by itself, and a packages folder under /tmp is bound back whatever the home holds. A
// listening socket under the fixture's ~/.cache is absent in the real sandbox through both runners and
// DOTNET_EnableDiagnostics is 0 inside, though the host sets it to 1; the NuGet packages guard binds a folder strictly
// under a folder the home tmpfs closes (a TMPDIR, ~/.cache); a packages folder that is ~/.cache itself or contains the
// TMPDIR, a Stryker version folder or a repository the home tmpfs guards refuse comes back as the could-not-start answer
// (exit -1, SYT-RUN), not as an exception; a dotnet under a closed folder is bound back read-only. On the base commit
// (464026d82) every row fails. The review-minor rows: a bind that contains a TMPDIR under ~/.cache is refused (minor 1); a
// packages folder that is a closed folder is not bound back (minor 2); a relative HOME and a TMPDIR equal to HOME are
// refused (minor 3) - each fails on c711d7de3. A packages folder under ~/.ssh is not bound back but refused (delta review
// minor) - that row fails on 967376d52~1 (HEAD~1 of PR #1496), the vacuity check. The literal mount list and the sockets
// in ~/.ssh and in a TMPDIR under $HOME (minor 4) pin the list against itself, not against HomeTmpfsArguments.Each. The
// class also sets DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY (an outer MTP `dotnet test` sets it to its own cwd) and puts it
// back; the row that sees it unset inside the sandbox through both runners fails on a3b338cb7~1 (HEAD~1 of PR #1496), the
// vacuity check.
[Collection(EnvironmentCollection.Name)]
[SupportedOSPlatform("linux")]
public sealed class SmallTierHomeTmpfsTests : IDisposable
{
    private const string HomeVariable = "HOME";
    private const string TempVariable = "TMPDIR";
    private const string DiagnosticsVariable = "DOTNET_EnableDiagnostics";
    private const string TestWorkingDirectoryVariable = "DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY";

    private readonly string? _hostHome = Environment.GetEnvironmentVariable(HomeVariable);
    private readonly string? _hostTemp = Environment.GetEnvironmentVariable(TempVariable);
    private readonly string? _hostDiagnostics = Environment.GetEnvironmentVariable(DiagnosticsVariable);
    private readonly string? _hostTestWorkingDirectory = Environment.GetEnvironmentVariable(TestWorkingDirectoryVariable);
    private readonly TempDirectory _temp = new();
    private readonly List<Socket> _sockets = [];
    private string? _root;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (Socket socket in _sockets)
        {
            socket.Dispose();
        }

        Environment.SetEnvironmentVariable(HomeVariable, _hostHome);
        Environment.SetEnvironmentVariable(TempVariable, _hostTemp);
        Environment.SetEnvironmentVariable(DiagnosticsVariable, _hostDiagnostics);
        Environment.SetEnvironmentVariable(TestWorkingDirectoryVariable, _hostTestWorkingDirectory);
        if (_root is not null)
        {
            Directory.Delete(_root, recursive: true);
        }

        _temp.Dispose();
    }

    // A listening socket in a folder under a closed home folder (the fixture's ~/.cache or ~/.ssh, or a TMPDIR under $HOME
    // outside them), checked on the host (it fits sun_path, it exists, a client connects), is absent inside the small tier's
    // sandbox, its folder too, and DOTNET_EnableDiagnostics is 0 there although the host sets 1.
    [Theory]
    [InlineData("test", ".cache/x", null)]
    [InlineData("stryker", ".cache/x", null)]
    [InlineData("test", ".ssh/x", null)]
    [InlineData("stryker", ".ssh/x", null)]
    [InlineData("test", "t/x", "t")]
    [InlineData("stryker", "t/x", "t")]
    public async Task RunAsync_InTheSmallTier_DoesNotSeeASocketInAClosedHomeFolderAndTurnsTheDiagnosticsOffAsync(
        string runner,
        string socketFolder,
        string? tempPlacement)
    {
        string home = UseFixtureHome(tempPlacement);
        string folder = Directory.CreateDirectory(Path.Combine(home, socketFolder)).FullName;
        string socket = Path.Combine(folder, "s");
        _sockets.Add(ListeningUnixSocket.ListenAt(socket));
        Environment.SetEnvironmentVariable(DiagnosticsVariable, "1");
        string probe = "for p in '" + socket + "' '" + folder + "'; do if [ -e \"$p\" ]; then echo \"seen:present $p\"; fi; done\n"
            + "echo \"seen:done\"\n"
            + "echo \"diagnostics:${DOTNET_EnableDiagnostics-unset}\"";

        string output = await SmallTierProbe.RunAsync(_temp, runner, probe);

        Assert.Equal("done", SmallTierProbe.Verdict(output, "seen:"), StringComparer.Ordinal);
        Assert.Equal("0", SmallTierProbe.Verdict(output, "diagnostics:"), StringComparer.Ordinal);
    }

    // #1485: an outer MTP `dotnet test` sets DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY to its own cwd, and MTP inside the
    // sandbox would create `<it>/TestResults` on a read-only or hidden host path (Stryker found 0 tests). Set on the host, it
    // is unset inside the small tier's sandbox through both runners. Fails on a3b338cb7~1, which passed it through.
    [Theory]
    [InlineData("test")]
    [InlineData("stryker")]
    public async Task RunAsync_InTheSmallTier_UnsetsTheHostTestCommandWorkingDirectoryAsync(string runner)
    {
        Environment.SetEnvironmentVariable(TestWorkingDirectoryVariable, _temp.Path);

        string output = await SmallTierProbe.RunAsync(_temp, runner, "echo \"testcwd:${DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY-unset}\"");

        Assert.Equal("unset", SmallTierProbe.Verdict(output, "testcwd:"), StringComparer.Ordinal);
    }

    // A packages folder strictly under a folder the home tmpfs closes is the host's own and is bound back: under the run's
    // TMPDIR (outside the home folders, closed as the temp root, or under ~/.cache, closed by that folder's tmpfs), or under
    // ~/.cache outside the TMPDIR, or under a TMPDIR that is ~/.cache itself. The guard answers the bind.
    [Theory]
    [InlineData("t", "t/packages")]
    [InlineData(".cache/t", ".cache/t/packages")]
    [InlineData("t", ".cache/packages")]
    [InlineData(".cache", ".cache/packages")]
    public void GuardNuGetPackagesBind_BindsAFolderStrictlyUnderAFolderTheHomeTmpfsClosesBack(string tempPlacement, string packagesFolder)
    {
        string home = UseFixtureHome(tempPlacement);
        string temp = Path.Combine(home, tempPlacement);
        string packages = Directory.CreateDirectory(Path.Combine(home, packagesFolder)).FullName;
        string repository = Directory.CreateDirectory(Path.Combine(temp, "repo")).FullName;
        string run = Directory.CreateDirectory(Path.Combine(temp, "run")).FullName;

        (string CanonicalSource, string RawDestination)? bind = StrykerRunner.GuardNuGetPackagesBind(packages, repository, run);

        Assert.Equal((StrykerRunner.CanonicalizePath(packages)!, packages), bind);
    }

    // A packages folder the home tmpfs closes that cannot be bound back is the could-not-start answer, before bwrap starts:
    // the fixture's ~/.cache itself is not bound (the guard answers null; the packages refusal naming ~/.cache), a folder
    // under the fixture's ~/.ssh is not bound either (#1485 delta review: ~/.ssh and ~/.gnupg are no bind roots; the
    // packages refusal naming ~/.ssh), and a folder under ~/.cache that contains the run's TMPDIR is bound but refused by
    // the closed-home guard, naming the TMPDIR as spelled. The ~/.ssh row fails on HEAD~1 of PR #1496 (967376d52~1), which
    // bound it back: the vacuity check.
    [Theory]
    [InlineData(".cache", null)]
    [InlineData(".ssh/packages", null)]
    [InlineData(".cache/p", ".cache/p/t")]
    public async Task RunAsync_InTheSmallTier_APackagesFolderTheHomeTmpfsCannotBindBack_IsTheCouldNotStartAnswerAsync(
        string packagesFolder,
        string? tempPlacement)
    {
        string home = UseFixtureHome(tempPlacement);
        string packages = Directory.CreateDirectory(Path.Combine(home, packagesFolder)).FullName;
        StrykerRunRequest request = StrykerRequest("/usr", packages);
        bool bound = tempPlacement is not null;
        (string CanonicalSource, string RawDestination)? expectedBind = bound ? (StrykerRunner.CanonicalizePath(packages)!, packages) : null;
        string refusal = bound
            ? HomeTmpfsArguments.BindRefusal(packages, BuildSandboxArguments.SpelledAndReal(Path.GetTempPath())[0])
            : HomeTmpfsArguments.PackagesRefusal(packages, ClosedMountOf(Path.Combine(home, packagesFolder.Split('/')[0])));

        Assert.Equal(expectedBind, StrykerRunner.GuardNuGetPackagesBind(packages, request.RepositoryRoot, request.RunTempDirectory));
        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: TimeSpan.FromMinutes(1), Token);

        AssertStrykerCouldNotStart(request, result, refusal);
    }

    // The closed home mount that is the real path of `folder` (Ordinal), not picked by its index in the list.
    private static string ClosedMountOf(string folder)
    {
        string? real = PathHelper.ResolveFinal(folder);
        Assert.NotNull(real);
        return Assert.Single(BubblewrapArguments.ClosedHomeMounts(), mount => string.Equals(mount, real, StringComparison.Ordinal));
    }

    // A Stryker version folder that is a closed home folder would mount the host's ~/.cache back over the tmpfs: the
    // could-not-start answer with the gate guard's text.
    [Fact]
    public async Task RunAsync_InTheSmallTier_AVersionFolderThatIsAClosedHomeFolder_IsTheCouldNotStartAnswerAsync()
    {
        _ = UseFixtureHome(tempPlacement: null);
        string closed = BubblewrapArguments.ClosedHomeMounts()[0];
        StrykerRunRequest request = StrykerRequest(closed, packages: null);

        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: TimeSpan.FromMinutes(1), Token);

        AssertStrykerCouldNotStart(request, result, HomeTmpfsArguments.BindRefusal(closed, closed));
    }

    // A repository root that contains a closed home folder ($HOME itself) is the test process's could-not-start answer, with
    // the gate guard's text, before bwrap is resolved or started.
    [Fact]
    public async Task RunAsync_InTheSmallTier_ARepositoryThatContainsAClosedHomeFolder_IsTheCouldNotStartAnswerAsync()
    {
        string home = UseFixtureHome(tempPlacement: null);
        string closed = BubblewrapArguments.ClosedHomeMounts()[0];
        string repository = Path.GetDirectoryName(closed)!;
        TestRunRequest request = SmallTierTestRequest(repository, Path.Combine(home, "bin"), Path.Combine(closed, "results"));

        TestRunResult result = await TestProcessRunner.RunAsync(request, Token);

        AssertTestCouldNotStart(request, result, HomeTmpfsArguments.BindRefusal(repository, closed));
    }

    // A command whose executable lies under a closed home folder (a dotnet under ~/.cache) gets its folder bound back
    // read-only after the home tmpfs and before the remounts, or the tmpfs would hide it.
    [Fact]
    public void Build_BindsTheFolderOfAnExecutableUnderAClosedHomeFolderBackReadOnly()
    {
        string home = UseFixtureHome(tempPlacement: null);
        string dotnet = Path.Combine(Directory.CreateDirectory(Path.Combine(home, ".cache", "dotnet")).FullName, "dotnet");
        File.WriteAllText(dotnet, string.Empty);
        string dotnetRoot = Path.GetDirectoryName(PathHelper.ResolveFinal(dotnet))!;
        string[] homeTmpfs = HomeTmpfsArguments.Each("--tmpfs");

        List<string> arguments = BubblewrapArguments.Build(_temp.Path, _temp.Path, _temp.Combine("run"), _temp.Path, [], [dotnet]);

        int tmpfs = IndexOfSequence(arguments, homeTmpfs);
        int bind = IndexOfSequence(arguments, ["--ro-bind", dotnetRoot, dotnetRoot]);
        int remount = IndexOfSequence(arguments, HomeTmpfsArguments.Each("--remount-ro"));
        Assert.True(tmpfs >= 0 && bind > tmpfs && remount > bind, "the dotnet root must be bound between the home tmpfs and the remounts: " + string.Join(' ', arguments));
    }

    // The fixture $HOME, made this process's HOME: `<host ~/.cache>/sy11a-ht-<id>/home` with a `.cache` folder, and, for a
    // placement, TMPDIR set to the folder `<home>/<placement>`. Skips where the host has no home folder to hold it outside
    // /tmp (a skip is not a pass).
    private string UseFixtureHome(string? tempPlacement)
    {
        string hostHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.SkipUnless(Path.IsPathFullyQualified(hostHome), "this host has no home folder");
        string root = Path.Combine(hostHome, ".cache", "sy11a-ht-" + Guid.NewGuid().ToString("N")[..12]);
        Assert.SkipWhen(PathHelper.EqualsOrUnder(PathHelper.ResolveFinal(hostHome) ?? hostHome, "/tmp", StringComparison.Ordinal), "the host's home lies under /tmp");
        string home = Path.Combine(root, "home");
        try
        {
            _ = Directory.CreateDirectory(Path.Combine(home, ".cache"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("the host's ~/.cache cannot hold the fixture home: " + ex.Message);
        }

        _root = root;
        Environment.SetEnvironmentVariable(HomeVariable, home);
        if (tempPlacement is not null)
        {
            Environment.SetEnvironmentVariable(TempVariable, Directory.CreateDirectory(Path.Combine(home, tempPlacement)).FullName);
        }

        return home;
    }

    // The small tier's Stryker run of `/bin/sh -c true` with the repository and the run folder under the test's temp
    // directory; skips where no trusted bwrap resolves (the refusal comes after the resolution).
    private StrykerRunRequest StrykerRequest(string versionDirectory, string? packages)
    {
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        string run = Directory.CreateDirectory(_temp.Combine("run")).FullName;
        Assert.SkipUnless(
            SandboxProgramTrust.Resolve(PreflightChecks.BubblewrapExecutable, repository).Path is not null,
            "this host has no trusted bwrap");
        return new StrykerRunRequest("/bin/sh", versionDirectory, ["-c", "true"], run, repository, repository, "small", packages);
    }

    private static void AssertStrykerCouldNotStart(StrykerRunRequest request, StrykerRunResult result, string refusal)
    {
        AssertCouldNotStart(
            $"could not start Stryker {request.StrykerExecutablePath} in {request.TestProjectSourceDirectory}: {refusal}",
            (result.ExitCode, result.HardKilled, result.Output));
    }

    // The small tier's test run of `/bin/sh` on a stand-in `Probe.Tests.dll` in `targetDirectory` (created).
    private static TestRunRequest SmallTierTestRequest(string repository, string targetDirectory, string results)
    {
        string target = Path.Combine(Directory.CreateDirectory(targetDirectory).FullName, "Probe.Tests.dll");
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        return new TestRunRequest("/bin/sh", target, results, repository, "Probe.Tests", limit, "Probe.Tests.trx", []);
    }

    private static void AssertTestCouldNotStart(TestRunRequest request, TestRunResult result, string refusal)
    {
        AssertCouldNotStart(
            $"could not start {request.TargetPath} in {Path.GetDirectoryName(request.TargetPath)}: {refusal}",
            (result.ExitCode, result.HardKilled, result.Output));
    }

    // The could-not-start answer of either runner: exit -1, not hard-killed, and the runner's text.
    private static void AssertCouldNotStart(string expected, (int ExitCode, bool HardKilled, string Output) result)
    {
        Assert.Equal(-1, result.ExitCode);
        Assert.False(result.HardKilled);
        Assert.Equal(expected, result.Output, StringComparer.Ordinal);
    }

    private static int IndexOfSequence(List<string> arguments, IReadOnlyList<string> sequence)
    {
        for (int i = 0; i + sequence.Count <= arguments.Count; i++)
        {
            if (arguments.Skip(i).Take(sequence.Count).SequenceEqual(sequence, StringComparer.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    // #1485 review minor 1: a TMPDIR under the fixture's ~/.cache gets no tmpfs of its own (the folder's hides it), so a bind
    // that contains the TMPDIR but not ~/.cache - the overlay source, or the dotnet root bound back for an executable there -
    // would mount the host's TMPDIR back over the tmpfs: refused with the gate guard's text, naming the TMPDIR (by its
    // spelling for the spelled overlay, by its real path for the dotnet root, which is bound by its real path).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_RefusesABindThatContainsATempDirectoryUnderTheHomeCache(bool executableRoot)
    {
        string home = UseFixtureHome(tempPlacement: ".cache/x/tmp");
        string container = Path.Combine(home, ".cache", "x");
        string dotnet = Path.Combine(container, "dotnet");
        File.WriteAllText(dotnet, string.Empty);
        IReadOnlyList<string> temp = BuildSandboxArguments.SpelledAndReal(Path.GetTempPath());
        string bind = executableRoot ? Path.GetDirectoryName(PathHelper.ResolveFinal(dotnet))! : container;
        string overlay = executableRoot ? _temp.Path : container;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(
            () => BubblewrapArguments.Build(_temp.Path, overlay, _temp.Combine("run"), _temp.Path, [], [dotnet]));

        Assert.Equal(HomeTmpfsArguments.BindRefusal(bind, executableRoot ? temp[^1] : temp[0]), refusal.Message, StringComparer.Ordinal);
    }

    // #1485 review minor 1: a --chdir under the fixture's ~/.cache (beside a TMPDIR there) that no bind mounts back would fail
    // inside bwrap: refused before it starts, naming the closed folder.
    [Fact]
    public void Build_RefusesAWorkingDirectoryUnderTheHomeCacheThatNoBindMountsBack()
    {
        string home = UseFixtureHome(tempPlacement: ".cache/x/tmp");
        string workingDirectory = Directory.CreateDirectory(Path.Combine(home, ".cache", "x", "src")).FullName;
        string closed = BubblewrapArguments.ClosedHomeMounts()[0];

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(
            () => BubblewrapArguments.Build(_temp.Path, _temp.Path, _temp.Combine("run"), workingDirectory, [], ["cmd"]));

        Assert.Equal(HomeTmpfsArguments.WorkingDirectoryRefusal(workingDirectory, closed), refusal.Message, StringComparer.Ordinal);
    }

    // #1485 review minor 3: a relative HOME names no folder to close, and a TMPDIR equal to HOME cannot get a tmpfs without
    // hiding HOME: the closed-mount list is refused, with the gate's #1473 words for the second.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosedHomeMounts_ARelativeHomeOrATempDirectoryThatIsHome_IsRefused(bool relativeHome)
    {
        string expected = UseUnusableHome(relativeHome);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => BubblewrapArguments.ClosedHomeMounts());

        Assert.Equal(expected, refusal.Message, StringComparer.Ordinal);
    }

    // #1485 review minor 3: through the test process runner both are the could-not-start answer (exit -1), never a run.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_InTheSmallTier_ARelativeHomeOrATempDirectoryThatIsHome_IsTheTestCouldNotStartAnswerAsync(bool relativeHome)
    {
        string expected = UseUnusableHome(relativeHome);
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        TestRunRequest request = SmallTierTestRequest(repository, Path.Combine(repository, "bin"), Path.Combine(repository, "results"));

        TestRunResult result = await TestProcessRunner.RunAsync(request, Token);

        AssertTestCouldNotStart(request, result, expected);
    }

    // #1485 review minor 3: through the Stryker runner both are the could-not-start answer (exit -1), never a run.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_InTheSmallTier_ARelativeHomeOrATempDirectoryThatIsHome_IsTheStrykerCouldNotStartAnswerAsync(bool relativeHome)
    {
        string expected = UseUnusableHome(relativeHome);
        StrykerRunRequest request = StrykerRequest("/usr", packages: null);

        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: TimeSpan.FromMinutes(1), Token);

        AssertStrykerCouldNotStart(request, result, expected);
    }

    // #1485 review minor 4: the closed mounts of a fixture home with all three folders and TMPDIR `<home>/t`, as a literal
    // list of real paths in mount order, so dropping or reordering any entry fails (the order rows compare the builder with
    // HomeTmpfsArguments.Each, which reads the same list).
    [Fact]
    public void ClosedHomeMounts_ListsTheThreeHomeFoldersThenTheTempDirectory()
    {
        string home = UseFixtureHome(tempPlacement: "t");
        _ = Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        _ = Directory.CreateDirectory(Path.Combine(home, ".gnupg"));
        string? real = PathHelper.ResolveFinal(home);
        Assert.NotNull(real);
        string[] expected = [Path.Combine(real, ".cache"), Path.Combine(real, ".ssh"), Path.Combine(real, ".gnupg"), Path.Combine(real, "t")];

        IReadOnlyList<string> closed = BubblewrapArguments.ClosedHomeMounts();

        Assert.Equal(expected, closed, StringComparer.Ordinal);
    }

    // Makes $HOME unusable for the small tier and returns the refusal it answers with: a relative HOME (`.`, which exists, so
    // .NET keeps it as the user profile instead of an empty one), or the fixture home with TMPDIR set to it.
    private string UseUnusableHome(bool relativeHome)
    {
        if (relativeHome)
        {
            Environment.SetEnvironmentVariable(HomeVariable, ".");
            return HomeTmpfsArguments.RelativeHomeRefusal(".");
        }

        Environment.SetEnvironmentVariable(TempVariable, UseFixtureHome(tempPlacement: null));
        return SandboxHomeTmpfs.TempDirectoryIsHomeRefusal;
    }

    // #1485: a blank HOME, or a relative one that does not exist from the current folder, is what GetFolderPath answers ""
    // for; the small tier reads HOME as spelled and refuses it instead of closing nothing.
    [Theory]
    [InlineData("  ")]
    [InlineData("sy11a-absent-1485-home")]
    public void ClosedHomeMounts_ABlankOrMissingRelativeHome_IsRefused(string home)
    {
        Environment.SetEnvironmentVariable(HomeVariable, home);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => BubblewrapArguments.ClosedHomeMounts());

        Assert.Equal(HomeTmpfsArguments.RelativeHomeRefusal(home), refusal.Message, StringComparer.Ordinal);
    }
}
