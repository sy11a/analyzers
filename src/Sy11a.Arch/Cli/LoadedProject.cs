using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// One loaded project as MSBuildWorkspace sees it: the assembly name and file path
// come from the project, the Compilation is the result of GetCompilationAsync
// (the workspace compiles lazily on demand), and IsTestProject is the same
// compiler-visible check DependencyAnalyzer runs (build_property.IsTestProject
// or build_property.IsTestingPlatformApplication == true on the project's
// analyzer config global options).
internal sealed record LoadedProject(
    string Name,
    string FilePath,
    string AssemblyName,
    bool IsTestProject,
    ProjectId ProjectId,
    Compilation Compilation);
