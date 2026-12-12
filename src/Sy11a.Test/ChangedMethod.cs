namespace Sy11a.Test;

// A method whose body the change touched, with everything R-081 / R-082 need
// to evaluate it (T25b, R-070: symbols whose bodies changed). `Path` is the
// repository-relative source path, the same shape as ChangedLines and
// FileCoverage. `Name` is the symbol's display string (full namespace, type
// and member). `Line` is where the member is declared: the identifier for
// methods, the `get`/`set`/`init` keyword for accessors, the property's
// identifier for expression-bodied properties, `this` for expression-bodied
// indexers. `BodyStartLine` and `BodyEndLine` are the 1-based inclusive
// span the change uses (ChangedLines.Touches takes the same form).
// `CyclomaticComplexity` is the source cyclomatic complexity, computed by
// the gate's own Roslyn code (R-065), not the Cobertura value.
internal sealed record ChangedMethod(
    string Path,
    string Name,
    int Line,
    int BodyStartLine,
    int BodyEndLine,
    int CyclomaticComplexity);
