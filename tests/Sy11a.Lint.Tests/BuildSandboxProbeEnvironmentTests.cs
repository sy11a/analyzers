using System.Diagnostics;
using System.Reflection;
using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The start info of the bubblewrap probes runs without the interpreter class (#1042).
/// </summary>
[Collection(GateEnvironmentTests.SerialName)]
public sealed class BuildSandboxProbeEnvironmentTests
{
    private static readonly string[] _arguments = ["--version"];

    [Fact]
    public void TheProbeStartInfo_DoesNotCarryTheInterpreterClass()
    {
        using InterpreterClassProbe probe = new();
        MethodInfo create = typeof(BuildSandboxProbe).GetMethod("ProbeStartInfo", BindingFlags.NonPublic | BindingFlags.Static)!;

        ProcessStartInfo startInfo = Assert.IsType<ProcessStartInfo>(create.Invoke(null, ["/usr/bin/bwrap", _arguments]));

        Assert.Contains("PATH", startInfo.Environment.Keys, StringComparer.Ordinal);
        Assert.Empty(InterpreterClassProbe.Leaked(startInfo.Environment.Keys));
    }
}
