namespace Sy11a.Gate.Affected;

// R-004: the temp root lies outside the repository's tree, and what lives in
// it depends on the use: profile mode keeps its index copy, objects, graph
// reads and build run directory there; an --affected read keeps only its
// index copy, objects and hooks directory there.
// The root goes under TMPDIR (resolved, on the sandboxed platform: #1388),
// so a TMPDIR pointed inside the repository is refused (the directory is
// removed again before the refusal).
// The prefix names the tool's run; both profile mode and the --affected
// reads need a temp root outside the tree (#731), and the diff's own entry
// owns it: a caller needs no workspace namespace and no temp-root handling
// of its own.
public static class AffectedTempRoot
{
    // The temp root, or false when it lies inside the repository: the path
    // is set either way, so the caller can name it in its message.
    //
    // #1388: on the sandboxed platform the root is created under the
    // RESOLVED TMPDIR (RunTempDirectory, the #1379 shape of the lint's
    // check mode), so the host never reads the tree through a link: a TMPDIR
    // spelled through a link the repository holds (TMPDIR=<repo>/tmp with
    // tmp -> /var/tmp/x) resolves outside the tree, but sandboxed repository
    // code - the repository is a writable bind of the restore and the build
    // sandboxes - could swap the link for a directory holding a forged run
    // tree. Such a TMPDIR is refused besides: spelled at or under the
    // repository, or resolved through a link at or under it, by the
    // repository's spelling or its real path. A TMPDIR that is relative,
    // spelled with `.`/`..` or cannot be resolved is refused as well. Every
    // refusal of the TMPDIR throws BuildSandboxException (SY-SANDBOX, exit
    // 2) and leaves no directory behind. On a platform without the build
    // sandbox the root is created under the spelled TMPDIR as before, with
    // no new refusal: no sandbox binds the repository writable there.
    public static bool TryCreateOutside(string repository, string prefix, out string tempRoot)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (!BuildSandboxProbe.IsSupportedPlatform)
        {
            tempRoot = Directory.CreateTempSubdirectory(prefix).FullName;
            return KeepWhenOutside(tempRoot, repository);
        }

        string spelledTempDirectory = Path.GetTempPath();
        if (RunTempDirectory.Resolve(spelledTempDirectory, "the repository", Cite, out string resolvedTempDirectory, out IReadOnlyList<string> linkHops) is { } refusal)
        {
            throw new BuildSandboxException(refusal);
        }

        tempRoot = RunTempDirectory.CreateUnder(resolvedTempDirectory, prefix);
        if (!KeepWhenOutside(tempRoot, repository))
        {
            return false;
        }

        if (SpellingRefusal(spelledTempDirectory, linkHops, repository, tempRoot) is not { } spellingRefusal)
        {
            return true;
        }

        Delete(tempRoot);
        throw new BuildSandboxException(spellingRefusal);
    }

    private const string Cite = "decision 0009, #1388";

    // The temp root is kept only when it lies outside the repository's tree
    // (IsOutside); a root inside it is removed again.
    private static bool KeepWhenOutside(string tempRoot, string repository)
    {
        if (IsOutside(tempRoot, repository))
        {
            return true;
        }

        Delete(tempRoot);
        return false;
    }

    // The spelled TMPDIR, or a link its one resolution passed through
    // (`linkHops`, RunTempDirectory.Resolve - the same walk the root was
    // created under, never a second read), at or under the repository, by
    // the repository's spelling or its real path; null when neither is.
    // Called after IsOutside, so the repository resolves; one that stopped
    // resolving since is refused, fail closed.
    private static string? SpellingRefusal(string spelledTempDirectory, IReadOnlyList<string> linkHops, string repository, string tempRoot)
    {
        const string Hint = "set TMPDIR to a plain absolute directory outside the repository";
        if (PathHelper.ResolveFinal(repository) is not { Length: > 0 } realRepository)
        {
            return $"the repository {repository} cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know whether the repository, a writable sandbox bind, covers a link the temp root {tempRoot} is reached through, so it refuses the run; {Hint} ({Cite})";
        }

        if (RunTempDirectory.SpelledAtOrUnder(spelledTempDirectory, repository, realRepository))
        {
            return $"the temp directory {spelledTempDirectory} (TMPDIR) is spelled at or under the repository {repository}, which the restore and build sandboxes bind writable; a link on that spelling could be swapped from inside the sandbox for a forged run tree, so the gate refuses its temp root {tempRoot}; {Hint} ({Cite})";
        }

        return RunTempDirectory.LinkHopAtOrUnder(linkHops, repository, realRepository) is { } coveredHop
            ? $"the temp directory {spelledTempDirectory} (TMPDIR) resolves through the link {coveredHop}, which is or lies under the repository {repository}, a root the restore and build sandboxes bind writable; sandboxed repository code could repoint that link to a forged run tree, so the gate refuses its temp root {tempRoot}; {Hint} ({Cite})"
            : null;
    }

    // Whether a directory lies outside the repository's tree, by the
    // resolved paths: one that cannot be resolved is not outside
    // (fail-closed), and neither is the repository itself.
    public static bool IsOutside(string directory, string repository)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(repository);

        return !(PathHelper.ResolveFinal(directory) is not { } directoryResolved
            || PathHelper.ResolveFinal(repository) is not { } repositoryResolved
            || PathHelper.PathsEqual(directoryResolved, repositoryResolved)
            || PathHelper.IsUnder(directoryResolved, repositoryResolved));
    }

    // The sentence that names the cause of a refused temp root: the
    // directory goes under TMPDIR (resolved on the sandboxed platform,
    // spelled elsewhere, see TryCreateOutside), so the fix is there.
    public const string TmpdirHint = "set TMPDIR to a directory outside the repository";

    // The temp root goes away with the run that made it; a directory that
    // cannot be removed is left behind, never fatal.
    public static void Delete(string tempRoot)
    {
        try { Directory.Delete(tempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
