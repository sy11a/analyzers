namespace Sy11a.Gate.Tests;

/// <summary>
/// The expectations every bwrap argument list of the gate's sandboxes shares (decision 0009), pinned once: linked into
/// Sy11a.Gate.ProcessTests (the tool plans) and Sy11a.Lint.Tests (the lint's plans), so the rows of all three projects judge the
/// lists the same way.
/// </summary>
internal static class SandboxArgumentExpectations
{
    // #1474: a fresh tmpfs over /dev/shm and a fresh mqueue over /dev/mqueue, each only where the host has the folder (the
    // builder's own condition). They follow the --dev-bind / / seed and the folders above $HOME (HomeAncestorBinds), and come
    // before --proc.
    public static string[] DeviceIpc() => [.. WhereTheHostHas("--tmpfs", "/dev/shm"), .. WhereTheHostHas("--mqueue", "/dev/mqueue")];

    // #1473: the list sets DOTNET_EnableDiagnostics=0 exactly once, as the flag right after TMPDIR=/tmp, before --chdir - no .NET
    // process in the sandbox opens its diagnostics socket or its debugger FIFOs.
    public static void AssertDiagnosticsOff(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        List<string> list = [.. arguments];
        int temp = list.IndexOf("TMPDIR");
        Assert.True(temp > 0, "the list sets no TMPDIR: " + string.Join(' ', list));
        Assert.Equal(["TMPDIR", "/tmp", "--setenv", "DOTNET_EnableDiagnostics", "0"], list.GetRange(temp, 5));
        _ = Assert.Single(list, argument => argument is "DOTNET_EnableDiagnostics");
        Assert.True(temp < list.IndexOf("--chdir"), "the environment block comes after --chdir.");
    }

    private static string[] WhereTheHostHas(string flag, string folder) => Directory.Exists(folder) ? [flag, folder] : [];
}
