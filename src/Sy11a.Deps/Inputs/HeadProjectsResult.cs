namespace Sy11a.Deps.Inputs;

// The answer of one head read (case 0011 R-062, plan rulings "Which
// projects SYV0022 reads" and "Excluded projects"): every project
// that was read whole, the paths an exclude glob matched — a tracked
// project, a solution or a project one lists; not read, but listed,
// so nothing it hides goes quiet, each path cut to the quoted cap and
// the list itself capped, a flag — not a count, for an exact count of
// what a cap withheld would need unbounded state — saying more was
// withheld past it, carried beside the list for the report's closing
// line — the gitlinks the listing carries,
// each a submodule whose projects are not checked (review 1.4, item
// 9) — and the SYV-TFM problems that withheld a read, raw text the
// CLI cleans; each names the project and the file, the line where
// one is known. A problem never leaves a half answer beside it: a
// run failure — the commit would not resolve, the listing would not
// read, the project cap was passed — is the same list with nothing
// read and nothing excluded. A record, because the answer is data
// with value equality.
internal sealed record HeadProjectsResult(
    IReadOnlyList<HeadProject> Projects,
    IReadOnlyList<string> Excluded,
    bool ExcludedWithheld,
    IReadOnlyList<string> Submodules,
    IReadOnlyList<string> Problems)
{
    // The answer of a run that read nothing: the one problem that
    // withheld the whole head.
    public static HeadProjectsResult Refused(string problem)
        => new([], [], ExcludedWithheld: false, [], [problem]);

    public bool HasProblems => Problems.Count > 0;
}
