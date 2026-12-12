using System.Globalization;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The parent's side of the load child that needs no child (#1369 S2b review minors): on Linux a load with no bwrap is refused
/// before anything starts (<see cref="LoadChildProcess"/>), and the output tail a refused answer quotes cuts every line at 400
/// characters without splitting a surrogate pair (<see cref="LoadChildResults"/>).
/// </summary>
public sealed class LoadChildParentTests : IDisposable
{
    private const string Nonce = "00112233445566778899AABBCCDDEEFF";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // #1369 review minor 5: the sandbox decision gives Linux a bwrap or refuses the load first, so a null bwrap reaching the
    // child's start is a broken invariant: SY-SANDBOX, no child started, never an unsandboxed load. On the base commit the
    // child ran unsandboxed here and its exit was the answer.
    [Fact]
    public async Task ALoadOnLinuxWithNoBwrap_IsSySandboxBeforeAnyChildStartsAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux's (decision 0009)");
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        string run = Directory.CreateDirectory(_temp.Combine("run")).FullName;
        string project = _temp.WriteFile("repo/App/App.csproj", "<Project />\n");
        LoadChildInvocation invocation = new([project], repository, repository, GlobalProperties: null, BubblewrapPath: null, Packages: null, Workspace: null);

        LoadOutcome.Failed failure = await LoadChildRefusal.RefusedAsync(invocation, run, Token);

        Assert.Equal("the load sandbox cannot run the workspace load: the load on Linux has no bwrap, and the workspace load never runs unsandboxed on Linux", failure.Reason);
    }

    // #1369 review minor 2: a child that exits 1 with no result and writes one huge line: the refusal quotes the tail with that
    // line cut at 400 characters and the cut said with its length; a line of exactly 400 is whole, and a cut that would split
    // a surrogate pair keeps the pair out whole. On the base commit every line was quoted whole.
    [Fact]
    public async Task TheOutputTailOfARefusedChild_CutsLongLinesWithoutSplittingASurrogatePairAsync()
    {
        string huge = new('x', 100_000);
        string exact = new('y', 400);
        string pair = new string('p', 399) + "\U0001F600" + new string('q', 10);
        string output = "first line\n" + huge + "\n" + exact + "\r\n" + pair + "\nlast line\n";

        LoadOutcome.Failed failure = await RefusedWithTailAsync(new BuildProcessResult(1, output));

        Assert.Equal(LoadOutcome.SandboxRuleId, failure.RuleId);
        Assert.Contains("Output tail of the load child (exit 1):", failure.Reason, StringComparison.Ordinal);
        string[] tail = failure.Reason[(failure.Reason.IndexOf("Output tail of the load child (exit 1):", StringComparison.Ordinal) + "Output tail of the load child (exit 1):".Length)..]
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            [
                "first line",
                new string('x', 400) + "... (99600 more chars cut)",
                exact,
                new string('p', 399) + "... (12 more chars cut)",
                "last line",
            ],
            tail,
            StringComparer.Ordinal);
        Assert.True(failure.Reason.Length < 4000, "the refusal grew with the child's output: " + failure.Reason.Length.ToString(CultureInfo.InvariantCulture));
    }

    // A pair that ends exactly at the bound is kept whole: only a high surrogate at the last kept place moves the cut.
    [Fact]
    public async Task APairEndingAtTheBound_IsKeptWholeAsync()
    {
        string line = new string('p', 398) + "\U0001F600tail";

        LoadOutcome.Failed failure = await RefusedWithTailAsync(new BuildProcessResult(1, line + "\n"));

        Assert.Contains(new string('p', 398) + "\U0001F600... (4 more chars cut)", failure.Reason, StringComparison.Ordinal);
    }

    // The child's answer is read for a request whose result file was never written: the reader refuses it (SY-SANDBOX) after a
    // non-zero exit, so the refusal quotes the child's output tail.
    private async Task<LoadOutcome.Failed> RefusedWithTailAsync(BuildProcessResult child)
    {
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        string run = Directory.CreateDirectory(_temp.Combine("run")).FullName;
        string project = _temp.WriteFile("repo/App/App.csproj", "<Project />\n");
        ToolPackages packages = new(Directory.CreateDirectory(_temp.Combine("run-packages")).FullName, Directory.CreateDirectory(_temp.Combine("host-packages")).FullName);
        LoadChildInvocation invocation = new([project], repository, repository, GlobalProperties: null, BubblewrapPath: "/usr/bin/bwrap", packages, Workspace: null);
        LoadRequest request = new(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget(project, Path.Combine(run, "load-result-0.json"), Nonce)]);

        LoadBatchOutcome outcome = await LoadChildResults.ReadAsync(invocation, request, [[project]], run, child, Token);

        return Assert.IsType<LoadOutcome.Failed>(outcome.Failure);
    }
}
