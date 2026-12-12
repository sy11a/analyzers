using System.Text.Json.Nodes;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1388: the temp root of profile mode and of the --affected reads (AffectedTempRoot.TryCreateOutside) is created under the
/// RESOLVED TMPDIR, and a TMPDIR spelled at or under the repository, resolved through a link at or under it, relative or
/// spelled with <c>..</c> is refused with the BuildSandboxException the callers map to SY-SANDBOX, exit 2, leaving no
/// directory behind. The rows set the process TMPDIR, which is process-wide, so the class runs in the serial collection.
/// </summary>
[Collection(GateEnvironmentTests.SerialName)]
public sealed class AffectedTempRootTmpdirTests : IDisposable
{
    private const string Prefix = "sy11a-tmpdir-test-";

    private readonly string _root;

    private readonly string _repository;

    private readonly string _outside;

    private readonly string _holder;

    public AffectedTempRootTmpdirTests()
    {
        _root = Directory.CreateTempSubdirectory("sy11a-tmpdir-").FullName;
        _repository = CreatePrivateDirectory(Path.Combine(_root, "repo"));
        _outside = CreatePrivateDirectory(Path.Combine(_root, "outside"));
        _holder = CreatePrivateDirectory(Path.Combine(_root, "holder"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The TMPDIR shapes the gate refuses: the spelling of row 1 (<repo>/tmp, a link to a directory outside), the link hop
    // of row 2 (<holder>/t -> <repo>/l -> outside), a relative spelling and one with a `..` segment (row 4).
    public static TheoryData<string, string> RefusedTemporaryDirectories
    {
        get
        {
            return new()
            {
                { "spelled-under-repository", "(TMPDIR) is spelled at or under the repository {repo}" },
                { "link-hop-under-repository", "(TMPDIR) resolves through the link {repo}/l, which is or lies under the repository {repo}" },
                { "relative", "(TMPDIR) is not an absolute path" },
                { "dot-dot", "(TMPDIR) contains a '.' or '..' segment" },
            };
        }
    }

    [Theory]
    [MemberData(nameof(RefusedTemporaryDirectories))]
    public void TryCreateOutside_ARefusedTemporaryDirectory_ThrowsBuildSandboxExceptionAndLeavesNoTempRoot(string shape, string expected)
    {
        RequireLinux();
        string temporaryDirectory = TemporaryDirectory(shape);
        using EnvironmentScope scope = new(("TMPDIR", temporaryDirectory));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => AffectedTempRoot.TryCreateOutside(_repository, Prefix, out _));

        Assert.Contains(expected.Replace("{repo}", _repository, StringComparison.Ordinal), exception.Message, StringComparison.Ordinal);
        Assert.Contains("(decision 0009, #1388)", exception.Message, StringComparison.Ordinal);
        AssertNoTempRootLeft();
    }

    // Row 3: a TMPDIR spelled through a link outside the repository is accepted, and the root is created under its real
    // directory, so the host never reads the run tree through the link.
    [Fact]
    public void TryCreateOutside_ATemporaryDirectoryThroughALinkOutsideTheRepository_CreatesTheRootUnderTheResolvedDirectory()
    {
        RequireLinux();
        string spelled = Directory.CreateSymbolicLink(Path.Combine(_holder, "t"), _outside).FullName;
        using EnvironmentScope scope = new(("TMPDIR", spelled));

        bool outside = AffectedTempRoot.TryCreateOutside(_repository, Prefix, out string tempRoot);

        Assert.True(outside);
        Assert.True(Directory.Exists(tempRoot));
        Assert.Equal(PathHelper.ResolveFinal(spelled), Path.GetDirectoryName(tempRoot));
        Assert.StartsWith(Prefix, Path.GetFileName(tempRoot), StringComparison.Ordinal);
        AffectedTempRoot.Delete(tempRoot);
    }

    // Row 7 (regression): a TMPDIR that IS the repository still lands the root inside it: TryCreateOutside answers false and
    // removes the root, and WorkspaceTempRoot.Create keeps its "lies inside the repository" refusal.
    [Fact]
    public void ATemporaryDirectoryThatIsTheRepository_IsStillTheInsideTheRepositoryAnswer()
    {
        using EnvironmentScope scope = new(("TMPDIR", _repository));

        bool outside = AffectedTempRoot.TryCreateOutside(_repository, Prefix, out string tempRoot);
        WorkspaceException exception = Assert.Throws<WorkspaceException>(() => WorkspaceTempRoot.Create(_repository, Prefix));

        Assert.False(outside);
        Assert.False(Directory.Exists(tempRoot));
        Assert.Contains("lies inside the repository " + _repository, exception.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_repository));
    }

    // Row 6: the --affected entry maps the refusal to SY-SANDBOX, not to a git failure, and keeps the refusal as the inner
    // exception.
    [Fact]
    public async Task GetChangedLinesPairingMoves_ATemporaryDirectorySpelledUnderTheRepository_IsSySandboxAsync()
    {
        RequireLinux();
        string baseSha = await InitRepositoryAsync();
        string temporaryDirectory = TemporaryDirectory("spelled-under-repository");
        using EnvironmentScope scope = new(("TMPDIR", temporaryDirectory));

        AffectedException exception = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetChangedLinesPairingMovesAsync(_repository, baseSha, Prefix, TestContext.Current.CancellationToken));

        Assert.Equal("SY-SANDBOX", exception.RuleId);
        Assert.Contains("is spelled at or under the repository " + _repository, exception.Message, StringComparison.Ordinal);
        BuildSandboxException inner = Assert.IsType<BuildSandboxException>(exception.InnerException);
        Assert.Equal(exception.Message, inner.Message);
        AssertNoTempRootLeft();
    }

