namespace Sy11a.Gate.MsbuildEvidence.Tests;

// The trusted dotnet of these tests: the `dotnet` the test process was started with
// (the host path the runtime reports), with symlinks resolved so its parent directory is
// the real install root that holds sdk/. TrustRoots.ResolveTrustedDotnetPath lives in
// Sy11a.Lint and is internal; it does the same thing (Path.Combine(root, "dotnet"), the
// file must exist), so the test builds the path the same way.
internal static class TrustedDotnet
{
    public static string Resolve()
    {
        string root = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
        // <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>
        string installRoot = Path.GetFullPath(Path.Combine(root, "..", "..", ".."));
        string dotnet = Path.Combine(installRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (!File.Exists(dotnet))
        {
            throw new InvalidOperationException($"the test host's dotnet is missing at {dotnet}");
        }

        FileSystemInfo? target = new FileInfo(dotnet).ResolveLinkTarget(returnFinalTarget: true);
        return target is null ? dotnet : target.FullName;
    }
}
