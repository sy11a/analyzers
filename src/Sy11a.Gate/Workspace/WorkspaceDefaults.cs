using System.Collections.Frozen;

namespace Sy11a.Gate.Workspace;

// Workspace constants shared between sy11a-lint and (later) sy11a-arch. R-002
// build.properties allow-list (#293, slice 1b): the only MSBuild property
// names gate.json may set on the build command line. Compared
// case-insensitively (OrdinalIgnoreCase) in WorkspaceSettings so a name
// written as "configuration" or "CONFIGURATION" is treated the same. Even an
// allow-listed name is dangerous: MSBuild keeps the last value given for a
// global property and global properties beat the project files, so a caller
// places every gate.json -p: switch BEFORE its own -p: switches and the
// tool's values always win. That is why the list excludes names like
// NoWarn, RunAnalyzers, ImportDirectoryBuildProps,
// CustomAfterDirectoryBuildTargets, and the tool's own properties (for
// example Sy11aLintRunDir); a gate.json that did not exclude them could
// silence findings, disable analyzers, or strip the inject. The list also stays
// narrow on purpose: package properties, build metadata, .NET SDK switches,
// and the analyzer-tier / sign knobs do not vary per workspace.
// TargetFramework and RuntimeIdentifier are deliberately omitted: as a global
// property each one narrows a multi-targeted build, so code under #if for the
// other TFMs or runtimes goes unanalysed.
public static class WorkspaceDefaults
{
    public static FrozenSet<string> AllowedBuildProperties { get; } = new[]
    {
        "Configuration",
        "Platform",
        "ContinuousIntegrationBuild",
        "Deterministic",
        "Version",
        "VersionPrefix",
        "VersionSuffix",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // The build property escape (BuildPropertyValue.Escape, #1369 S4-1a).
    public static string EscapeBuildPropertyValue(string value) => BuildPropertyValue.Escape(value);
}