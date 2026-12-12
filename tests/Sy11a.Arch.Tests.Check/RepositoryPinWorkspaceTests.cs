using System.Runtime.Versioning;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The profile workspace under the repository pin (#1419, 4557f3195): <see cref="ProfileLoad.PinnedWorkspaceFiles"/> names
/// the workspace files a profile run reads - architecture.yaml, gate.json and verdicts.yaml beside it - and
/// <see cref="RepositoryPin.Holding"/> pins them as absolute paths, an absent one by its absence. A change made after the
/// pin (rewritten, made or removed) is SY-SANDBOX naming the file in the workspace; the repository's own changes are named
/// first. The pin is taken on a root outside git (the listing still probes git, a process), and checked directly with no
/// load. Linux only (decision 0009). On 7451c79c7 the workspace was not pinned at all.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class RepositoryPinWorkspaceTests : IDisposable
{
    // The repository under repo/, the workspace beside it under ws/: outside the repository, as in a profile run.
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static LoadBatchOutcome NothingLoaded => new(Failure: null, Loaded: []);

    private string Repository => _temp.Combine("repo");

    private string InWorkspace(string name) => _temp.Combine("ws", name);

    private IReadOnlyList<string> WorkspaceFiles => new ProfileLoad(InWorkspace("architecture.yaml"), BuildProperties: null, Workspace: _temp.Combine("ws")).PinnedWorkspaceFiles;

    // The repository (one source) and every workspace file but `absent`, then the pin of the repository holding the
    // workspace files, asserted to be taken.
    private async Task<RepositoryPin> PinnedWithoutAsync(string? absent)
    {
        _ = _temp.WriteFile("repo/src/a.cs", "class A { }\n");
        _ = Directory.CreateDirectory(_temp.Combine("ws"));
        foreach (string path in WorkspaceFiles)
        {
            string name = Path.GetFileName(path);
            if (!string.Equals(name, absent, StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(path, name + " as pinned\n", Token);
            }
        }

        RepositoryPin pin = (await RepositoryPin.TakeAsync(Repository, Token)).Holding(WorkspaceFiles, Token);
        Assert.Null(pin.Failure);
        return pin;
    }

    // The pin stats the workspace files through libc; Linux only, as the pin itself (decision 0009).
    private static void SkipOffLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the workspace pin stats through Linux's libc");

    // The three files a profile run reads, all in the manifest's directory, absolute even for a relative manifest path.
    [Fact]
    public void PinnedWorkspaceFiles_AreTheManifestGateJsonAndVerdictsBesideIt()
    {
        string workspace = Path.GetFullPath("ws");

        Assert.Equal(
            [Path.Combine(workspace, "architecture.yaml"), Path.Combine(workspace, "gate.json"), Path.Combine(workspace, "verdicts.yaml")],
            new ProfileLoad(Path.Combine("ws", "architecture.yaml"), BuildProperties: null, Workspace: workspace).PinnedWorkspaceFiles);
    }

    // Each workspace file the run reads, changed after the pin - rewritten, made where it was absent, or removed - refuses
    // the check, naming the file in the workspace.
    [Theory]
    [InlineData("architecture.yaml", "rewrite")]
    [InlineData("gate.json", "rewrite")]
    [InlineData("verdicts.yaml", "rewrite")]
    [InlineData("verdicts.yaml", "make")]
    [InlineData("architecture.yaml", "make")]
    [InlineData("gate.json", "remove")]
    public async Task Holding_AWorkspaceFileChangedAfterThePin_IsSySandboxInTheWorkspaceAsync(string name, string change)
    {
        SkipOffLinux();
        RepositoryPin pin = await PinnedWithoutAsync(change is "make" ? name : null);
        string path = InWorkspace(name);

        if (change is "remove")
        {
            File.Delete(path);
        }
        else
        {
            await File.WriteAllTextAsync(path, "rules: [] # planted\n", Token);
        }

        _ = RepositoryPinRefusal.AssertChangedIn(pin.Check(NothingLoaded, Token), path, "the workspace");
    }

    // Control: the workspace untouched (verdicts.yaml absent throughout) passes the batch.
    [Fact]
    public async Task Holding_AnUnchangedWorkspace_PassesTheBatchAsync()
    {
        SkipOffLinux();
        RepositoryPin pin = await PinnedWithoutAsync("verdicts.yaml");

        LoadBatchOutcome checkedBatch = pin.Check(NothingLoaded, Token);

        Assert.Null(checkedBatch.Failure);
        Assert.Empty(checkedBatch.Loaded);
    }

    // A change in the repository and one in the workspace: the repository's is named, as the check orders them.
    [Fact]
    public async Task Holding_ARepositoryChangeIsNamedBeforeAWorkspaceChangeAsync()
    {
        SkipOffLinux();
        RepositoryPin pin = await PinnedWithoutAsync(absent: null);
        await File.WriteAllTextAsync(InWorkspace("architecture.yaml"), "rules: [] # planted\n", Token);
        await File.WriteAllTextAsync(_temp.Combine("repo", "src", "a.cs"), "class B { }\n", Token);

        _ = RepositoryPinRefusal.AssertChangedIn(pin.Check(NothingLoaded, Token), "src/a.cs", "the repository");
    }

    // Holding nothing (repository mode) is the pin itself.
    [Fact]
    public async Task Holding_NoWorkspaceFiles_IsThePinItselfAsync()
    {
        SkipOffLinux();
        _ = _temp.WriteFile("repo/a.txt", "a\n");
        RepositoryPin pin = await RepositoryPin.TakeAsync(Repository, Token);

        Assert.Same(pin, pin.Holding([], Token));
    }
}
