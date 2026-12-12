using System.Runtime.InteropServices;

namespace Sy11a.Deps.Inputs;

// Where the dotnet that runs this tool lives (case 0011 R-060): the root
// three directories above this tool's own runtime directory
// (.../shared/Microsoft.NETCore.App/<ver>/). The platform the gate
// reports on is the one that runs it, so the root is read from the
// runtime itself and never searched for: a planted `dotnet` first on
// PATH, or one committed under the directory the gate runs in, must not
// answer for the host. The shape is checked, not assumed: a
// self-contained or NativeAOT build (R-070, M5) runs from the app's own
// directory, so "three levels up" is an arbitrary directory — such a
// build refuses instead of running a `dotnet` it cannot vouch for.
internal static class DotnetRoot
{
    // The two directory names a framework install sits under, ordinal
    // exactly as dotnet writes them.
    private const string FrameworkName = "Microsoft.NETCore.App";
    private const string SharedName = "shared";

    public static string Resolve() => ResolveFrom(RuntimeEnvironment.GetRuntimeDirectory());

    // The resolution over a given runtime directory — the seam the
    // tests drive with a self-contained-style layout, so `Resolve`
    // stays a one-line read of the real runtime.
    internal static string ResolveFrom(string runtimeDirectory)
    {
        string? directory = TrimSeparators(runtimeDirectory);
        string? frameworkDirectory = Parent(directory);
        string? sharedDirectory = Parent(frameworkDirectory);
        directory = Parent(sharedDirectory);
        if (string.IsNullOrEmpty(directory))
        {
            throw new PlatformUnreadableException(
                $"could not resolve the dotnet root from the runtime directory '{runtimeDirectory}'");
        }

        RequireName(frameworkDirectory, FrameworkName, runtimeDirectory);
        RequireName(sharedDirectory, SharedName, runtimeDirectory);
        RequireExecutable(directory);
        return directory;
    }

    // The executable of a root: `dotnet.exe` on Windows, `dotnet`
    // everywhere else, by full path — the platform's own search is never
    // asked (see `Resolve`).
    public static string Executable(string root)
        => Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

    // One level of the shape `Resolve` walks through: a parent not named
    // as dotnet names it means the runtime directory is not a framework
    // install's — a self-contained or NativeAOT build runs from the
    // app's own directory — and its neighbours must not be taken for a
    // root. The reason leads and the directory is quoted once, so the
    // report's cap on the message cannot cut the reason away. The guard
    // is inverted, so the throw ends the method (RCS1208).
    private static void RequireName(string? directory, string name, string runtimeDirectory)
    {
        if (string.Equals(Path.GetFileName(directory), name, StringComparison.Ordinal))
        {
            return;
        }

        throw new PlatformUnreadableException(
            $"the runtime directory does not sit under a directory named '{name}': '{runtimeDirectory}'");
    }

    // The root the shape gave must hold the executable itself: one
    // without it is not a dotnet root, and nothing may be run from it.
    // The reason leads and the root is quoted once — not the runtime
    // directory beside it, nearly the same path again — so the report's
    // cap on the message cannot cut the reason away. The guard is
    // inverted, so the throw ends the method (RCS1208).
    private static void RequireExecutable(string root)
    {
        if (File.Exists(Executable(root)))
        {
            return;
        }

        throw new PlatformUnreadableException(
            $"holds no dotnet executable: '{root}'");
    }

    private static string TrimSeparators(string path) => path.TrimEnd('/', '\\');

    private static string? Parent(string? path) => path is null ? null : Path.GetDirectoryName(path);
}
