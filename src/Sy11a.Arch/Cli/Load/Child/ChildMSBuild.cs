using Microsoft.Build.Locator;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli.Load.Child;

// The load child's MSBuild (#1369 S2b, #1383; plan section 1.1 step 2):
// registered ONCE per child, before any Microsoft.Build type is touched, on
// the SDK every directory of the load resolves to.
//
// MSBuildLocator loads MSBuild from the SDK the consumer's global.json pins,
// not from the SDK this tool was built against: it resolves the SDK from a
// directory the way a `dotnet` started there honours global.json's
// rollForward. Roslyn's BuildHostProcessManager starts each BuildHost with
// the MSBuild it finds for the first project it loads (and for the next one
// after a disconnect), so a project subfolder's own global.json would give
// the design-time build another MSBuild than the evaluation after it. The
// child therefore asks for EVERY directory of the load - each target's own
// and each project's the solution file lists (SolutionProjectFiles, the
// pure parser; no MSBuild runs) - and refuses, SY-SANDBOX:
//   - a bare `dotnet` or `mono` the BuildHost would start that is not the
//     trusted dotnet (BuildHostDotnetPin.Refusal);
//   - an SDK not under the trusted dotnet's own `sdk` directory
//     (BuildHostDotnetPin.SdkRefusal: the BuildHost's second start runs
//     `<sdk>/../../dotnet`);
//   - two directories on different SDKs: one MSBuild for the whole load.
// Inside the sandbox this is a fidelity check, not the security boundary:
// the load runs under bwrap whichever SDK the BuildHost picks.
internal static class ChildMSBuild
{
    public static async Task<LoadOutcome.Failed?> RegisterAsync(IReadOnlyList<string> entryFiles, CancellationToken cancellationToken)
    {
        string dotnetPath = DotnetHost.Resolve();
        if (BuildHostDotnetPin.Refusal(dotnetPath, Environment.ProcessPath, Directory.GetCurrentDirectory()) is { } pinRefusal)
        {
            return new LoadOutcome.Failed(pinRefusal, LoadOutcome.SandboxRuleId);
        }

        List<string> directories;
        try
        {
            directories = await DirectoriesAsync(entryFiles, cancellationToken).ConfigureAwait(false);
        }
        catch (LoadResultRefusedException ex)
        {
            return new LoadOutcome.Failed(ex.Message, ex.RuleId);
        }

        return Register(directories, dotnetPath);
    }

    // Each target's directory first (in the order given), then the
    // directories of the projects its solution lists; each once, and only
    // the ones that exist (a project that is missing fails its load).
    private static async Task<List<string>> DirectoriesAsync(IReadOnlyList<string> entryFiles, CancellationToken cancellationToken)
    {
        List<string> directories = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string entryFile in entryFiles)
        {
            Add(Path.GetDirectoryName(entryFile));
            foreach (string projectFile in await SolutionProjectFiles.ListAsync(entryFile, cancellationToken).ConfigureAwait(false))
            {
                Add(Path.GetDirectoryName(projectFile));
            }
        }

        return directories;

        void Add(string? directory)
        {
            if (directory is not { Length: > 0 } || !Directory.Exists(directory) || !seen.Add(directory))
            {
                return;
            }

            directories.Add(directory);
        }
    }

    private static LoadOutcome.Failed? Register(List<string> directories, string dotnetPath)
    {
        VisualStudioInstance? registered = null;
        foreach (string directory in directories)
        {
            VisualStudioInstanceQueryOptions options = new()
            {
                DiscoveryTypes = DiscoveryType.DotNetSdk,
                WorkingDirectory = directory,
            };

            VisualStudioInstance? instance = MSBuildLocator.QueryVisualStudioInstances(options).FirstOrDefault();
            if (instance is null)
            {
                return new LoadOutcome.Failed($"no .NET SDK found for {directory}; install one matching the global.json pin or run `dotnet --info` in the target directory");
            }

            if (BuildHostDotnetPin.SdkRefusal(instance.MSBuildPath, dotnetPath) is { } sdkRefusal)
            {
                return new LoadOutcome.Failed(sdkRefusal, LoadOutcome.SandboxRuleId);
            }

            registered ??= instance;
            if (Mismatch(directory, instance.MSBuildPath, registered.MSBuildPath) is { } mismatch)
            {
                return mismatch;
            }
        }

        if (registered is null)
        {
            return new LoadOutcome.Failed("the load names no directory that exists (#1369)");
        }

        MSBuildLocator.RegisterInstance(registered);
        return null;
    }

    // Null when the SDK chosen for this directory is the one the load
    // registers on (both through every link); else the refusal.
    private static LoadOutcome.Failed? Mismatch(string directory, string chosen, string registered)
    {
        string? realChosen = PathHelper.ResolveFinal(Path.TrimEndingDirectorySeparator(chosen));
        string? realRegistered = PathHelper.ResolveFinal(Path.TrimEndingDirectorySeparator(registered));
        if (realChosen is not null && realRegistered is not null && PathHelper.PathsEqual(realChosen, realRegistered))
        {
            return null;
        }

        return new LoadOutcome.Failed(
            $"the SDK MSBuildLocator chose for {directory} ({chosen}) is not the one MSBuild is registered on in this process ({registered}); the workspace build host would run another MSBuild than the rest of the load - load targets and projects that pin the same SDK in one run (#1369, #1383)",
            LoadOutcome.SandboxRuleId);
    }
}
