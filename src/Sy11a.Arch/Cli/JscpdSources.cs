using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The exact file list the jscpd runs scan (spec 0004 R-040, #287): the .cs files the
// solution's projects compile, without the generated ones. A plain scan root (`.`) makes
// jscpd walk the whole repository and pick up loose C# outside the solution (a `tools/`
// script), which R-040 forbids; the list pins the scan to what the compiler sees.
// `Project.Documents` is exactly that set: it excludes additional documents (not
// compiled) and source-generator output. Generated code is filtered the way the package
// marks it — `GeneratedCodeDetector.IsGenerated` with the project's analyzer-config
// provider, the same detection the analyzer driver applies (case 0003 R-021), which also
// covers the `.g.cs`-style names and honours editorconfig `generated_code`. The list is
// the single authority on what is scanned: jscpd gets no `ignore` globs at all, because
// they match against the absolute `path` entries and a repository checked out under any
// parent directory named `bin` or `obj` then scans zero files without an error (measured,
// 5.4.1); the `.git`/`bin`/`obj` exclusion therefore lives here, on the repo-relative
// path. The list is computed once per check and shared by every jscpd run of that check.
internal static class JscpdSources
{
    // Full paths, distinct (a file can be compiled by several projects or target
    // frameworks), ordinally sorted so the same solution always yields the same
    // deterministic, deduplicated list. The ordinal comparer is bookkeeping, not a join
    // key: the report's file names come back absolute (`--absolute` in `JscpdRunner`),
    // and `ClonePass.RepoRelative` maps them back to the repo-relative form that
    // `ChangeCouplingInput` and `ChangedLines` key on.
    public static async Task<IReadOnlyList<string>> CollectAsync(Solution solution, string repositoryRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(solution);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        HashSet<string> paths = [with(StringComparer.Ordinal)];
        foreach (Project project in solution.Projects)
        {
            // The project's own analyzer-config provider — the same lookup
            // `HandWrittenCode.GetProvider` does — so an editorconfig
            // `generated_code` value is honoured the way the analyzer honours it.
            AnalyzerConfigOptionsProvider? provider = project.AnalyzerOptions.AnalyzerConfigOptionsProvider;
            foreach (Document document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? path = await TryAcceptAsync(document, provider, repositoryRoot, cancellationToken).ConfigureAwait(false);
                if (path is not null)
                {
                    _ = paths.Add(path);
                }
            }
        }

        // The ordinal sort also frees the run from the solution's project order, so the
        // same solution always scans the same list in the same order.
        List<string> ordered = [.. paths];
        ordered.Sort(StringComparer.Ordinal);
        return ordered;
    }

    // One document's verdict: its normalised full path when it belongs in the scan,
    // null when it does not — no file path, not `.cs` (a VB document of a mixed
    // solution), not on disk (a workspace view of a removed file), outside the
    // repository root, under a `.git`/`bin`/`obj` directory, or generated.
    private static async Task<string?> TryAcceptAsync(
        Document document,
        AnalyzerConfigOptionsProvider? provider,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        string? filePath = document.FilePath;
        if (string.IsNullOrEmpty(filePath) || !filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string fullPath = ProcessHelpers.NormalizeFullPath(filePath);
        if (!PathHelper.IsUnder(fullPath, repositoryRoot) || !File.Exists(fullPath))
        {
            return null;
        }

        if (IsUnderExcludedDirectory(fullPath, repositoryRoot))
        {
            return null;
        }

        SyntaxTree? tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
        if (tree is null || GeneratedCodeDetector.IsGenerated(tree, provider, cancellationToken))
        {
            return null;
        }

        return fullPath;
    }

    // The old jscpd `ignore` globs `**/.git/**`, `**/bin/**` and `**/obj/**`, kept with
    // their old semantics but matched against the REPO-RELATIVE path: jscpd matched the
    // globs against the absolute `path` entries, so a repository under any parent named
    // `bin` or `obj` (`/home/u/bin/repo`) scanned zero files without an error (measured,
    // 5.4.1). Ordinal, like the case-sensitive globs. The generated-file globs need no
    // counterpart: `GeneratedCodeDetector.IsGenerated` already covers those names (and
    // the editorconfig `generated_code` section besides).
    private static bool IsUnderExcludedDirectory(string fullPath, string repositoryRoot)
    {
        string repoRelative = PathHelper.ToRepoRelative(fullPath, repositoryRoot);
        foreach (string segment in repoRelative.Split('/'))
        {
            if (segment is ".git" or "bin" or "obj")
            {
                return true;
            }
        }

        return false;
    }
}
