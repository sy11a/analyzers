using Sy11a.Gate.Affected;

namespace Sy11a.Test;

// The inputs of the pure comparison step of TestChangeAnalyzer (the
// test-method diff between the base ref and the head). One record for
// them all, so the comparison takes one argument and names the inputs it
// reads:
//   ChangedSources   - the changed source paths of the change set. The
//     comparison applies the `*.cs` filter itself, so callers may pass
//     the change set's paths as they are.
//   BaseTexts        - the base text of a changed path; a path missing
//     from the map has no base version.
//   HeadTexts        - the head text of a changed path; a path missing
//     from the map has no head version.
//   ChangedLines     - the changed lines (R-070) of the same comparison.
//   HeadProjectFiles - the head working tree's `*.csproj` paths; it rides
//     along into the analysis for the coverage rule (R-080).
//   BaseProjectOf    - maps a repository-relative path to its project
//     key - the repository-relative directory of the nearest `*.csproj`
//     above the path, or null when there is no project. The base
//     resolver reads the base tree, the head resolver the head disk;
//     together they decide which head files can stand in for a base
//     file's tests.
//   HeadProjectOf    - the same rule over the head disk.
//   Renames          - the head path -> base path map of the `git diff -M`
//     pairs (#752).
internal sealed record TestChangeInputs(
    IReadOnlyList<string> ChangedSources,
    IReadOnlyDictionary<string, string> BaseTexts,
    IReadOnlyDictionary<string, string> HeadTexts,
    ChangedLines ChangedLines,
    IReadOnlyList<string> HeadProjectFiles,
    Func<string, string?> BaseProjectOf,
    Func<string, string?> HeadProjectOf,
    IReadOnlyDictionary<string, string> Renames)
{
    // The empty rename map: a comparison over a change set without a
    // renamed file reads this one.
    internal static readonly IReadOnlyDictionary<string, string> NoRenames =
        new Dictionary<string, string>(StringComparer.Ordinal);
}
