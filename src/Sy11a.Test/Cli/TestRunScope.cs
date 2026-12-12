using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The owner of one `check` or `mutate` run's own folders (#1369 S4-1b): the
// run's temp root (CommonSteps.CreateTempRoot) and its sandbox decision
// (TestSandboxDecision), shared by CheckCommand and MutateDispatcher so the
// two owners keep one shape. The owner holds it with `using` for the whole
// run, so the run's packages folder outlives the restore, the graph read and
// the build that read it; Dispose deletes that folder, then the temp root. A
// temp root the gate refuses (a TMPDIR of the #1422 refusals, a temp root,
// TMPDIR or link hop at or under the repository, #1388, a temp folder that
// cannot hold it, #1384) is `Refusal`, with nothing created: the owner
// reports it as SYT-PREFLIGHT, exit 2, before anything else runs.
internal sealed class TestRunScope : IDisposable
{
    private readonly string? _tempRoot;

    private TestRunScope(string repositoryRoot, string? tempRoot, string? refusal)
    {
        _tempRoot = tempRoot;
        Refusal = refusal;
        Sandbox = new TestSandboxDecision(repositoryRoot);
    }

    // The temp root refusal, or null when the run has its temp root.
    public string? Refusal { get; }

    public TestSandboxDecision Sandbox { get; }

    // The run's temp root; only a scope without a refusal has one.
    public string TempRoot => _tempRoot ?? throw new InvalidOperationException("the run's temp root was refused: " + Refusal);

    public static TestRunScope Start(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        string tempRoot;
        try
        {
            tempRoot = CommonSteps.CreateTempRoot(repositoryRoot);
        }
        catch (BuildSandboxException ex)
        {
            return new TestRunScope(repositoryRoot, tempRoot: null, ex.Message);
        }

        return new TestRunScope(repositoryRoot, tempRoot, refusal: null);
    }

    public void Dispose()
    {
        Sandbox.Dispose();
        if (_tempRoot is null)
        {
            return;
        }

        CommonSteps.DeleteTempRoot(_tempRoot);
    }
}
