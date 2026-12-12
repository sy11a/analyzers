using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Sy11a.Arch.Cli.Load.Child;

// The WorkspaceFailed diagnostics of one MSBuildWorkspace in the load child
// (#1369 S2b): recorded as they arrive (the workspace raises them from its
// own threads, so under a lock), then, once the solution is open, each named
// by its project (#1355), plus the #1317 refusal of every non-C# project
// (MSBuildWorkspace 5.12 opens a .vbproj with no Failure diagnostic; Roslyn
// 5.0 refused it, and that wording is kept).
internal sealed class ChildWorkspaceDiagnostics
{
    private readonly Lock _lock = new();
    private readonly List<(LoadDiagnosticKind Kind, string Message, ProjectId? ProjectId)> _recorded = [];

    private ChildWorkspaceDiagnostics()
    {
    }

    public static ChildWorkspaceDiagnostics Attach(MSBuildWorkspace workspace)
    {
        ChildWorkspaceDiagnostics diagnostics = new();
        _ = workspace.RegisterWorkspaceFailedHandler(e => diagnostics.Record(e.Diagnostic));
        return diagnostics;
    }

    public List<LoadDiagnostic> Snapshot(Solution solution)
    {
        List<LoadDiagnostic> snapshot;
        lock (_lock)
        {
            snapshot = [.. SolutionLoader.WithProjectNames(_recorded, solution)];
        }

        snapshot.AddRange(SolutionLoader.UnsupportedLanguageFailures(solution.Projects.Select(static p => (p.Language, p.FilePath, p.Name))));
        return snapshot;
    }

    private void Record(WorkspaceDiagnostic diagnostic)
    {
        LoadDiagnosticKind kind = diagnostic.Kind is WorkspaceDiagnosticKind.Failure ? LoadDiagnosticKind.Failure : LoadDiagnosticKind.Warning;
        lock (_lock)
        {
            _recorded.Add((kind, diagnostic.Message, (diagnostic as ProjectDiagnostic)?.ProjectId));
        }
    }
}
