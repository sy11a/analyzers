// Port of conventional-commits-filter 3.0.0 (MIT License, Copyright (c)
// 2015 Steve Mao), the function `conventionalCommitsFilter`. The full licence
// text is in THIRD-PARTY-NOTICES.md.

namespace Sy11a.Git.ReleasePlease;

// The filter of the commits that a revert cancels.
internal static class ConventionalCommitsFilter
{
    // `conventionalCommitsFilter`: the commits of the list, unchanged.
    //
    // The JavaScript collects the commits that carry a `revert` in the list of
    // the ignored commits:
    //
    //   commits.forEach(function (commit) {
    //     if (commit.revert) {
    //       ignores.push(commit)
    //     }
    //     ret.push(commit)
    //   })
    //
    // release-please never fills in the `revert` of a commit, so the list of
    // the ignored commits stays empty, and so does the list of the removed
    // commits, which the JavaScript fills in with the hashes of the commits
    // that the ignored commits revert. The filter that drops the reverted
    // commits keeps every commit:
    //
    //   ret = ret.filter(function (commit) {
    //     return remove.indexOf(commit.hash) !== 0
    //   })
    //
    // The list of the removed commits is empty, so the index of the hash of a
    // commit in it is -1, which is not 0, and the commit stays. The port
    // therefore returns the commits of the list, in a list of its own.
    //
    // The JavaScript does not trim the commits it keeps: the `filter`
    // callback rebinds a local commit through `modifyValues`, and that local
    // is used only for the `isMatch` against the (empty) list of the ignored
    // commits. The callback returns a boolean, so the `filter` keeps the
    // commits of the list, untrimmed. The port therefore leaves the commits
    // as they are, and no trimmed commit reaches its output.
    public static List<ChangelogCommit> Filter(List<ChangelogCommit> commits)
        => [.. commits];
}
