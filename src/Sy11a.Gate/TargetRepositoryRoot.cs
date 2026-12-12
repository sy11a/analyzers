using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate;

// #881: the repository root that owns the TARGET of a gate (a
// solution, a project, a file or a directory a gate was pointed at).
// First the whole spelled chain up to the filesystem root is lstat'd:
// a folder link that has a real `.git` entry on any spelled ancestor
// above it lies inside a checkout and the target is refused. Then the
// root candidate is the nearest spelled ancestor-or-self holding a
// real `.git` entry, and git is probed from that root, never from the
// target spelled through a link. The git probe arrives as a delegate:
// this resolver needs `PathHelper`'s link walk, so it lives in the
// Gate component, and the CLIs pass `GitRepositoryRoot.ShowToplevel`
// (the git-process component may not use Gate).
//
// #1219 item 5: a probe that refuses (no trusted git, a start failure,
// a timeout) refuses the target as well: only "there is no repository
// here" keeps the lexical fallback of today. A probe that answers
// nothing at all is a refusal too - "no answer" is not "no repository",
// and a root git never confirmed is no root at all.
public static class TargetRepositoryRoot
{
    // #881: the repository root that owns the target, or the refusal
    // that replaces it; `showToplevel` is the shared git probe (it
    // answers in the three shapes of `GitProbeResult`: a root, "there is
    // no repository here", or a refusal). Every fallback root is
    // decided inside the resolver, on the spelled path alone - the
    // caller never invents one. A refused probe is no fallback: its
    // refusal replaces the root (#1219 item 5).
    public static TargetRepositoryRootResult Resolve(string targetFullPath, Func<string, GitProbeResult> showToplevel)
    {
        if (string.IsNullOrEmpty(targetFullPath))
        {
            return TargetRepositoryRootResult.Refuse("the target path is empty");
        }

        try
        {
            string spelled = Path.GetFullPath(targetFullPath);
            if (TargetDirectoryOf(spelled) is not { } targetDirectory)
            {
                return TargetRepositoryRootResult.Refuse($"the target '{spelled}' has no parent directory");
            }

            if (LinkInsideCheckoutRefusal(spelled, targetDirectory) is { } linkRefusal)
            {
                return TargetRepositoryRootResult.Refuse(linkRefusal);
            }

            string root = LexicalGitRoot(targetDirectory, out bool fromGitEntry);
            if (!fromGitEntry)
            {
                // No `.git` on the spelled path: today's fallback root is the
                // target's directory, and no git probe runs - a probe from the
                // target would follow a link and move the boundary (#881).
                string fallback = Path.TrimEndingDirectorySeparator(targetDirectory);
                return TargetRepositoryRootResult.Ok(fallback.Length is 0 ? targetDirectory : fallback);
            }

            return GitVerifiedRoot(spelled, root, showToplevel);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return TargetRepositoryRootResult.Refuse(
                $"the repository root of the target '{targetFullPath}' cannot be resolved: {e.Message}");
        }
    }

    // #881: the target's directory - the target itself when it is a
    // directory, else its parent - one rule for every target. Null when
    // the spelled target has no parent directory.
    // A target that is a link to a file (`R/x.slnx` ->
    // /elsewhere) is not lstat'd here: the chain starts at its
    // parent, so the root stays R and the boundary does not move;
    // the file's own link is the #794 link walk's concern. A
    // target that is a link to a directory passes Directory.Exists,
    // becomes the first entry of the chain and is lstat'd, so it
    // is refused inside a checkout.
    private static string? TargetDirectoryOf(string spelled)
    {
        if (Directory.Exists(spelled))
        {
            return spelled;
        }

        return Path.GetDirectoryName(spelled);
    }

    // #881: git is probed from the lexical root, never from the target,
    // and its answer must be the root's real path.
    private static TargetRepositoryRootResult GitVerifiedRoot(string spelled, string root, Func<string, GitProbeResult> showToplevel)
    {
        string? resolvedRoot = PathHelper.ResolveFinal(root);
        if (resolvedRoot is not { Length: > 0 })
        {
            return TargetRepositoryRootResult.Refuse(
                $"the repository root '{root}' of the target '{spelled}' cannot be resolved to a real path");
        }

        // The answer is read defensively: a probe that answers nothing at
        // all is not a crash but a refusal (#1219 item 5) - "no answer"
        // is not "there is no repository here", so the fallback root
        // stays unused and the target is refused.
        GitProbeResult? probe = showToplevel(root);
        if (probe is null)
        {
            return TargetRepositoryRootResult.Refuse(
                $"the repository root of the target '{spelled}' cannot be verified: {NoAnswer}");
        }

        if (probe.Refusal is { } refusal)
        {
            // #1219 item 5: the probe REFUSED - no trusted git, a start
            // failure, a timeout. That is not "there is no repository
            // here": the refusal replaces the lexical fallback, so a host
            // whose git cannot be resolved refuses the target instead of
            // auditing it against a root git never confirmed. The report
            // names the probe's own text.
            string reason = refusal.Length is 0 ? "the git probe refused to answer" : refusal;
            return TargetRepositoryRootResult.Refuse(
                $"the repository root of the target '{spelled}' cannot be verified: {reason}");
        }

        if (probe.Root is not { } toplevel)
        {
            // git ran and answered that there is no repository here:
            // today's fallback stays - the fallback root is the lexical
            // root, never the target spelled through a link (#881). The
            // root may be the target directory spelled with a trailing
            // separator: trim it, as the no-`.git` fallback does. The
            // `Length is 0` guard is defensive (GetFullPath never yields
            // an empty root), kept in line with the no-`.git` fallback.
            string trimmedRoot = Path.TrimEndingDirectorySeparator(root);
            return TargetRepositoryRootResult.Ok(trimmedRoot.Length is 0 ? root : trimmedRoot);
        }

        return PathHelper.PathsEqual(toplevel, resolvedRoot)
            ? TargetRepositoryRootResult.Ok(toplevel)
            : TargetRepositoryRootResult.Refuse(
                $"the repository root of the target '{spelled}' does not match its spelling: git reports '{toplevel}', the spelled root '{root}' resolves to '{resolvedRoot}'");
    }

