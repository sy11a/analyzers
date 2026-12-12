using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Check;

// #1379: the run's temp root (`sy11a-lint-<guid>` under the host TMPDIR,
// CheckCommand.CreateTempRoot) holds the gate's own run tree - the inject
// props, the policy copies, the house rules, the run-targets copy, the
// restore's throwaways and the build directory. Its files are bound
// read-only one by one, but the temp root itself is no mount point: when it
// equals or lies under a WRITABLE bind of the restore or the build sandbox
// (the repository, the build working directory, the packages root),
// repository code in the sandbox can rename the tree and plant a forged one
// at the same path, which the host gate and the later build sandbox then
// read (decision 0009, the TMPDIR amendment of 2026-10-29). Profile mode
// refuses a temp root inside the repository already (WorkspaceTempRoot);
// this is the check mode's refusal, over every writable root of the plans.
// The run directory and the throwaways are writable too, but they hang
// under the temp root by design, so they cannot contain it.
//
// Writable binds cover the SPELLED path, while the kernel opens the REAL
// one, so a link or `..` inside a writable root can be swapped from inside
// the sandbox (Opus security review of #1379, M1). Two defences follow:
// the temp root is created under the RESOLVED TMPDIR (ResolveTempDirectory),
// so the host never reads its run tree through a link; and every refusal
// below compares both the lexical full paths (`..` collapsed, links kept)
// and the real paths (AffectedTempRoot.IsOutside: links resolved), the
// spelled TMPDIR included. A path that cannot be resolved is refused, fail
// closed - a comparison that did not run is not a pass.
//
// A TMPDIR outside every writable root but also outside /tmp and the
// read-only $HOME (/var/tmp, say) is not refused by the comparisons here
// (#1417): the plans close this run's own tree there - a tmpfs of its own
// over the temp root and a pin of its identity around every sandbox
// (RunTreeClosure, SandboxRootPin). A concurrent run's tree there would
// still be writable from this run's sandboxes, so since #1422 the
// resolution itself (RunTempDirectory.Resolve) refuses such a TMPDIR.
internal static class RunTempRootPlacement
{
    // The writable roots a run's TMPDIR must stay out of, and the issue the
    // refusals cite: the Gate's RunTempDirectory words its own refusals
    // with them (#1388 moved the resolution there for profile mode).
    private const string OutsideWhat = "the repository, the build working directory and the packages root";
    private const string Cite = "decision 0009, #1379";
    private const string Hint = "set TMPDIR to a directory outside " + OutsideWhat;

    // The directory the run's temp root is created under: the host TMPDIR
    // (Path.GetTempPath()) with every link resolved, so the run tree and
    // Trust.RunTempRoot name its real location and no link in the spelling
    // - one that may sit inside a writable sandbox root and be repointed
    // from there - is read through again (RunTempDirectory.Resolve, with
    // its refusals of a relative, untrusted or unresolvable TMPDIR).
    // Returns the refusal, or null with the resolved directory set.
    internal static string? ResolveTempDirectory(string spelledTempDirectory, out string resolvedTempDirectory)
        => RunTempDirectory.Resolve(spelledTempDirectory, OutsideWhat, Cite, out resolvedTempDirectory);

    // The directory the run's temp root goes under, per platform
    // (RunTempDirectory.ForRun): the resolved TMPDIR on the sandboxed
    // platform, the spelled one as before #1379 elsewhere.
    internal static string? TempDirectoryForRun(string spelledTempDirectory, out string tempDirectory)
        => RunTempDirectory.ForRun(spelledTempDirectory, OutsideWhat, Cite, out tempDirectory);

    // The check command's early refusal, decided right after the temp root is
    // created and before anything is written into it: the repository and the
    // build working directory are known then (the packages root is not yet -
    // the trust roots resolve later, and RestoreHomeBinds.Prepare checks it
    // before the restore starts). Null on a platform without the build
    // sandbox (BuildSandboxProbe.IsSupportedPlatform): there the restore and
    // the build run unsandboxed with the user's full write access anyway
    // (decision 0009's stated platform gap), so the placement of the temp
    // root opens nothing that is not open already, and the run keeps today's
    // behaviour. The spelled TMPDIR defaults to the process's own
    // (Path.GetTempPath()).
    internal static string? CheckModeRefusal(string tempRoot, string repositoryRoot, string buildWorkingDirectory, string? spelledTempDirectory = null)
    {
        if (!BuildSandboxProbe.IsSupportedPlatform)
        {
            return null;
        }

        return Refusal(tempRoot, spelledTempDirectory ?? Path.GetTempPath(),
            [(repositoryRoot, "the repository"), (buildWorkingDirectory, "the build working directory")]);
    }

