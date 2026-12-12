using System.Reflection;
using Microsoft.CodeAnalysis;
using Sy11a.Arch.GeneratorReplay;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The analyzer assembly loader of the generator replay's file reference
// (#1369 S2b): it answers the one path of the gate's own replay assembly
// with that assembly, already loaded into this process as a dependency of
// the tool, and refuses every other path. So the rebuilt Solution's only
// analyzer reference can load no assembly but the gate's own.
internal sealed class ReplayAssemblyLoader : IAnalyzerAssemblyLoader
{
    public static string ReplayAssemblyPath { get; } = typeof(ReplayGenerator).Assembly.Location;

    public void AddDependencyLocation(string fullPath)
    {
        if (IsReplayAssembly(fullPath))
        {
            return;
        }

        throw new InvalidOperationException($"the generator replay loads no assembly but its own; asked for {fullPath} (#1369)");
    }

    public Assembly LoadFromPath(string fullPath)
    {
        return IsReplayAssembly(fullPath)
            ? typeof(ReplayGenerator).Assembly
            : throw new InvalidOperationException($"the generator replay loads no assembly but its own; asked for {fullPath} (#1369)");
    }

    public static bool IsReplayAssembly(string fullPath)
        => !string.IsNullOrEmpty(ReplayAssemblyPath) && PathHelper.PathsEqual(Path.GetFullPath(fullPath), ReplayAssemblyPath);
}
