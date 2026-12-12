using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

// A repository root no git answers for (opus batch 92985711 minor 4): ChangedLines and PathHelper.PathCaseComparerFor
// read the case rule of a root from its core.ignorecase, and a root that is no repository keeps the case-sensitive
// Ordinal rule on every OS, so a map built in memory has one rule wherever the test runs. Linked into the test projects
// that build changed lines in memory.
internal static class NoRepositoryRoot
{
    internal const string Value = "/nonexistent/sy11a-no-repository";

    // No changed line at all.
    internal static ChangedLines None() => new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), Value);

    // The changed lines of the entries, one entry per path.
    internal static ChangedLines Of(params (string Path, ChangedFileLines Lines)[] entries)
        => new(entries.ToDictionary(static entry => entry.Path, static entry => entry.Lines, StringComparer.Ordinal), Value);

    // Every path changed as a whole file.
    internal static ChangedLines WholeFiles(params string[] paths)
        => Of([.. paths.Select(static path => (path, new ChangedFileLines(WholeFile: true, [])))]);
}