    // The restore's refusal (RestoreHomeBinds.Prepare, before the throwaway
    // tree is created and before any sandboxed step runs): the run's temp
    // root (TrustRoots.RunTempRoot, when the run has one), the temp root
    // the plan was handed (the graph read hands a directory under the run's
    // own) and the spelled TMPDIR against every writable root the restore
    // and the build plans bind that can lie outside the temp root - the
    // repository, the build working directory and the packages root. The
    // packages root counts on the same condition the restore plan binds it
    // writable on (BuildSandboxPlan.WritablePaths): outside `home` only.
    // Under $HOME the default root stays read-only, and a configured root
    // there is a writable home root that RestoreHomeBinds refuses with its
    // own message when it is or contains either temp root, or lies inside
    // the run's temp root (RequireNotOverTheRunTempRoot).
    //
    // For today's callers the second refusal (the handed temp root) is
    // redundant: the handed root is the run's temp root or a directory
    // under it, so a writable root over it is over the run's temp root as
    // well. It stays for a caller that hands a root of its own. An
    // unresolvable RunTempRoot is refused here first, before
    // RestoreHomeBinds compares any candidate against it.
    internal static string? RestoreRefusal(BuildRequest request, string tempRoot, string home, string? spelledTempDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<(string? Path, string What)> writableRoots =
        [
            (request.RepositoryRoot, "the repository"),
            (request.BuildWorkingDirectory, "the build working directory"),
        ];
        if (request.Trust.PackagesRoot is { Length: > 0 } packagesRoot && !BuildSandboxPlan.PathEqualsOrUnder(packagesRoot, home))
        {
            writableRoots.Add((packagesRoot, "the packages root"));
        }

        string spelled = spelledTempDirectory ?? request.Trust.RunTempDirectorySpelling ?? Path.GetTempPath();
        return (request.Trust.RunTempRoot is { Length: > 0 } runTempRoot ? Refusal(runTempRoot, spelled, writableRoots) : null)
            ?? Refusal(tempRoot, spelled, writableRoots);
    }

    // The one comparison both entries share: the first writable root the temp
    // root equals or lies under - by its lexical full path or by its real
    // path - or the spelled TMPDIR equals or lies under by its lexical full
    // path (against the root's spelling and its real path), or a link the
    // TMPDIR resolves through lies at or under, named with both paths. A
    // link on the way is a link the resolution read: inside a writable root,
    // sandboxed code could repoint it, and the next run's TMPDIR would land
    // on a forged tree even though neither end names the root. An empty
    // root (a failed trust's repository) covers nothing and is skipped.
    private static string? Refusal(string tempRoot, string spelledTempDirectory, IReadOnlyList<(string? Path, string What)> writableRoots)
    {
        if (PathHelper.ResolveFinal(tempRoot) is not { Length: > 0 })
        {
            return $"the run's temp root {tempRoot} cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know whether a writable sandbox bind covers its own run tree, so it refuses the run; {Hint} (decision 0009, #1379)";
        }

        List<string> linkHops = [];
        if (!string.IsNullOrEmpty(spelledTempDirectory) && PathHelper.ResolveFinalRecordingLinks(spelledTempDirectory, linkHops) is not { Length: > 0 })
        {
            return $"the temp directory {spelledTempDirectory} (TMPDIR) cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know whether a writable sandbox bind covers a link it resolves through, so it refuses the run; {Hint} (decision 0009, #1379)";
        }

        foreach ((string? root, string what) in writableRoots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            if (PathHelper.ResolveFinal(root) is not { Length: > 0 } realRoot)
            {
                return $"{what} {root} cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know whether that writable sandbox bind covers the run's temp root {tempRoot}, so it refuses the run; {Hint} (decision 0009, #1379)";
            }

            if (BuildSandboxPlan.PathEqualsOrUnder(tempRoot, root) || !AffectedTempRoot.IsOutside(tempRoot, root))
            {
                return $"the run's temp root {tempRoot} is or lies under {what} {root}, a root the restore or build sandbox may bind writable; sandboxed repository code could rename the gate's own run tree (the inject, the policy copies, the throwaways, the build directory) and plant a forged one at the same path; {Hint} (decision 0009, #1379)";
            }

            if (RunTempDirectory.SpelledAtOrUnder(spelledTempDirectory, root, realRoot))
            {
                return $"the temp directory {spelledTempDirectory} (TMPDIR) is spelled at or under {what} {root}, a root the restore or build sandbox may bind writable; a link on that spelling could be repointed from inside the sandbox to a forged run tree; {Hint} (decision 0009, #1379)";
            }

            if (RunTempDirectory.LinkHopAtOrUnder(linkHops, root, realRoot) is { } coveredHop)
            {
                return $"the temp directory {spelledTempDirectory} (TMPDIR) resolves through the link {coveredHop}, which is or lies under {what} {root}, a root the restore or build sandbox may bind writable; sandboxed repository code could repoint that link to a forged run tree; {Hint} (decision 0009, #1379)";
            }
        }

        return null;
    }
}