    // Row 5: the profile prologue reports the refusal of the temp root as SY-SANDBOX, exit 2. The body opens the temp root
    // the way the lint's profile check and census do, before anything is built.
    [Fact]
    public async Task ProfilePrologue_ATemporaryDirectorySpelledUnderTheRepository_ReportsSySandboxWithExitTwoAsync()
    {
        RequireLinux();
        string workspace = CreatePrivateDirectory(Path.Combine(_root, "workspace"));
        await CreateValidWorkspaceAsync(workspace);
        string temporaryDirectory = TemporaryDirectory("spelled-under-repository");
        TempRootBodyAction action = new();
        int exitCode;
        using (EnvironmentScope scope = new(("TMPDIR", temporaryDirectory)))
        {
            exitCode = await action.InvokeAsync(new WorkspaceArguments(workspace, BaseRef: null), TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, exitCode);
        Assert.False(action.BodyFinished, "the body ran past its temp root");
        string report = Assert.Single(Directory.GetFiles(Path.Combine(workspace, "reports"), "*.json"));
        JsonNode problem = Assert.Single(JsonNode.Parse(await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken))!["problems"]!.AsArray())!;
        Assert.Equal("SY-SANDBOX", (string?)problem["id"]);
        Assert.Contains("is spelled at or under the repository " + _repository, (string?)problem["message"], StringComparison.Ordinal);
        AssertNoTempRootLeft();
    }

    // The TMPDIR spelling of a shape of the theory; the links and directories it needs are created here.
    private string TemporaryDirectory(string shape)
    {
        switch (shape)
        {
            case "spelled-under-repository":
                {
                    return Directory.CreateSymbolicLink(Path.Combine(_repository, "tmp"), _outside).FullName;
                }

            case "link-hop-under-repository":
                {
                    string hop = Directory.CreateSymbolicLink(Path.Combine(_repository, "l"), _outside).FullName;
                    return Directory.CreateSymbolicLink(Path.Combine(_holder, "t"), hop).FullName;
                }

            case "relative":
                {
                    return Path.Combine("relative", "tmp");
                }

            case "dot-dot":
                {
                    _ = CreatePrivateDirectory(Path.Combine(_outside, "a"));
                    _ = CreatePrivateDirectory(Path.Combine(_outside, "b"));
                    return _outside + "/a/../b";
                }

            default:
                {
                    throw new ArgumentOutOfRangeException(nameof(shape), shape, message: null);
                }
        }
    }

    // No prefixed temp root anywhere the TMPDIR of a row could have put one: the outside directory (and its children), the
    // holder, the repository, and the test host's working directory (a relative TMPDIR).
    private void AssertNoTempRootLeft()
    {
        string[] places = [_outside, _holder, _repository];
        Assert.Empty(places.SelectMany(place => Directory.EnumerateDirectories(place, Prefix + "*", SearchOption.AllDirectories)));
        string relative = Path.GetFullPath(Path.Combine("relative", "tmp"));
        Assert.False(Directory.Exists(relative) && Directory.EnumerateDirectories(relative, Prefix + "*").Any(), "a temp root was created under the relative TMPDIR");
    }

    // The repository as a git work tree with one (empty) commit, the base of the rows, and an untracked solution file; returns
    // the commit.
    private async Task<string> InitRepositoryAsync()
    {
        await Git.InitAsync(_repository);
        _ = await Git.RunAsync(_repository, "commit", "-q", "--allow-empty", "-m", "base");
        await File.WriteAllTextAsync(Path.Combine(_repository, "Fixture.slnx"), "<Solution />\n", TestContext.Current.CancellationToken);
        return await Git.RunAsync(_repository, "rev-parse", "HEAD");
    }

    // The repository, and a valid gate.json in the workspace (outside the repository) that names it and its solution.
    private async Task CreateValidWorkspaceAsync(string workspace)
    {
        _ = await InitRepositoryAsync();
        JsonObject gate = JsonNode.Parse("""{ "targetBranch": "base", "build": { "tool": "dotnet", "solution": "Fixture.slnx" } }""")!.AsObject();
        gate["repository"] = _repository;
        gate["engine"] = new JsonObject { ["version"] = WorkspaceEngine.VersionOf(typeof(ProfileErrorReport).Assembly) };
        await File.WriteAllTextAsync(Path.Combine(workspace, "gate.json"), gate.ToJsonString(), TestContext.Current.CancellationToken);
    }

    private static string CreatePrivateDirectory(string path)
    {
        return OperatingSystem.IsWindows()
            ? Directory.CreateDirectory(path).FullName
            : Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the resolved TMPDIR and its refusals are the sandboxed platform's (Linux only); symlinks need privileges on Windows.");

    // The lint's profile prologue with a body that opens the run's temp root first, as ProfileCheckAction and CensusAction
    // do, and records whether it got past it.
    private sealed class TempRootBodyAction()
        : WorkspaceAction<WorkspaceArguments>(ProfileErrorReport.Check.Tool, ProfileErrorReport.Check, typeof(ProfileErrorReport).Assembly)
    {
        public bool BodyFinished { get; private set; }

        protected override WorkspaceArguments ReadArguments(WorkspaceArguments input) => input;

        protected override ProfileProblem? MapToolException(Exception exception) => ProfileErrorReport.MapLintException(exception);

        protected override async Task<int> RunToolAsync(string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, CancellationToken ct)
        {
            string tempRoot = WorkspaceTempRoot.Create(settings.Repository, Prefix);
            WorkspaceTempRoot.Delete(tempRoot);
            await Task.Yield();
            BodyFinished = true;
            return 0;
        }
    }
}
