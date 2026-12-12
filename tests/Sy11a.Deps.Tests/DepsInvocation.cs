using Sy11a.Deps.Cli;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// What one in-process run reads: the working directory, the clock, the mirror's directory and HTTP handler of the test, the
/// platform <c>host</c> reads, and the command line. A harness builds it (seeding what the run must find) and the test runs it
/// with <see cref="InProcessDeps.RunAsync(DepsInvocation, CancellationToken)"/>.
/// </summary>
internal sealed record DepsInvocation(string WorkingDirectory, TimeProvider Time, MirrorOptions Mirror, HostOptions Host, string[] Arguments);
