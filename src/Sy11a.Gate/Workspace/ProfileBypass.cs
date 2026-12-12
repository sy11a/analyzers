namespace Sy11a.Gate.Workspace;

// One bypass of the profile report: a pre-existing configuration line that
// disables or weakens a gated rule, kept in its own JSON array instead of
// being merged into nearby or the unchanged-file findings count. The
// coversChangedFiles list names every changed file the bypass may silence
// (R-011's whole-file rule, and directory scoping for .editorconfig /
// Directory.Build.* / *.csproj / *.props / *.targets). A bypass on a
// changed line is failing, not bypasses.
public sealed record ProfileBypass(
    string RuleId,
    string Message,
    string Path,
    int Line,
    IReadOnlyList<string> CoversChangedFiles);
