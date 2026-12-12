using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// The facts of one scan the header states (R-013): the counts of the scan, and the
// allowPaths entries the settings gave with what they exempted (R-032).
internal sealed record RunFacts(
    string Mode,
    int Scanned,
    int Binary,
    int Gitlinks,
    int Symlinks,
    IReadOnlyList<PathExemptions.Entry> AllowPaths);