    // #881: the refusal for a target named through a folder link inside
    // the repository.
    private static string LinkRefusal(string spelled, string linkPath)
        => $"the target '{spelled}' is named through the folder link '{linkPath}' inside the repository; name the target by its real path";

    // #881: the nearest spelled ancestor-or-self holding a `.git` entry
    // that is a real directory or a regular file (a gitfile: worktrees,
    // submodules); a `.git` that is itself a link does not count. Without
    // one, the answer is the start directory and fromGitEntry is false.
    private static string LexicalGitRoot(string startDirectory, out bool fromGitEntry)
    {
        string candidate = startDirectory;
        bool found = HoldsGitEntry(candidate);
        while (!found && Path.GetDirectoryName(candidate) is { } parent)
        {
            candidate = parent;
            found = HoldsGitEntry(candidate);
        }

        fromGitEntry = found;
        return candidate;
    }

    // #881: lstat every spelled directory from the target directory up
    // to the filesystem root, following nothing. A link L with a real
    // `.git` entry on a spelled ancestor STRICTLY above it (probing
    // that ancestor never traverses L) lies inside a checkout and
    // could move the root - and with it every link-walk boundary
    // (#794) - out of it: refuse, naming L and the spelled target. A
    // link with no real `.git` above it (a symlinked home, a symlinked
    // checkout outside another checkout) stays allowed.
    private static string? LinkInsideCheckoutRefusal(string spelled, string targetDirectory)
    {
        List<string> chain = [];
        string current = targetDirectory;
        while (true)
        {
            chain.Add(current);
            string? parent = Path.GetDirectoryName(current);
            if (parent is null || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        for (int linkIndex = 0; linkIndex < chain.Count; linkIndex++)
        {
            SpelledEntryKind kind = SpelledEntryKindOf(chain[linkIndex]);
            if (kind is SpelledEntryKind.Unreadable)
            {
                // Fail closed: a segment of the spelled chain that cannot
                // be inspected is a refusal, never "not a link".
                return $"the spelled directory '{chain[linkIndex]}' of the target '{spelled}' cannot be inspected";
            }

            if (kind is not SpelledEntryKind.Link)
            {
                continue;
            }

            for (int above = linkIndex + 1; above < chain.Count; above++)
            {
                if (HoldsGitEntry(chain[above]))
                {
                    return LinkRefusal(spelled, chain[linkIndex]);
                }
            }
        }

        return null;
    }

    // #881: what one lstat of a spelled entry says - the entry itself
    // is never followed: Missing, Plain (a real directory or regular
    // file), Link, or Unreadable.
    private enum SpelledEntryKind
    {
        Missing,
        Plain,
        Link,
        Unreadable,
    }

    // #881: File.GetAttributes reads the entry itself (lstat) and
    // throws on a segment it cannot walk, so the failures stay visible.
    // On Windows only a reparse point whose LinkTarget is set counts as
    // a link (a symlink or a junction): OneDrive placeholders and
    // dedup reparse points are Plain.
    private static SpelledEntryKind SpelledEntryKindOf(string path)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                return SpelledEntryKind.Plain;
            }

            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget is null ? SpelledEntryKind.Plain : SpelledEntryKind.Link;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return SpelledEntryKind.Missing;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return SpelledEntryKind.Unreadable;
        }
    }

    // #881: does the directory hold a real `.git` - a plain directory
    // or a regular gitfile (worktrees, submodules), never a link?
    // lstat of the final `.git` segment only; the kernel follows the
    // spelled segments in front of it, and any link among them;
    // each such link is checked by the chain walk in
    // LinkInsideCheckoutRefusal when the loop reaches it.
    // A missing or unreadable `<ancestor>/.git` is no entry: the
    // upward search continues.
    private static bool HoldsGitEntry(string directory)
        => SpelledEntryKindOf(Path.Combine(directory, ".git")) is SpelledEntryKind.Plain;

    // #1219 item 5: the refusal text of a probe that answered nothing at
    // all: under the fail-closed model "no answer" is a refusal and never
    // "there is no repository here", so the lexical fallback is not used.
    private const string NoAnswer = "the git probe gave no answer";
}
