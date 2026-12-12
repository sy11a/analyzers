using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

// #1379: the run's temp root (`sy11a-lint-<guid>` under TMPDIR) holds the gate's own run tree. Inside the repository - a writable
// bind of the restore and the build sandboxes - sandboxed repository code could rename it and plant a forged one, so check mode
// refuses such a TMPDIR as SY-SANDBOX, exit 2, before anything is written into the temp root, and removes it. The refusal is the
// sandbox's, so the row needs Linux.
public sealed class CheckTempRootPlacementEndToEndTests : IDisposable
{
    private readonly CheckRepo _repo;

    public CheckTempRootPlacementEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task ATmpdirInsideTheRepository_IsASandboxProblemAndLeavesNoRunTreeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only (sandbox: none (platform) elsewhere)");
        _repo.CopyFixture("Clean", "Clean");
        string target = Path.Combine(_repo.Root, "Clean");
        string tmpdir = Directory.CreateDirectory(Path.Combine(target, "tmp")).FullName;
        Dictionary<string, string> environment = new(_repo.Policy.Environment, StringComparer.Ordinal) { ["TMPDIR"] = tmpdir };

        ToolRun run = await RunAsync(
            ["check", "--full", target, "--output", Path.Combine(_repo.Root, "out", "check.sarif")],
            environment,
            workingDirectory: target);

        run.AssertExit(2);
        Assert.True(run.Stderr.StartsWith("SY-SANDBOX: the run's temp root " + tmpdir, StringComparison.Ordinal), run.Describe());
        Assert.Contains("sy11a-lint: could not check", run.Stderr, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(tmpdir, "sy11a-lint-*"));
    }
}
