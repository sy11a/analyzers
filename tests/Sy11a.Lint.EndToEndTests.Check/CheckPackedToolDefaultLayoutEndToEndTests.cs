using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// #1072's exact shape, exercised the way the issue's last demand names it: on the PACKED tool - install and run, not
/// bin. The fixture home holds a DEFAULT-layout packages root (<c>&lt;home&gt;/.nuget/packages</c>) with the packed
/// sy11a-lint installed INSIDE it (see <see cref="PackedLintTool"/>), and the check under that HOME resolves the same
/// root. The sandbox decision then sees the #1072 candidate - the packages root under <c>~/.nuget</c> with the running
/// tool's own directory (a read-only path of the plan) inside it. The regression refused exactly this shape closed
/// (SY-SANDBOX, exit 2, "is or contains the plan's read-only path"), which broke every default-layout run; the skip
/// must keep it clean. The row pins the full pipeline on the installed tool: the run reaches the sandbox decision
/// path (bwrap starts), the restore and the build complete, and the exit is the fixture's own clean exit with no
/// SY-SANDBOX or SY-BUILD notification. The row's own invariant: the policy package is consumed from the tool's OWN
/// feed at the POLICY package's version (the Release pack the tool's closure names), never from PackedPolicy's Debug
/// pack - see <see cref="PackedLintTool.WriteFeedConsumptionAsync"/>. Linux only, like every row here: the sandbox is the thing under test.
/// </summary>
public sealed class CheckPackedToolDefaultLayoutEndToEndTests(PackedPolicy policy, PackedLintTool tool) :
    IDisposable, IClassFixture<PackedLintTool>
{
    private readonly CheckRepo _repo = new(policy);

    [Fact]
    public async Task ACheckUnderADefaultLayoutHomeHoldingThePackedTool_IsNotTheSandboxRefusalAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        string sarifPath = Path.Combine(_repo.Root, "out", "check.sarif");

        // The default layout's spellings: HOME is the fixture home, the packages root its ~/.nuget/packages (set
        // explicitly so no inherited NUGET_PACKAGES can change the shape), the HTTP cache its
        // ~/.local/share/NuGet/http-cache. The run executes the INSTALLED tool, never the build output.
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["HOME"] = tool.HomeDirectory,
            ["NUGET_PACKAGES"] = tool.PackagesRoot,
            ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(tool.HomeDirectory, ".local", "share", "NuGet", "http-cache"),

            // The default TMPDIR; beside the fixture home the gate admits no temp directory outside /tmp and it (#1422).
            ["TMPDIR"] = "/tmp",
        };

        // The fixture resolves sy11a.analyzers from THIS fixture's feed at the POLICY package's version (the Release
        // pack the tool's closure names), not from PackedPolicy's Debug pack: the policy bytes must be the tool's own
        // tree, or the tool's policy-hash check (correctly) refuses a pack of another configuration.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await tool.WriteFeedConsumptionAsync(_repo.Wrapper, _repo.Root, cancellationToken);

        ToolRun run = await RunAsync(
            ["check", "--full", Path.Combine(_repo.Root, "Clean"), "--output", sarifPath],
            environment,
            toolDirectory: tool.ToolDirectory,
            workingDirectory: _repo.Root);

        // The shape itself: without the running tool's directory INSIDE the packages root there is no #1072 candidate
        // here at all, and the row would pin nothing.
        Assert.StartsWith(tool.PackagesRoot + Path.DirectorySeparatorChar, tool.ToolDirectory, StringComparison.Ordinal);

        try
        {
            run = LoadSarif(run, sarifPath);
            run.AssertExit(0);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // AssertExit's first line (the exit code and the run's first problem) stays the message's first line; the
            // provenance, built only now and after the run, follows it.
            throw new InvalidOperationException(
                exception.Message + Environment.NewLine + await tool.DescribePolicyPackageAsync(cancellationToken),
                exception);
        }

        Assert.Contains("sandbox: bwrap", run.Stdout.Split('\n', StringSplitOptions.TrimEntries), StringComparer.Ordinal);
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX" or "SY-BUILD");
    }

    public void Dispose() => _repo.Dispose();

    private static void RequireLinuxSandbox()
    {
        Assert.SkipUnless(
            OperatingSystem.IsLinux(),
            "the restore sandbox's $HOME plan and bwrap are Linux only (sandbox: none (platform) elsewhere); #1072's shape is a sandbox-decision shape");
    }
}
