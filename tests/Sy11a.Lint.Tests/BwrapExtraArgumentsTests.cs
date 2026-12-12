using System.Reflection;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #995 item 6, the pipeline's side of the bwrap-extra-arguments seam (<c>BuildSandboxArguments.ExtraArguments</c>, internal
/// to the gate and reached here by reflection, the way no production path can reach it): the REAL bwrap is handed an argument
/// it rejects — a bind whose source does not exist — appended after the plan's own, and the whole pipeline answers it as the
/// sandbox problem it is: exit 2, exactly one SY-SANDBOX problem, and no retry line on stderr. "Exactly one invocation" is
/// not asserted: it is not observable without a fake bwrap, and a fake cannot be root-owned (#961). A control on the same
/// repository without the seam shows the sandbox decision is a working bwrap, so the failure below is the appended argument's.
/// The seam is static and the stderr is process wide, so the class shares the serial collection of the other process-wide
/// rows, and the seam is put back to the empty list before a row returns.
/// </summary>
[Collection(BwrapRepositoryRootTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BwrapExtraArgumentsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-bwrap-extra-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => Path.Combine(_root, "checkout");

    public void Dispose()
    {
        SetExtraArguments([]);
        Directory.Delete(_root, recursive: true);
    }

    // The seam is internal to the gate; the gate grants no friendship to this project, so the row reaches it by reflection.
    private static void SetExtraArguments(IReadOnlyList<string> arguments)
    {
        typeof(BuildSandboxArguments)
            .GetProperty("ExtraArguments", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, arguments);
    }

    private BuildRequest Request()
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        _ = Directory.CreateDirectory(Path.Combine(Checkout, "packages"));
        string dotnet = RealPackages.RealDotnet();
        TrustRoots trust = new(Path.Combine(Checkout, "packages"), Path.GetDirectoryName(dotnet)!, sdkVersion: null, Checkout);
        return BuildRequestBuilder.Full(Checkout, dotnet, trust);
    }

    [Fact]
    public async Task AnArgumentTheRealBwrapRejects_IsOneSandboxProblemWithExitTwoAndNoRetryAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        BuildRequest request = Request();

        // The control: no extra argument, the same repository. The decision is a working bwrap, or the row skips — a host
        // whose bwrap is missing or blocked would answer a sandbox problem for a reason of its own.
        (BuildSandboxStage.SandboxDecision control, _) = await BuildSandboxStage.DecideSandboxAsync(
            request, Path.Combine(_root, "control"), supportedPlatform: true, Token);
        Assert.SkipUnless(control.Sandbox is not null, "bwrap is not usable on this host: " + control.Problem?.Message);
        Assert.Null(control.Problem);

        SetExtraArguments(["--bind", Path.Combine(_root, "no-such-source"), Path.Combine(_root, "no-such-destination")]);
        await using StringWriter error = new();
        TextWriter originalError = Console.Error;
        Console.SetError(error);
        CheckReport report;
        try
        {
            report = await CheckPipeline.BuildAndReportAsync(request, Token);
        }
        finally
        {
            SetExtraArguments([]);
            Console.SetError(originalError);
        }

        Assert.Equal(2, report.ExitCode);
        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(["SY-SANDBOX"], report.Problems.Select(problem => problem.Id).ToArray(), StringComparer.Ordinal);
        Assert.Empty(report.Findings);
        Assert.DoesNotContain("retrying", error.ToString(), StringComparison.Ordinal);
    }
}
