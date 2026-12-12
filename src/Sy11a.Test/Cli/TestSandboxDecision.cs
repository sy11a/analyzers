using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The one sandbox decision of a sy11a-test run (#1369 S4-1b): the resolved
// bwrap, the restore's own network programs and the run's packages
// (ToolRestoreRun.DecideWithPackagesAsync, the gate's decision shared with
// sy11a-arch), made once and read by every sandboxed step of the run. Today
// that is the restore (TestRestore); the graph read and the build (#1369
// S4-2) read the same bwrap and the same packages, and the vacuity base
// tree (S4-3) gets packages of its own under the same bwrap.
//
// Lazy on purpose: the constructor does no I/O, and PrepareAsync decides on
// its first call only, so a run that ends before the restore (an early exit,
// the empty change set of #1368 C3) probes and creates nothing. Its answer is
// the refusal (the raw text; the caller reports it as SYT-PREFLIGHT, exit 2,
// never retried and never answered by a restore on the host) or null. Off
// the sandboxed platform the answer is null with no bwrap and no packages:
// the restore runs unsandboxed and says so.
//
// The owner of the run holds it with `using` until the run's temp root is
// deleted: Dispose deletes the run's packages folder, which the repository's
// obj/ names after the restore, so it outlives the restore, the graph read
// and the build that read it.
internal sealed class TestSandboxDecision : IDisposable
{
    // How the gate's refusals name sy11a-test's sandboxes (#1519,
    // ToolPackages.Sandboxes).
    internal const string Sandboxes = "the sandboxes of sy11a-test";

    private const string RunFolderPrefix = "sy11a-test-packages-";

    private bool _decided;

    private string? _refusal;

    public TestSandboxDecision(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        RepositoryRoot = repositoryRoot;
    }

    // The test rows' seam: a decision already made (`decision` and its
    // `packages`), which PrepareAsync answers without probing, so a row can
    // run the restore under a decision the host would not give (one with
    // no network programs). Dispose deletes the given packages' run folder,
    // as it does the decided ones. The run's own owners never use it.
    internal TestSandboxDecision(string repositoryRoot, ToolSandboxDecision decision, ToolPackages? packages)
        : this(repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(decision);
        _refusal = Take(decision, packages);
        _decided = true;
    }

    // The checkout the probes resolve their programs against (#951) and
    // the restore sandbox binds writable.
    public string RepositoryRoot { get; }

    public string? BubblewrapPath { get; private set; }

    public RestoreNetworkPrograms? Network { get; private set; }

    public ToolPackages? Packages { get; private set; }

    // The decision, made on the first call; every later call gets the same
    // answer without a second probe. The run's steps call it one after the
    // other, never concurrently. A call that threw (a cancellation) decided
    // nothing, so the next call decides.
    public async Task<string?> PrepareAsync(CancellationToken cancellationToken)
    {
        if (!_decided)
        {
            (ToolSandboxDecision decision, ToolPackages? packages) = await ToolRestoreRun.DecideWithPackagesAsync(RepositoryRoot, RunFolderPrefix, Sandboxes, cancellationToken).ConfigureAwait(false);
            _refusal = Take(decision, packages);
            _decided = true;
        }

        return _refusal;
    }

    public void Dispose()
    {
        ToolPackages? packages = Packages;
        Packages = null;
        ToolRestoreRun.DeleteRunFolder(packages);
    }

    // The decision's answer: its refusal, or null with its bwrap, network
    // programs and packages kept for the run's steps. A refused decision
    // keeps no packages: a run folder it came with is deleted here, so
    // none outlives the run (the made decision of the seam may carry one).
    private string? Take(ToolSandboxDecision decision, ToolPackages? packages)
    {
        if (decision.Refusal is { } refusal)
        {
            ToolRestoreRun.DeleteRunFolder(packages);
            return refusal;
        }

        BubblewrapPath = decision.BubblewrapPath;
        Network = decision.Network;
        Packages = packages;
        return null;
    }
}
