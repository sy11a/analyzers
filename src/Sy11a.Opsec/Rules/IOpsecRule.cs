using Sy11a.Gate;

namespace Sy11a.Opsec.Rules;

// One rule of the gate: what the report calls it, and the check of one scanned file. The
// scanner (CheckCommand's loop) iterates the rule table (RuleInfoTable) and hands every rule
// every file of the scan; a rule that does not apply to a shape answers nothing - the shape
// rules to come skip binary blobs (R-023), and every rule keeps its own judgement.
internal interface IOpsecRule
{
    // The rule as the report names it: its id, its title and its text.
    RuleInfo Info { get; }

    // Whether an allowPaths entry of the settings exempts this file from the rule
    // (R-032): the scanner asks before it hands the file over, and skips the check when
    // it holds. A rule that can never be exempted answers false itself - SYO0001 always
    // runs on every file (decision 0015) - and a rule that can be, answers for its own
    // id through the exemptions.
    bool IsExemptFor(ScannedFile file, PathExemptions exemptions);

    // The check of one scanned file: the findings it adds name the file's masked path
    // (ScannedFile.ShownPath) and never the matched text.
    void Check(ScannedFile file, ICollection<Finding> findings);
}
