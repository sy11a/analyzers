using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// #1396: the build working directory is the process working directory,
// bound by its spelling: the sandbox argument builder no longer gives it a
// writable bind of its own when another writable root of the plan already
// contains it (BuildSandboxArguments.WritableBinds), but its spelling is
// still the sandbox's --chdir and, outside every writable root, its own
// bind. Inside a writable root (the repository, the run directory, the
// run's temp root, the restore's writable packages root or a kept writable
// home root) every component below that root can be renamed by the code one
// sandbox runs - only a mount point itself is protected - and replaced by a
// link into $HOME; the next sandbox of the run (the restore's retry, the
// build, the build's retry) would then follow the swapped spelling. So the
// spelling is checked on the CURRENT file system before each of them: no
// component below a writable root that contains the working directory may
// be a link, and the working directory's real path must be the root's real
// path plus the spelled rest. A path that cannot be resolved or inspected is
// refused, fail closed. The refusal is the BuildSandboxException the callers
// report as SY-SANDBOX, before any sandbox starts.
internal static class WorkingDirectorySpelling
{
    private const string WorkingDirectoryName = "the build working directory";

    // #1396's low item: a path the plan binds or chdirs to as spelled must be
    // fully qualified before it reaches bwrap, which would resolve a relative
    // spelling against its own working directory. An empty path (failed
    // trust) is the plan's own skip and is not judged here.
    internal static void RequireFullyQualified(string? path, string what, string sandboxSubject)
    {
        if (string.IsNullOrEmpty(path) || Path.IsPathFullyQualified(path))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{what} {path} is not a fully qualified path; {sandboxSubject} binds it as spelled and bwrap would resolve it against its own working directory, so the gate refuses it before any sandbox starts (decision 0009, #1396)");
    }

    // The walk and the comparison above, over every writable root of the plan
    // that contains the working directory, by the root's spelling or by its
    // real path (a root spelled through a link above it). A root equal to the
    // working directory has nothing between them to swap.
    internal static void RequireResolvesAsSpelled(string workingDirectory, IReadOnlyList<(string? Root, string What)> writableRoots, string sandboxSubject)
    {
        foreach ((string? root, string what) in writableRoots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            string realRoot = PathHelper.ResolveFinal(root) ?? throw Unresolvable($"{what} {root}", workingDirectory, sandboxSubject);
            if (SpelledBase(workingDirectory, root, realRoot) is not { } spelledBase)
            {
                continue;
            }

            RequireNoLinkBelow(workingDirectory, spelledBase, root, what, sandboxSubject);
            RequireRealPathAsSpelled(workingDirectory, spelledBase, realRoot, root, what, sandboxSubject);
        }
    }

    // The M1 of #1396's Opus review: a working directory that no bound
    // writable root of the plan contains - by the spellings, or by the real
    // paths of both, the argument builder's own test
    // (BuildSandboxArguments.WritableBinds) - keeps a writable bind of its
    // own, and bwrap resolves that bind's source by its spelling in every
    // sandbox. Its
    // parents lie outside every writable root, yet they may be writable to
    // the sandboxed code through --dev-bind / / (/var/tmp/w/b): the first
    // sandbox swaps /var/tmp/w for a link, and the next one, from the same
    // plan, binds what the link names - ~/.config - writable. So such a
    // working directory must resolve to its own spelling, at plan time and
    // before every sandbox that reuses the plan; one that does not, or
    // cannot be resolved, is refused. A working directory the builder drops
    // the bind of has none to swap: --chdir alone follows its spelling, and
    // under a root RequireResolvesAsSpelled holds that spelling.
    internal static void RequireOwnBindResolvesAsSpelled(string workingDirectory, IReadOnlyList<(string? Root, string What)> boundRoots, string sandboxSubject)
    {
        string realWorkingDirectory = PathHelper.ResolveFinal(workingDirectory)
            ?? throw Unresolvable($"{WorkingDirectoryName} {workingDirectory}", workingDirectory, sandboxSubject);
        foreach ((string? root, _) in boundRoots)
        {
            if (!string.IsNullOrEmpty(root)
                && (StrictlyUnder(workingDirectory, root)
                    || (PathHelper.ResolveFinal(root) is { } realRoot && StrictlyUnder(realWorkingDirectory, realRoot))))
            {
                return;
            }
        }

        if (PathSpelling.ResolvesAsSpelled(workingDirectory, realWorkingDirectory))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{WorkingDirectoryName} {workingDirectory} lies outside every root {sandboxSubject} binds writable, so it is bound writable by its own spelling, but it resolves to {realWorkingDirectory}; code in one sandbox may have swapped a part of it for a link, and the next sandbox would bind what the link names writable; run the gate from a working directory reached without links (decision 0009, #1396)");
    }

    // #1404's own-spelling rule for the other paths the gate uses by
    // their spelling across sandboxes (the repository, the run directory,
    // the run directory's parent, the packages root, the restore's
    // throwaways) lives in the lower layer, PathSpelling, since #1413: the
    // arch tool's sandboxes hold their packages folders to it too.

    // #1421: no component of `path` below `root` is a link (lstat, links
    // not followed) - the walk RequireResolvesAsSpelled runs for the
    // working directory, for a path the gate uses by its spelling inside a
    // directory an earlier sandbox could write (a read-only mount point in
    // a throwaway, BuildSandboxPlan.RequireMountPointLinkFree). `root`
    // itself is not judged (its own rule holds it), a missing component is
    // the caller's to judge, and one that cannot be inspected is refused.
    internal static void RequireNoLinkBelowRoot(string path, string root, string what, string use, string remedy)
    {
        if (FirstLinkBelow(path, root, (current, reason) => new BuildSandboxException(
                $"{what} {path} cannot be inspected at {current} ({reason}); {use}, so the gate cannot prove it is where its spelling says; nothing is bound (decision 0009, #1421)")) is not { } link)
        {
            return;
        }

        throw new BuildSandboxException(
            $"{what} {path} passes through the link {link}; {use}, so the read-only bind would land where the link names and leave the spelling a link the code controls; {remedy} (decision 0009, #1421)");
    }

    // The first component of `path` below `spelledBase` that is a link
    // (the gate's lstat, ComponentLinkRead), or null; a component that
    // cannot be read is the caller's refusal (`uninspectable`, with the
    // component and the reason, the errno named), never a pass (#1421:
    // FileInfo answered "no link" for it). A missing component ends the
    // walk: nothing below it exists, and what is missing is the caller's
    // to judge.
    private static string? FirstLinkBelow(string path, string spelledBase, Func<string, string, BuildSandboxException> uninspectable)
    {
        string current = Path.TrimEndingDirectorySeparator(spelledBase);
        foreach (string component in Path.GetRelativePath(spelledBase, path).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (component is ".")
            {
                continue;
            }

            current = Path.Join(current, component);
            (bool isLink, bool missing, string? unreadable) = ComponentLinkRead.Read(current);
            if (unreadable is { } reason)
            {
                throw uninspectable(current, reason);
            }

            if (isLink)
            {
                return current;
            }

            if (missing)
            {
                return null;
            }
        }

        return null;
    }

    // The spelling of the root the working directory is spelled under: the
    // root as given, or its real path; null when it lies under neither.
    private static string? SpelledBase(string workingDirectory, string root, string realRoot)
    {
        if (StrictlyUnder(workingDirectory, root))
        {
            return root;
        }

        return StrictlyUnder(workingDirectory, realRoot) ? realRoot : null;
    }

    private static void RequireNoLinkBelow(string workingDirectory, string spelledBase, string root, string what, string sandboxSubject)
    {
        if (FirstLinkBelow(workingDirectory, spelledBase, (current, reason) => new BuildSandboxException(
                $"{WorkingDirectoryName} {workingDirectory} cannot be inspected at {current} ({reason}); {sandboxSubject} cannot prove the working directory inside {what} {root} is where its spelling says (decision 0009, #1396)")) is not { } link)
        {
            return;
        }

        throw new BuildSandboxException(
            $"{WorkingDirectoryName} {workingDirectory} passes through the link {link} inside {what} {root}, a root {sandboxSubject} binds writable; code in one sandbox can swap that spelling for a link into $HOME, and the next sandbox would follow it to the real home state; run the gate from a working directory reached without links (decision 0009, #1396)");
    }

    private static void RequireRealPathAsSpelled(string workingDirectory, string spelledBase, string realRoot, string root, string what, string sandboxSubject)
    {
        string realWorkingDirectory = PathHelper.ResolveFinal(workingDirectory)
            ?? throw Unresolvable($"{WorkingDirectoryName} {workingDirectory}", workingDirectory, sandboxSubject);

        string expected = Path.TrimEndingDirectorySeparator(Path.Join(realRoot, Path.GetRelativePath(spelledBase, workingDirectory)));
        if (string.Equals(Path.TrimEndingDirectorySeparator(realWorkingDirectory), expected, TrustRoots.PathComparison))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{WorkingDirectoryName} {workingDirectory} lies inside {what} {root}, a root {sandboxSubject} binds writable, but resolves to {realWorkingDirectory} and not to {expected}, where its spelling says; code in one sandbox may have swapped a part of it for a link, and the next sandbox would follow it (decision 0009, #1396)");
    }

    private static BuildSandboxException Unresolvable(string subject, string workingDirectory, string sandboxSubject) =>
        new($"{subject} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {sandboxSubject} cannot prove the build working directory {workingDirectory} is where its spelling says (decision 0009, #1396)");

    private static bool StrictlyUnder(string path, string root)
    {
        return BuildSandboxPlan.PathEqualsOrUnder(path, root)
            && !string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root), TrustRoots.PathComparison);
    }
}
