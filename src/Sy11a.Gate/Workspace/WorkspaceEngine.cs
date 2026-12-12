using System.Reflection;

namespace Sy11a.Gate.Workspace;

// The running engine's version, what gate.json's engine.version must equal
// (#293, R-002). The informational version, with any '+metadata' suffix cut
// off, falling back to the assembly version, then to "0.0.0". Lives here
// (and takes any assembly the caller passes) so lint and arch each pin the
// version of their own process, not the gate library's. Shared so both tools
// compute the same value for the same assembly.
public static class WorkspaceEngine
{
    public static string VersionOf(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string version = string.IsNullOrEmpty(informational)
            ? assembly.GetName().Version?.ToString() ?? "0.0.0"
            : informational;
        int metadataAt = version.IndexOf('+', StringComparison.Ordinal);
        return metadataAt < 0 ? version : version[..metadataAt];
    }
}