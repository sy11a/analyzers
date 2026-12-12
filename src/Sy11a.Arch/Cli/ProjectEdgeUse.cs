using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// An edge with the assembly name of the project that owns it (the From
// side's project) and the decision of THIS use: `IsDebtOnly` is true when
// `RuleEngine.Decide(..., reportDebtOnly: true)` returned a debt-only
// decision. Used by SYA1003 to decide whether a strongly connected
// component's internal edges span more than one project and, in profile
// mode (case 0006 R-052), whether an edge is fully covered by debt.
internal sealed record ProjectEdgeUse(EdgeUse Edge, string ProjectAssembly, bool IsDebtOnly);