using Sy11a.Deps.Inputs;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The Cli's map between the head projects' own shapes and the ones
// the rules and the report read (case 0011 R-062): the declared
// frameworks become the rules' inputs — the Inputs types must not
// reach the Rules — and the verdict becomes the report's findings,
// advisory signals and not-checked lines. A project finding points at
// the file and line where the moniker is written, repository-relative
// through the writer's own SRCROOT base (plan ruling "Where a SYV0022
// finding points"); an excluded path — a tracked project, a solution
// or a project one lists — is one not-checked line, so nothing the
// setting hides goes quiet (plan ruling "Excluded projects").
internal static class TfmPlatform
{
    // The cap of each group of lines the report lists (review 1.4,
    // item 7): the excluded paths of a hostile tree, and its
    // submodules, would else write one line per path into the
    // not-checked section. Each group holds at most this many lines,
    // then one closing line that says more was withheld.
    private const int MaxListedLines = 100;

    // The rules' inputs: every framework every read project declares,
    // in the head's path order, each carrying the project's path and
    // the file and line the value is written at.
    public static IReadOnlyList<TfmInput> InputsOf(IReadOnlyList<HeadProject> projects)
    {
        List<TfmInput> inputs = [];
        foreach (HeadProject project in projects)
        {
            foreach (DeclaredFramework framework in project.Frameworks.Frameworks)
            {
                inputs.Add(new TfmInput(project.Path, framework.Moniker, framework.Path, framework.Line));
            }
        }

        return inputs;
    }

    // The verdict's error findings as the report's findings: each is
    // one that gates (R-004).
    public static IReadOnlyList<Finding> FindingsOf(TfmVerdict verdict)
    {
        List<Finding> findings = [];
        foreach (TfmFinding finding in verdict.Findings)
        {
            if (finding.IsError)
            {
                findings.Add(FindingOf(finding));
            }
        }

        return findings;
    }

    // The verdict's advisory findings as the signals the report lists
    // and does not gate (R-004): a channel inside its end-of-support
    // window, at the place its moniker is written.
    public static IReadOnlyList<AdvisorySignal> SignalsOf(TfmVerdict verdict)
    {
        List<AdvisorySignal> signals = [];
        foreach (TfmFinding finding in verdict.Findings)
        {
            if (!finding.IsError)
            {
                signals.Add(new AdvisorySignal(finding.RuleId, finding.File, finding.Line, finding.Message, Detail: null));
            }
        }

        return signals;
    }

    // What the report lists as not checked: the inputs the rules could
    // compare against nothing — a moniker the gate does not know, a
    // channel the mirror does not carry — every excluded path, a
    // tracked project, a solution or a project one lists, so the
    // setting never silences one quietly, and every gitlink of the
    // head, a submodule whose projects the listing does not carry
    // (review 1.4, item 9). Each group is capped (review 1.4, item
    // 7): at most `MaxListedLines` lines, then one closing line for
    // the rest — the excluded group's line also carries the flag of
    // the paths the head read itself withheld past its own cap
    // (review 967 M1), so nothing disappears silently on either side.
    public static IReadOnlyList<NotCheckedRule> NotCheckedOf(
        TfmVerdict verdict,
        IReadOnlyList<string> excluded,
        bool excludedWithheld,
        IReadOnlyList<string> submodules)
    {
        List<NotCheckedRule> notChecked = [];
        foreach (string text in verdict.NotChecked)
        {
            notChecked.Add(new NotCheckedRule(TfmRules.EndOfSupportId, text));
        }

        AddCapped(notChecked, excluded, excludedWithheld, "excluded paths", static path => $"{path}: excluded by deps.tfm.excludeProjects");
        AddCapped(notChecked, submodules, withheldBeyond: false, "submodules", static path => $"{path}: a submodule; its projects are not checked");
        return notChecked;
    }

    // One capped group of not-checked lines: the first
    // `MaxListedLines` paths become their lines, and the rest —
    // together with whatever the run's walk already withheld past its
    // own accumulator cap — is one closing line, a flag like
    // `ProblemLog`'s and no count: the run side knows only that more
    // were withheld, so no number a reader could check is promised,
    // and no withheld path goes quiet.
    private static void AddCapped(List<NotCheckedRule> notChecked, IReadOnlyList<string> paths, bool withheldBeyond, string moreWhat, Func<string, string> lineOf)
    {
        bool withheld = withheldBeyond;
        int listed = 0;
        foreach (string path in paths)
        {
            if (listed < MaxListedLines)
            {
                notChecked.Add(new NotCheckedRule(TfmRules.EndOfSupportId, lineOf(path)));
                listed++;
            }
            else
            {
                withheld = true;
            }
        }

        if (!withheld)
        {
            return;
        }

        notChecked.Add(new NotCheckedRule(TfmRules.EndOfSupportId, $"and more {moreWhat} not listed"));
    }

    // One error finding of the report: level `error`, the file where
    // the moniker is written — repository-relative, the default base
    // the SARIF writer answers for as SRCROOT — and the line of the
    // value, at its start (the column is not collected).
    private static Finding FindingOf(TfmFinding finding)
    {
        return new Finding(
            finding.RuleId,
            Level: "error",
            finding.Message,
            finding.File,
            StartLine: finding.Line,
            StartColumn: 1,
            EndLine: 0,
            EndColumn: 0,
            Projects: [],
            TargetFrameworks: [],
            Details: new FindingDetails(
                Subject: null,
                FixSafety: null,
                FixCommand: null,
                FixSharedRef: null,
                PathBaseId: null));
    }
}
