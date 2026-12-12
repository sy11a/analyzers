using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Lint.Check;

// #482, decision 0009: the host-side verdict on the imports the sandbox's
// tmpfs hid. The build logger records every `<Import>` MSBuild skipped whose
// candidate path lies under /tmp or /run (BuildEvidence.SkippedImports, #1465),
// because a skip raises no diagnostic: the sandboxed build silently ran
// without a file the host has. The decision is made HERE, on the host, after
// the build - the logger runs inside the sandbox, where the closed tmpfs hides
// exactly the files the check is about, so it cannot see them and must not
// try to. One recorded skip whose path exists on the host and is NOT under a
// bind the sandbox put back (a bound root is readable inside the sandbox, so
// a skip below one is MSBuild's own condition, not the sandbox's tmpfs) is
// the whole defect: the build was not the build the host would run.
//
// Fails open for a literal path: an unreadable one is reported as absent
// (no finding) - `File.Exists` and `Directory.Exists` swallow IO/permission
// errors and return false, so the host probe gives no finding for it (#607).
// Fail closed only for a glob: one whose directory cannot be listed counts
// as matching, because the glob has an unknown result and claiming the host
// has no such path would be a false negative.
internal static class SandboxSkippedImports
{
    // The SY-SANDBOX tool problem for the recorded skips the host contradicts,
    // or null when there is none. One problem lists every offending import:
    // they all have the same cause (a path under a closed tmpfs the sandbox
    // did not bind back), so one fix - move the file under a bound root or
    // delete it - clears them all.
    internal static ToolProblem? Problem(
        BuildSandbox sandbox,
        IReadOnlyList<BuildEvidenceSkippedImport>? skipped,
        Func<string, bool> existsOnHost)
    {
        if (skipped is null)
        {
            return null;
        }

        List<string> failures = [];
        foreach (BuildEvidenceSkippedImport import in skipped)
        {
            if (!IsCoveredByBind(sandbox, import.Path) && existsOnHost(import.Path))
            {
                failures.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{import.Path}' ({import.Kind}) imported by {import.ImportingFile}({import.Line},{import.Column})"));
            }
        }

        return failures.Count is 0
            ? null
            : new ToolProblem(
                "SY-SANDBOX",
                "imports the build sandbox hid: " + string.Join("; ", failures) + ". The file exists on the host under /tmp or /run, which the sandbox replaces with an empty tmpfs, so the build ran without it; move it under a bound root (the repository or the packages folder), or remove it");
    }

    // The default host probe: does `path` exist on this machine? A literal
    // path is `File.Exists(path) || Directory.Exists(path)` - an
    // `Exists('/tmp/dir')` condition names a directory, not a file, so the
    // file check alone misses whole trees of imports; `File.Exists`
    // swallows IO/permission errors and returns false for an unreadable
    // literal path, which the gate treats as missing. A wildcard path
    // (MSBuild's NoMatches reason, where the recorded candidate is the glob
    // itself) is resolved as far as it can be, so a wildcard parent is
    // answered by the deepest literal directory above it.
    internal static bool ExistsOnHost(string path)
    {
        if (!HasWildcard(path))
        {
            return File.Exists(path) || Directory.Exists(path);
        }

        int separator = path.LastIndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string directory = separator < 0 ? "." : path[..Math.Max(separator, 1)];
        string pattern = separator < 0 ? path : path[(separator + 1)..];
        return HasWildcard(directory)
            ? LiteralAncestorExists(directory)
            : AnyFileMatches(directory, pattern);
    }

    // A literal directory with entries matching `pattern` (the wildcard
    // parent resolved case). An empty enumeration means the glob matched
    // nothing, which is what MSBuild saw inside the sandbox as well.
    private static bool AnyFileMatches(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            foreach (string _ in Directory.EnumerateFiles(directory, pattern))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A directory that cannot be listed cannot be proven empty: the
            // glob may still match a file in it (fail closed).
            return true;
        }

        return false;
    }

    // The deepest literal ancestor of a wildcard directory (the `**` case):
    // /tmp/**/x.props is answered by /tmp's own existence. Returning false
    // would mean claiming the host has no such path, which is not something a
    // glob can prove.
    private static bool LiteralAncestorExists(string directory)
    {
        string current = directory;
        while (HasWildcard(current))
        {
            int separator = current.LastIndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (separator < 0)
            {
                // No literal segment is left above the glob: it cannot be
                // resolved, so it is reported (fail closed).
                return true;
            }

            current = separator is 0 ? "/" : current[..separator];
        }

        return Directory.Exists(current);
    }

    // True when the path is under one of the sandbox's binds: equal to a bind
    // root or below it at a '/' boundary (ordinal - a host path, so no case
    // folding). A bind root is readable inside the sandbox, so a skip under
    // one is not the tmpfs hiding it.
    private static bool IsCoveredByBind(BuildSandbox sandbox, string path)
    {
        foreach (string bind in sandbox.ReadOnlyPaths)
        {
            if (IsUnder(path, bind))
            {
                return true;
            }
        }

        foreach (string bind in sandbox.WritablePaths)
        {
            if (IsUnder(path, bind))
            {
                return true;
            }
        }

        return false;
    }

    // `path` is `root` or lies below it at a '/' boundary (ordinal).
    private static bool IsUnder(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.Ordinal))
        {
            return true;
        }

        return path.StartsWith(root, StringComparison.Ordinal)
            && path.Length > root.Length
            && (root.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) || path[root.Length] == Path.DirectorySeparatorChar);
    }

    // MSBuild's glob metacharacters. '*' covers '**' as well.
    private static bool HasWildcard(string path) => path.Contains('*', StringComparison.Ordinal) || path.Contains('?', StringComparison.Ordinal);
}