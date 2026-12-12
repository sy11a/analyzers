namespace Sy11a.Gate.Verdicts;

// One row of the census's language-version list (R-030): the project name
// (file name without extension, as `VerdictCompilations` keeps it), the TFM
// the compilation was built for, and the effective C# language version the
// compilation was created with. Names and versions only — no code, no
// paths, no symbol names.
public sealed record ProjectLanguageVersion(string Project, string TargetFramework, string LanguageVersion);
