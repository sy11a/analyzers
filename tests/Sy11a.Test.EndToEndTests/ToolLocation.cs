using System.Reflection;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// The sy11a-test tool's own output folder, handed over by the csproj as assembly metadata.
/// </summary>
internal static class ToolLocation
{
    private const string MetadataKey = "Sy11aTestToolDirectory";

    public static string Directory { get; } = Resolve();

    private static string Resolve()
    {
        string? directory = typeof(ToolLocation).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == MetadataKey)?.Value;
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException($"The test assembly has no '{MetadataKey}' metadata; the csproj target _Sy11aTestToolLocation did not run.");
        }

        if (!File.Exists(Path.Combine(directory, "Sy11a.Test.dll")))
        {
            throw new InvalidOperationException($"Sy11a.Test.dll is not in the tool directory '{directory}'; build Sy11a.Test first.");
        }

        return directory;
    }
}
