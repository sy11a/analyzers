using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// The full policy resolution: the list of resolved packages plus any tool
// problems the inject ran into. BuildRequest (CheckPipeline.BuildAndReportAsync)
// carries this from ProfileCheck through to T3 (the inject targets).
internal sealed record PolicyResolution(
    IReadOnlyList<ResolvedPackage> Packages,
    IReadOnlyList<ToolProblem> Problems);