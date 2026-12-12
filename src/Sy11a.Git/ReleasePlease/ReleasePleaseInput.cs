namespace Sy11a.Git.ReleasePlease;

// The markers the input format of release-please uses: the nested commits of
// a message, and the override of the body of a pull request.
//
// The shapes of the port live in the files of their own types, one type per
// file: the commit the port reads in ReleasePleaseCommit.cs, the commit the
// parse returns in ConventionalCommit.cs, the drop of a part the parser could
// not read in ParseDrop.cs, and the result of the parse in ParseResult.cs.
internal static class ReleasePleaseInput
{
    // 'BEGIN_NESTED_COMMIT'
    internal const string BeginNestedCommit = "BEGIN_NESTED_COMMIT";

    // 'END_NESTED_COMMIT'
    internal const string EndNestedCommit = "END_NESTED_COMMIT";

    // 'BEGIN_COMMIT_OVERRIDE'
    internal const string BeginCommitOverride = "BEGIN_COMMIT_OVERRIDE";

    // 'END_COMMIT_OVERRIDE'
    internal const string EndCommitOverride = "END_COMMIT_OVERRIDE";
}
