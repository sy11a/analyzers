using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// #1369: proves, in the load child (ChildMSBuild) before the workspace starts
// its BuildHost, that the bare
// name Roslyn starts it by resolves to the trusted dotnet (DotnetHost.Resolve,
// the host this tool runs on). The resolution order is .NET's
// (ProcessUtils.ResolvePath, System.Diagnostics.Process 11.0.0): the
// directory of this process's executable, then the current directory, then
// PATH - and PATH is the allowlisted one of the child's environment
// (BuildProcess: GateEnvironment, the trusted dotnet's directory first). So the first two decide:
// a `dotnet` in either that is not the trusted one (a repository's own
// `./dotnet` in the current directory, a planted one beside an apphost) is
// refused, SY-SANDBOX, fail closed. Any file of the name counts, executable
// or not, a strict superset of .NET's X_OK test. `mono` - the name Roslyn
// starts a non-SDK project's host by on Unix when Mono's MSBuild is
// installed - has no trusted copy, so any `mono` in the two directories is
// refused the same way.
//
// The second start Roslyn may make (the SDK a global.json needs lives in
// another dotnet root: it starts `<sdk>/../../dotnet` by full path) is pinned
// by SdkRefusal: the SDK MSBuildLocator chose must lie under the trusted
// dotnet's own `sdk` directory, so that second dotnet is the trusted one
// too. #1383: the child asks for every directory of the load - each target's
// and each listed project's (Roslyn 5.12 picks the BuildHost's MSBuild with
// FindBestMSBuildAsync(projectPath) of the first project it loads) - and
// refuses two directories on different SDKs (ChildMSBuild).
internal static class BuildHostDotnetPin
{
    // Null when the name resolves to the trusted dotnet; else the refusal.
    internal static string? Refusal(string trustedDotnet, string? processPath, string currentDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedDotnet);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentDirectory);
        string? processDirectory = string.IsNullOrEmpty(processPath) ? null : Path.GetDirectoryName(processPath);
        if (processDirectory is not null && DirectoryAnswer(processDirectory, trustedDotnet) is { } answer)
        {
            return answer.Refusal;
        }

        return DirectoryAnswer(currentDirectory, trustedDotnet)?.Refusal;
    }

    // One directory of the resolution order: null when it holds neither
    // name (the search goes on), else its answer - the trusted dotnet ends
    // the search with no refusal, anything else ends it refused.
    private static DirectoryResult? DirectoryAnswer(string directory, string trustedDotnet)
    {
        string mono = Path.Combine(directory, "mono");
        if (File.Exists(mono))
        {
            return new DirectoryResult(Message(mono, "mono", trustedDotnet));
        }

        string dotnetName = Path.GetFileName(trustedDotnet);
        string candidate = Path.Combine(directory, dotnetName);
        if (!File.Exists(candidate))
        {
            return null;
        }

        return new DirectoryResult(SameFile(candidate, trustedDotnet) ? null : Message(candidate, dotnetName, trustedDotnet));
    }

    // Null when the SDK directory MSBuildLocator chose lies under the
    // trusted dotnet's `sdk` directory (both through every link); else the
    // refusal.
    internal static string? SdkRefusal(string msbuildPath, string trustedDotnet)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(msbuildPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedDotnet);
        string? trustedRoot = Path.GetDirectoryName(PathHelper.ResolveFinal(trustedDotnet));
        string? realSdk = PathHelper.ResolveFinal(msbuildPath);
        if (trustedRoot is not null && realSdk is not null
            && PathHelper.IsUnder(realSdk, Path.Combine(trustedRoot, "sdk")))
        {
            return null;
        }

        return $"the SDK MSBuildLocator chose ({msbuildPath}) is not under the trusted dotnet's sdk directory ({Path.Combine(trustedRoot ?? trustedDotnet, "sdk")}); the workspace build host would start another dotnet (a global.json `paths` entry or a DOTNET_* variable points elsewhere) (#1369)";
    }

    private static bool SameFile(string candidate, string trustedDotnet)
    {
        string? real = PathHelper.ResolveFinal(candidate);
        string? trusted = PathHelper.ResolveFinal(trustedDotnet);
        return real is not null && trusted is not null && PathHelper.PathsEqual(real, trusted);
    }

    private static string Message(string candidate, string name, string trustedDotnet) =>
        $"the workspace build host is started by the bare name `{name}`, which would resolve to {candidate} before the trusted dotnet {trustedDotnet}; remove it or run the tool from another directory (#1369)";

    // A directory that ended the search: Refusal null means the trusted
    // dotnet answered.
    private sealed record DirectoryResult(string? Refusal);
}
