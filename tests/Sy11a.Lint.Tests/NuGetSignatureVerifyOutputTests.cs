using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The verify's output is read while the verify runs (#1222): a fake <c>dotnet nuget verify</c> that writes more than a pipe
/// buffer (64 KiB on Linux) before it exits is answered by its exit and its words, never by the 30 s timeout verdict a read
/// after the wait gave (the child blocked on its write and never exited). One row per pipe, since each would block alone.
/// The fake dotnet is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class NuGetSignatureVerifyOutputTests : IDisposable
{
    // Four times the Linux pipe buffer: the child cannot finish its write unless the gate reads while it runs.
    private const int OutputBytes = 256 * 1024;

    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(20);

    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-verify-out-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task MoreThanAPipeBufferOnStdout_IsReadAndTheVerdictIsTheVerifysOwnAsync()
    {
        NuGetSignatureVerify.VerifyOutcome outcome = await NuGetSignatureVerify.RunAsync(
                _directory,
                FakeDotnets.Install(_directory, $"head -c {OutputBytes} /dev/zero | tr '\\0' 'a'\necho\necho 'Package signature validation failed.'\nexit 1"),
                Path.Combine(_directory, "package.nupkg"),
                Path.Combine(_directory, "nuget.config"),
                TestContext.Current.CancellationToken)
            .WaitAsync(_bound, TimeProvider.System, TestContext.Current.CancellationToken);

        Assert.False(outcome.TimedOut, "the verify's output was read only after the wait, so the child never exited");
        Assert.False(outcome.GateFailure, outcome.Detail);
        Assert.Equal("Package signature validation failed.", outcome.Detail);
    }

    [Fact]
    public async Task MoreThanAPipeBufferOnStderr_IsReadAndTheExitIsTheGatesFailureAsync()
    {
        NuGetSignatureVerify.VerifyOutcome outcome = await NuGetSignatureVerify.RunAsync(
                _directory,
                FakeDotnets.Install(_directory, $"head -c {OutputBytes} /dev/zero | tr '\\0' 'b' >&2\nexit 4"),
                Path.Combine(_directory, "package.nupkg"),
                Path.Combine(_directory, "nuget.config"),
                TestContext.Current.CancellationToken)
            .WaitAsync(_bound, TimeProvider.System, TestContext.Current.CancellationToken);

        Assert.False(outcome.TimedOut, "the verify's stderr was read only after the wait, so the child never exited");
        Assert.True(outcome.GateFailure);
        Assert.StartsWith("dotnet nuget verify exited 4: bbbb", outcome.Detail, StringComparison.Ordinal);
    }
}
