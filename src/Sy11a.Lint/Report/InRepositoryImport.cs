namespace Sy11a.Lint.Report;

// One import ImportedBuildFiles kept: the full path (the repository root as
// given joined with Relative) and the repository-relative key.
internal readonly record struct InRepositoryImport(string Path, string Relative);
