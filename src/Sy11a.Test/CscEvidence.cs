using Sy11a.Gate;

namespace Sy11a.Test;

// One project's Csc task from the build logger's BuildEvidence record (plan 0002
// M3, T25b, R-081 / R-082): the inputs the compiler actually got. Properties are
// the evaluated properties of the BuildEvidenceProject (BuildEvidenceProject's
// Properties dict), not the run-time values the Csc task saw; TargetFramework is
// the per-TFM build's TargetFramework (empty for the cross-targeting outer build,
// where no Csc ran); Csc is the recorded Csc task itself. The first Csc task
// (OrdinalIgnoreCase) per BuildEvidenceProject is the one CscEvidenceIndex stores.
internal sealed record CscEvidence(
    string ProjectPath,
    string TargetFramework,
    IReadOnlyDictionary<string, string> Properties,
    BuildEvidenceTask Csc);
