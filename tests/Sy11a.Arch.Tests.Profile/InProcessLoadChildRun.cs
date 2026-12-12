using System.Globalization;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// One in-process run of the load child (<see cref="InProcessMsBuild.FirstRunAsync"/>): the fixture's repository and solution,
/// the parent's invocation and request for it, the run directory holding the request and the result, the restore before it and
/// the child's exit code.
/// </summary>
internal sealed record InProcessLoadChildRun(
    string Repository,
    string Solution,
    LoadChildInvocation Invocation,
    LoadRequest Request,
    string RunDirectory,
    CommandRun Restore,
    int ExitCode)
{
    public string Describe() => $"load child exit {ExitCode.ToString(CultureInfo.InvariantCulture)}; restore: {Restore.Describe()}";
}
