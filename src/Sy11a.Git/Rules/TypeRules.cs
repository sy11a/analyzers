using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// The parts of the type rules (case 0010 R-050, R-051): the types the
// rules share and the parts of the title of the pull request against the
// paths the diff changes.
//
// The two rules read the same title and write their finding the same way.
// The types and the skips they share live here, so the rules cannot
// disagree about them.
internal static class TypeRules
{
    // The type of a change that changes text only (R-050): the type of a
    // docs change.
    public const string DocsType = "docs";

    // The type of a change that bumps the patch version (R-051): the type
    // of a fix.
    public const string FixType = "fix";

    // The type of a change that changes the tests only (R-051): the type
    // of a test change.
    public const string TestType = "test";

    // The parts of the title of the pull request, or null when the type
    // rules do not apply: the backlog dialect has no type (R-031), and a
    // title that is not conventional is SYG0102's.
    public static Dialects.ConventionalTitleParts? Parts(RunContext context)
    {
        if (context.Dialect != GitSettings.ConventionalDialect)
        {
            return null;
        }

        return Dialects.ConventionalParts(context.Change.PullRequest!.Title);
    }
}
