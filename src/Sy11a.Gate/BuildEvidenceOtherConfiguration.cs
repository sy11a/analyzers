namespace Sy11a.Gate;

// One listed build context that did not run in the outer configuration
// (operator ruling 2026-10-16: other-configuration builds are listed, not
// gated). One row per (project path, configuration): the same project under
// two configurations lists two rows. TargetFrameworks is the sorted set of TFMs
// seen for that pair; Compiled is true when at least one of those TFMs ran
// Csc (the lint then surfaces a "project X compiled in configuration Y" line
// rather than dropping the work). A row is listed whether or not Csc ran,
// e.g. an evaluated `_Sy11aPackGeneratedProps` Release context with no Csc
// still gets a row.
public sealed record BuildEvidenceOtherConfiguration(
    string ProjectPath,
    string Configuration,
    IReadOnlyList<string> TargetFrameworks,
    bool Compiled);
