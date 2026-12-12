using Sy11a.Deps.Cli;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// Runs the command tree in this process (see <see cref="InProcessRun"/>), so that coverage sees the code. Callers belong to
/// <see cref="InProcessGroup"/>.
/// </summary>
internal static class InProcessDeps
{
    public static async Task<DepsRun> RunAsync(
        string workingDirectory,
        TimeProvider time,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        using InProcessRun run = new(workingDirectory);
        int exitCode = await DepsCommandLine.RunAsync(arguments, run.Configuration, time, cancellationToken);
        return run.Result(exitCode);
    }

    /// <summary>
    /// The same run with the mirror's directory and HTTP handler of the test, so that nothing reaches the network or the
    /// user's cache, and the platform <c>host</c> reads given by the test: the run never reads the dotnet of the machine
    /// (<see cref="PlatformFixtures.AtLatestSeam"/> is a platform at the fixture mirror's latest patch).
    /// </summary>
    internal static async Task<DepsRun> RunAsync(
        string workingDirectory,
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        using InProcessRun run = new(workingDirectory);
        int exitCode = await DepsCommandLine.RunAsync(arguments, run.Configuration, time, mirror, host, cancellationToken);
        return run.Result(exitCode);
    }

    /// <summary>
    /// The same run, its inputs in one <see cref="DepsInvocation"/>: the form the harnesses build (a seeded mirror, a clock, a
    /// platform) and the test runs.
    /// </summary>
    internal static async Task<DepsRun> RunAsync(DepsInvocation invocation, CancellationToken cancellationToken)
    {
        using InProcessRun run = new(invocation.WorkingDirectory);
        int exitCode = await DepsCommandLine.RunAsync(
            invocation.Arguments,
            run.Configuration,
            invocation.Time,
            invocation.Mirror,
            invocation.Host,
            cancellationToken);
        return run.Result(exitCode);
    }
}
