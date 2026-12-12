using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The result of the `instructions` rule: the names the entries of
// `opencode.json` match, with the files of the index they resolve to,
// the findings of the entries that match no file and the advisory signals
// of the entries that name a file outside the repository.
//
// The files are the names the entries match, in the ordinal order of the
// name, and the reals are the files of the index the names resolve to,
// in the same order: a name is a file of the set under the name the
// harness loads it by.
internal sealed record InstructionsResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Reals,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<AdvisorySignal> Advisory);
