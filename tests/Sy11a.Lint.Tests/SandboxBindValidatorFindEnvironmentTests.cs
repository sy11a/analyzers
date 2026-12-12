using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The environment of the sandbox bind validator's trusted find (#1220 item 1). The row sets process variables, so it is not
/// a small test; the names it sets are read by no loader or runtime, so no other test can see a difference.
/// </summary>
public sealed class SandboxBindValidatorFindEnvironmentTests
{
    // #1220 item 1: the trusted find is a dynamically linked program, so the loader and profiler class of the gate's own
    // environment must not reach it. The probe names are in the stripped families but are read by no loader, so setting
    // them for the length of the row touches no other test.
    [Fact]
    public void TheFindChild_DoesNotInheritTheInterpreterClass()
    {
        string[] stripped = ["LD_SY11A_N2_PROBE", "CORECLR_PROFILER_PATH_SY11A_N2_PROBE"];
        const string Kept = "SY11A_N2_KEEP_PROBE";
        try
        {
            foreach (string name in stripped)
            {
                Environment.SetEnvironmentVariable(variable: name, value: "/elsewhere/probe.so");
            }

            Environment.SetEnvironmentVariable(variable: Kept, value: "kept");

            ProcessStartInfo startInfo = TrustedFind.FindStartInfo(["/tmp", "-maxdepth", "0"]);

            foreach (string name in stripped)
            {
                Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the find child");
            }

            Assert.Equal("kept", startInfo.Environment[Kept]);
            Assert.Equal("/usr/bin/find", startInfo.FileName);
            Assert.Equal(["/tmp", "-maxdepth", "0"], startInfo.ArgumentList);
        }
        finally
        {
            foreach (string name in stripped)
            {
                Environment.SetEnvironmentVariable(variable: name, value: null);
            }

            Environment.SetEnvironmentVariable(variable: Kept, value: null);
        }
    }
}
