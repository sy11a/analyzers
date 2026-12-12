using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1441 and #1425 in a real bwrap: under the tool restore's plan, code that rewrites the repository's
/// <c>.git/refs/remotes/origin/master</c> (shrinking the <c>--affected</c> change set) or a verified file in the host packages
/// root (<see cref="ToolPackages.HostRoot"/>, NuGet's fallback folder since #1369 S3) outside <c>$HOME</c> fails read-only, and both stay as they were; the repository itself stays
/// writable. One run proves both. #1447: neither tool sandbox can rewrite or add to the profile workspace.
/// Skips on a host without a trusted, working bwrap, as the neighbouring real-bwrap rows do.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolClosedStateBwrapTests : IDisposable
{
    private const string Ref = "0123456789abcdef0123456789abcdef01234567\n";

    private const string Verified = "verified analyzer";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-closed-bwrap-");

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task InARealBwrap_TheRestoreCannotRewriteGitRefsOrTheHostPackagesRootAsync()
    {
        string repository = _fixture.Repository;
        (string bubblewrap, RestoreNetworkPrograms network) = await _fixture.BubblewrapOrSkipAsync(Token);
        string refs = _fixture.Folder(Path.Combine("repo", ".git", "refs", "remotes", "origin"));
        string reference = Path.Combine(refs, "master");
        await File.WriteAllTextAsync(reference, Ref, Token);
        string hostRoot = _fixture.Folder("host-packages");
        string analyzer = Path.Combine(hostRoot, "analyzer.dll");
        await File.WriteAllTextAsync(analyzer, Verified, Token);
        BuildSandbox sandbox = _fixture.Plan(ToolPlanFixture.Restore, packages: _fixture.Packages with { HostRoot = hostRoot }, bubblewrap: bubblewrap, network: network);

        await ToolPlanFixture.AssertWritesRefusedAsync(sandbox, repository, [reference, analyzer, Path.Combine(hostRoot, "planted.dll")], Token);
    }

    // #1447: code in either tool sandbox that rewrites the profile workspace's manifest, or plants a file there, fails
    // read-only, and the manifest stays as it was; the repository stays writable. The workspace lies under $HOME, the placement
    // a test can make that the plan accepts (outside $HOME it needs parents only root may write); the read-only $HOME bind closes
    // it there, so the row proves the run cannot rewrite its workspace, not the workspace's own bind (the plan rows prove that).
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public async Task InARealBwrap_TheToolSandboxCannotRewriteTheProfileWorkspaceAsync(string plan)
    {
        string repository = _fixture.Repository;
        (string bubblewrap, RestoreNetworkPrograms network) = await _fixture.BubblewrapOrSkipAsync(Token);
        string workspace = _fixture.Folder(Path.Combine("home", "workspace"));
        string manifest = Path.Combine(workspace, "architecture.yaml");
        await File.WriteAllTextAsync(manifest, Verified, Token);
        BuildSandbox sandbox = _fixture.Plan(plan, bubblewrap: bubblewrap, workspace: workspace, network: network);

        await ToolPlanFixture.AssertWritesRefusedAsync(sandbox, repository, [manifest, Path.Combine(workspace, "verdicts.yaml")], Token);
    }
}
