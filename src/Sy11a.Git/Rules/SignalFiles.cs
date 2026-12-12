namespace Sy11a.Git.Rules;

// The files one revision names in `git.gateSignals` (case 0010 R-052):
// the catalogs of the rules, the globalconfigs that hold the severities
// and the rule-kinds file that holds the effect of every rule (#764).
internal readonly record struct SignalFiles(
    IReadOnlyList<string> Catalogs,
    IReadOnlyList<string> GlobalConfigs,
    IReadOnlyList<string> RuleKinds)
{
    // No file at all: the settings that were read name none.
    public static SignalFiles None => new([], [], []);

    // True when no catalog, globalconfig or rule-kinds file is named.
    public bool IsEmpty => Catalogs.Count is 0 && GlobalConfigs.Count is 0 && RuleKinds.Count is 0;
}
