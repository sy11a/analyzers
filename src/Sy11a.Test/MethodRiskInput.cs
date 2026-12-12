namespace Sy11a.Test;

// One method the R-081 / R-082 rules need to evaluate (T25b). `Method` is the
// changed method (Path, body span, own cyclomatic complexity). `SmallTested`
// is true when at least one `small` test project references the production
// project of the method, false otherwise (R-082's two modes: an error in
// projects with small coverage, a note without). `ProjectName` names the
// production project, so the R-082 message can say which one has no small
// test project referencing it.
internal sealed record MethodRiskInput(ChangedMethod Method, bool SmallTested, string ProjectName);
