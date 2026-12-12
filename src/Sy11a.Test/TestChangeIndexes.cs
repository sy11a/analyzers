namespace Sy11a.Test;

// The parsed test-method indexes of the changed source files, base and head,
// with the project key of each path on either side. The vacuity gate (#1120)
// reads them to find its candidate rows (VacuityRows.Compute); the keys of
// both index maps are repository-relative paths.
internal sealed record TestChangeIndexes(
    IReadOnlyDictionary<string, TestMethodIndex> Base,
    IReadOnlyDictionary<string, TestMethodIndex> Head,
    IReadOnlyDictionary<string, string?> BaseProjectByPath,
    IReadOnlyDictionary<string, string?> HeadProjectByPath);
