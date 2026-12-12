namespace Sy11a.Gate;

// #1426, #1369 S3-1: the trust check of a packages root outside $HOME, one
// implementation for both tools that read one. sy11a-lint's restore writes
// that root and its build reads it (RestoreHomeBinds.CreateOutsidePackagesRoot,
// SY-TRUST); the arch tool's restore and load sandboxes read the host's
// root as NuGet's fallback folder (ToolHostPackagesRoot, SY-SANDBOX). In
// both, another local account that could make the root first, or rename
// and replace it under a parent it can write, or plant an entry in it,
// would seed packages the gate trusts: a false green. The root and its
// whole chain are held to the ownership rule (OwnedDirectoryChain: the
// root is the gate's account's own and no other account can write to it,
// every ancestor is the account's or root's and writable by another
// account only with the sticky bit), and an existing root's contents to
// the same rule (TrustedFind.ContentsOwnershipRefusal, ContentsRefusal
// below). Both callers skip a root under $HOME, as the lint always has
// (its sandboxes keep $HOME read-only).
internal static class HostPackagesRootTrust
{
    // Null when the root and its chain pass (and, with `walkContents`,
    // every entry below it); otherwise the refusal in the lint's #1426
    // words, naming the path at fault with the owner and mode found, and
    // the drain failure of the contents walk that caused it, if any. A
    // root the caller just made is empty: it passes `walkContents: false`.
    internal static (string Message, Exception? Failure)? Refusal(string packagesRoot, bool walkContents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagesRoot);
        (string? ownership, Exception? failure) = (OwnedDirectoryChain.Refusal(packagesRoot), null);
        if (ownership is null && walkContents)
        {
            (ownership, failure) = ContentsRefusal(packagesRoot);
        }

        if (ownership is null)
        {
            return null;
        }

        string message =
            $"the packages root {packagesRoot} outside $HOME cannot be trusted: {ownership}; another local account could have made it or could replace it, and seed the packages the gate trusts; use a root your account owns that no other account can write (chmod go-w), under parents that only your account or root own and that others can write only with the sticky bit (as /tmp, /var/tmp), or point NUGET_PACKAGES at a folder under $HOME (#1426)";
        return (message, failure);
    }

    // #1389, #1369 S3-1: the refusal of a packages root outside $HOME at or
    // under a root a sandbox of the plan binds writable (the repository,
    // the build working directory, the run directory): repository code
    // could swap or seed what the root holds. `through` says how the root
    // reaches it (its real path, or a link its resolution follows).
    internal static BuildSandboxException ThroughAWritableRoot(string packagesRoot, string through, string what, string root) =>
        new($"the packages root {packagesRoot} is spelled outside $HOME but {through}, which is or lies under {what} {root}, a root the restore sandbox binds writable; repository code in one restore attempt could swap it for a link into $HOME, and the next bind at that spelling would make the real home state writable; move the packages folder out of {what} (decision 0009, #1389)");

    // #1426, the review's MEDIUM: an existing root whose chain passes can
    // still hold entries another account owns or can write to (seeded
    // while the root was open, an archive extracted with its modes), and
    // the restore would trust those packages. The contents walk of the
    // sandbox's bound feeds (TrustedFind.ContentsOwnershipRefusal, the
    // trusted find without -L, stopping at the first hit) runs over the
    // root; the refusal names the entry with the owner and mode lstat
    // reads for it (the report only, the verdict is find's). Its cost is
    // one find process that lstats every entry of the root once per run
    // (a 35,000-entry packages folder took 0.4 s on the gate's host, cache
    // warm), small against the restore it guards, and it ends at the first
    // hit; a root the gate just made is empty and is not walked.
    private static (string? Reason, Exception? Failure) ContentsRefusal(string packagesRoot)
    {
        if (TrustedFind.ContentsOwnershipRefusal(packagesRoot, packagesRoot) is not { } finding)
        {
            return (null, null);
        }

        string facts = finding.Entry is { } entry ? OwnedDirectoryChain.OwnerAndMode(entry) : string.Empty;
        return (finding.Message + facts, finding.Failure);
    }
}
