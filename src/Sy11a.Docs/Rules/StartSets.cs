namespace Sy11a.Docs.Rules;

// The two start sets of a session: the set of Claude Code, the set of
// opencode, and the rules that a `paths:` frontmatter scopes out of the
// set of Claude Code.
//
// The scoped rules come in the ordinal order of their path, so the report
// of a run does not depend on the order of the index.
internal sealed record StartSets(
    StartSet Claude,
    StartSet Opencode,
    IReadOnlyList<string> ScopedRules);
