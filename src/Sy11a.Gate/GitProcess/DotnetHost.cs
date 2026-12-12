using System.Runtime.InteropServices;

namespace Sy11a.Gate.GitProcess;

// Resolves the dotnet binary that runs this tool: the dotnet root is three
// directories above the runtime directory (.../shared/Microsoft.NETCore.App/<ver>/),
// and the binary is dotnet (dotnet.exe on Windows). Build and test runs stay on the
// SDK the repository pins instead of whatever happens to be first on PATH — the
// same host that runs the gate, still honouring global.json (#951: a `dotnet`
// started by name would be one a checkout's PATH entry chose). One copy for the
// tools (Sy11a.Test, Sy11a.Arch, Sy11a.Catalog), which all reference this gate.
public static class DotnetHost
{
    public static string Resolve()
    {
        string runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        string? directory = TrimSeparators(runtimeDirectory);
        directory = Parent(directory);
        directory = Parent(directory);
        directory = Parent(directory);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException($"could not resolve the dotnet root from the runtime directory '{runtimeDirectory}'");
        }

        return Path.Combine(directory, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    }

    private static string TrimSeparators(string path) => path.TrimEnd('/', '\\');

    private static string? Parent(string? path) => path is null ? null : Path.GetDirectoryName(path);
}
