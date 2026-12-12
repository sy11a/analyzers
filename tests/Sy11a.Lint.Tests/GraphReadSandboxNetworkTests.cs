using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1438: the network of the lint's two sandboxes that run repository code before the build. The graph read (part a) has
/// no network at all: its plan names none, its bwrap list carries <c>--unshare-net</c>, and bwrap starts alone. The
/// restore (part b) runs in a network namespace of its own: its plan names the decision's setpriv, unshare and pasta and the
/// run directory's gate-written resolv.conf, its bwrap list carries no <c>--unshare-net</c>, and the sandbox starts under the
/// setpriv, unshare and pasta prefix. A host whose first pasta is not trusted is refused (SY-SANDBOX, fail closed). The rows point
/// HOME and PATH at fixture values, both process-wide, so the class runs in the serial collection of the graph-read rows.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class GraphReadSandboxNetworkTests : IDisposable
{
    private readonly GraphReadFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    // #1438 (a): the graph read runs repository targets, so its plan - the restore's otherwise - has no network of its own and
    // no network at all: a shared one reaches the host's abstract unix sockets (the X server, XTEST), a false-green route, and
    // since part b the read does not run under the restore's pasta chain either. The argument list the read's bwrap starts
    // with carries --unshare-net right after --unshare-ipc, and the read starts bwrap alone.
    [Fact]
    public async Task OnABwrapHost_TheGraphReadsPlanHasNoNetwork_AndItsArgumentListUnsharesItAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        BuildRequest request = _fixture.AppRequest(GraphReadFixture.Project);

        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);

        BuildSandbox plan = Assert.IsType<BuildSandbox>(read.Sandbox);
        Assert.Null(plan.OwnNetwork);
        List<string> arguments = [.. BuildSandboxArguments.Build(plan, _fixture.Repository, request.DotnetPath, ["msbuild"])];
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session"], arguments.GetRange(0, 4));
        Assert.Equal(1, arguments.Count(argument => string.Equals(argument, "--unshare-net", StringComparison.Ordinal)));
        Assert.DoesNotContain(BuildSandboxArguments.ResolvConfMount, arguments, StringComparer.Ordinal);
        // #1465: where the host links /etc/resolv.conf into /run the restore's bind lands on the chain's hop there
        // (systemd-resolved's stub-resolv.conf); neither the gate's file nor such a hop is bound for the read.
        Assert.DoesNotContain(arguments, argument => argument.EndsWith(RestoreNetwork.ResolvConfFileName, StringComparison.Ordinal));
        Assert.Equal(plan.BubblewrapPath, BuildSandboxArguments.Command(plan, arguments).Program);
    }

    // #1438, the contrast: the restore's plan for the same request has a network of its own (it fetches from NuGet) - the
    // decision's setpriv, unshare and pasta, and the run directory's resolv.conf. Its bwrap list carries no --unshare-net, and
    // the sandbox starts under the setpriv, unshare and pasta prefix with bwrap after it.
    [Fact]
    public async Task OnABwrapHost_TheRestoresPlanForTheSameRequestRunsInItsOwnNetworkAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (string runDirectory, BuildRequest request, BuildSandbox plan) = await _fixture.AppRestorePlanAsync();

        RestoreNetwork network = Assert.IsType<RestoreNetwork>(plan.OwnNetwork);
        Assert.Equal(Path.Combine(runDirectory, RestoreNetwork.ResolvConfFileName), network.ResolvConfPath);
        Assert.Equal(RestoreNetwork.ResolvConfContent, await File.ReadAllTextAsync(network.ResolvConfPath, Token));
        IReadOnlyList<string> bubblewrapArguments = BuildSandboxArguments.Build(plan, _fixture.Repository, request.DotnetPath, ["restore"]);
        Assert.DoesNotContain("--unshare-net", bubblewrapArguments, StringComparer.Ordinal);
        (string program, IReadOnlyList<string> arguments) = BuildSandboxArguments.Command(plan, bubblewrapArguments);
        IReadOnlyList<string> prefix = BuildSandboxArguments.RestoreNetworkPrefix(network);
        Assert.Equal(prefix[0], program);
        Assert.Equal(network.UnsharePath, prefix[4]);
        Assert.Equal([.. prefix.Skip(1), plan.BubblewrapPath, .. bubblewrapArguments], arguments, StringComparer.Ordinal);
    }

    // #1438 part b, fail closed: the host's bwrap and setpriv are trusted, but the first pasta on the PATH is a user-owned
    // plant. The decision refuses it (SY-SANDBOX, naming the plant's directory and pasta) and makes no plan - the restore never runs in the host's
    // network instead.
    [Fact]
    public async Task AUserOwnedPastaFirstOnThePath_IsRefusedAsASandboxProblemAsync()
    {
        await _fixture.RequireBwrapAsync();

        ToolProblem refusal = await _fixture.RefusedPlanAsync(_fixture.PathWithAPlanted("pasta"));

        // The ownership check refuses the first failing level of the candidate's chains - here the user-owned directory that
        // holds the plant (as for a planted bwrap) - and the refusal must say which program it refused: pasta.
        Assert.Contains(Path.Combine(_fixture.Root, "bin-planted"), refusal.Message, StringComparison.Ordinal);
        Assert.Contains("pasta", refusal.Message, StringComparison.Ordinal);
    }
}
