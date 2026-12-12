using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// The sandbox plan for one gated build (decision 0009 "The sandbox", 0001
// R-084, 0006 R-112): which paths the build under check sees read-only and
// which stay writable. BuildSandboxArguments turns the two lists into bwrap
// binds; it binds the writable paths first and the read-only ones last, so a
// read-only path inside a writable one stays read-only, it deduplicates
// ordinally (first occurrence wins), and it fails closed — a listed
// read-only path that does not exist throws BuildSandboxException (the
// SY-SANDBOX exit-2 condition) instead of silently leaving a trusted root
// writable. This plan therefore must NOT filter by existence: a missing
// trusted root has to reach the sandbox builder and stop the run there.
//
// The restore runs its own sandbox too (ForRestore, decision 0009): restore
// executes repository code, and unsandboxed a background process it starts
// could outlive the restore and rewrite the tool's logger dll or the SDK's
// compiler while the sandboxed build runs — a read-only bind only protects
// against processes inside the sandbox, so the writer must sit inside one
// too. Amended (review 2026-10-28, #962): the real $HOME is READ-ONLY
// in the restore sandbox, always — until the amendment it stayed writable,
// so repository code in the restore could persist anywhere in it (shell rc
// files, ~/.config, the NuGet configuration, ~/.local/bin: #961's
// cross-run plant), and a writable real .dotnet, .nuget or
// .local/share/NuGet would be that same plant. What a restore may write
// goes to per-run throwaway directories under the run directory, deleted
// with the run; RestoreHomeBinds tests warmth per path, creates and seeds
// the throwaway directories and the empty mount points in the real $HOME
// before the sandbox starts, failing closed with SY-SANDBOX. So ForRestore
// is the For plan with the real $HOME read-only (first in the read-only
// list; BuildSandboxArguments mounts it before the writable stage, so a
// writable root under $HOME stays writable and the throwaway binds nest
// inside the read-only $HOME) and with the packages root writable when it
// lies OUTSIDE $HOME - and, since #1033, with the ONE CONFIGURED writable
// root under $HOME (the packages root, alone: TMPDIR never became a
// candidate - R1 refuses the candidacy, a writable TMPDIR would expose
// the gate's own run tree - and the warm http-cache covered by its own
// per-run private view instead (R2 amending ruling (b), since R2' the
// OVERLAY of the real cache, or the EMPTY fallback throwaway where the
// bwrap predates the overlay or fails its setup probe)) writable at its
// own path,
// the same nesting: a configured root is working cache the restore
// populates - repopulated and hash-checked per the closure rules - not
// the executed home state the three throwaway paths cover. Every
// candidacy is refusal-guarded at plan time (RestoreHomeBinds, R1/R3): a
// root that equals or contains a throwaway path, the throwaway root, the
// run's temp root, the repository or any read-only path of this plan, or
// that is, contains or lies under ~/.local/bin, ~/.local/share/systemd,
// ~/.config or ~/.ssh, fails closed with SY-SANDBOX naming the reason.
// The SDK, the
// tool directory and the
// profile-policy copies stay read-only, and the repository, the build
// working directory and the run directory stay writable. A writable root
// that EQUALS $HOME or contains it is refused instead (M-1): its later
// --bind at the same or a shallower path would cover the read-only $HOME
// and make all of it writable - the plant channel the amendment closes -
// so only roots strictly below a read-only $HOME ever mount. Every
// read-only destination under $HOME is link-checked (M-2), and one under
// a throwaway must have been materialized by the seed (m-6), or bwrap
// would fail at mount time and surface as SY-BUILD instead of this
// plan's named SY-SANDBOX. Each of these refusals names the SANDBOX
// that throws it - the restore's or the build's, the M-1 shape (#1070) -
// so a refusal raised by the build plan never speaks for the restore. The
// post-restore hash check of the packages
// folder stays the second layer, at the run's EFFECTIVE packages root
// when the .nuget throwaway covers it (M-3, TrustRoots).
// The BUILD plan (For) carries the same RestoreHome (#962, M-3): when its
// .nuget throwaway covers the packages root, the build binds the
// throwaway at $HOME/.nuget read-only (the build loads its analyzers from
// the packages the restore wrote into it) instead of the real, empty
// root. The covering case adds ONE more
// read-only path (#962, the Opus final round): the throwaway root
// (<tempRoot>/restore-home), as an identity bind - source and destination
// the same path. The echo closes the throwaway at its $HOME/.nuget
// spelling only; through --dev-bind / / the SOURCE spelling
// (<tempRoot>/restore-home/.nuget, and the sibling throwaway sources)
// stays writable at its own path - the same inodes the echo serves, and
// in local-ci the temp root is not under /tmp, so the closed /tmp tmpfs
// does not hide it. A repository target that runs before Csc could then
// swap the policy analyzer DLLs through the source spelling and restore
// them after the build, past the post-restore closure check; the identity
// bind of the whole root (not the .nuget source alone - a link the
// restore planted in the .nuget tree whose target is a sibling throwaway
// source would reopen the same swap) closes every spelling the run
// created. The restore plan keeps its writable throwaway binds - the
// restore is the step that populates them; only the build's view closes.
//
// Amended (review 2026-10-29, #1023): the BUILD plan binds the real
// $HOME read-only, always - no throwaways, no writable home roots. The
// measurement (lab-1023, this host, 2026-10-29, SDK 10.0.113): a warm
// `dotnet build --no-restore` needs NOTHING under $HOME writable - eight
// read-only-$HOME bwrap runs, +/- MSBUILDNOINPROCNODE and +/- shared
// compilation, all exited 0 with an empty stderr and nothing written under
// the read-only home; the few writes the writable control showed (the SDK
// workload-advertising cache and its sentinel, one compiler-server
// shared-memory file) fall back to TMPDIR when the home is read-only, and
// the build's TMPDIR is the sandbox's own private /tmp (which already sets
// XDG_RUNTIME_DIR=/tmp). .nuget and .local/share/NuGet were never touched
// by any build, and the packages root is read-only-visible only. What the
// bind closes is the build-side twin of #961's cross-run plant: repository
// code inside the build sandbox could write ~/.local/bin/bwrap or a shell
// rc, and every later gate run would start them. Every rule here is the
// restore amendment's (2026-10-28, #962), reused: the bind mounts in the
// same early FIRST slot (BuildSandboxArguments, before the writable stage,
// so nothing later can shadow it), a writable root of the build that
// equals or contains $HOME is refused at plan time (M-1), and every
// read-only destination under $HOME is link-checked (M-2). Every refusal
// the shared checks raise names the sandbox that throws it, so the
// build's says the build sandbox and not the restore's (#1070). The
// restore plan is unchanged.
//
// Amended (review 2026-11-02, #1070): the BUILD sandbox gets the
// RESTORE's warm HTTP-cache cover - and nothing else of the restore's
// throwaway machinery. The build's dotnet invocation does an IMPLICIT
// restore, and NuGet's vulnerability-index refresh writes
// $HOME/.local/share/NuGet/http-cache; under the build's read-only $HOME
// that write is refused (EROFS), the restore exits 1 and the gate retries
// it - the same failure #1033 measured for the restore, in the profile
// configuration. So the warm http-cache alone gets the per-run private
// view the restore mounts: the OVERLAY of the real cache (bwrap >= 0.11.0
// and an overlay mount that works) or, failing that, the EMPTY,
// unseeded throwaway (NuGet re-downloads; nothing is copied either way).
// It is the RESTORE's rule, reused verbatim: the shape is decided ONCE
// per run (RestoreHomeBinds.PrepareWarmHttpCache) and BOTH sandboxes
// mount that one decision (BuildSandboxArguments' throwaway stage) - the
// build never picks a shape of its own, and the rule is not written a
// second time. The measured facts stay: .dotnet and .nuget are read-only
// to the build (lab-1023 measured a build writing neither), the read-only
// $HOME bind stays, and so do the delta round's working-directory
// refusal and the covering-entry skip. What the build gets is the WARM
// cache's cover: on a COLD host the restore's own shape stands (the whole
// .local/share/NuGet path is one of the three throwaways, and the cache
// inside it is writable there), and the build's view of the cache is the
// read-only real one.
//
// Amended (N13 item 6, decision 0009's #1043 follow-up): the BUILD
// sandbox mounts NO http-cache cover at all. The build's NuGet writes its
// http-cache where NUGET_HTTP_CACHE_PATH names it, and the build's
// invocation names the run's own directory: an EMPTY per-run directory
// inside the run's temp directory, which the build runner creates before
// the child starts (BuildRunner). The run's temp directory is the gate's
// own fresh tree - writable in the build sandbox and gone with the run -
// so the build reads and writes the run's cache, never the real $HOME's,
// and the build of a run downloads the cache's entries into it. The
// RESTORE keeps its cover (its own shape, the restore's one decision);
// the build's reduced home drops it (ReduceHomeForBuild), so the argument
// builder emits no http-cache entry for the build and the real cache
// stays visible read-only through the read-only $HOME bind.
//
// Read-only, in this order:
//   0. The real $HOME, FIRST — in the restore since #962, in the BUILD
//      plan since #1023 (always, the same early slot): everything else
//      under $HOME, ~/.local/bin included, is read-only. In the restore
//      the three non-warm paths get writable throwaway binds instead,
//      which BuildSandboxArguments mounts inside this read-only $HOME;
//      the build binds no writable home path at all (#1023) - and since
//      N13 item 6 no http-cache cover either (the build's NuGet writes
//      its cache into the run's own directory, the paragraph above names).
//   1. Trust.PackagesRoot — the global packages folder (0001). For the
//      build (For) the restore has already written it, inside its own
//      sandbox (ForRestore leaves the folder writable when it lies outside
//      the read-only $HOME — #962, see the ForRestore paragraph above —
//      and when it does not, a warm host has every package already and a
//      partial host's restore wrote into the throwaway), so the sandboxed
//      build only needs the folder read-only; the bind closes the
//      swap-and-restore race on the analyzer DLLs, and the post-restore
//      hash check stays as the second layer. ForRestore omits this bind.
//   2. Trust.NetCoreRoot — the audited SDK (0001); the same bind takes the
//      compiler (csc and the compiler server) out of the build's reach.
//   3. AppContext.BaseDirectory — the tool's own directory, which holds the
//      logger dll, sy11a-lint.targets and sy11a.inject.targets. Bound
//      read-only so the build cannot rewrite the very hooks the gate loads.
//      EXCEPT under --self-policy: there the tool is this repository's own
//      build output, which the build under check rewrites — self-policy is
//      this repository only, whose in-tree files are trusted by design
//      (0001 --self-policy) — so binding the directory read-only would break
//      the build that produces it.
//   4. DirectoryName(Request.TargetsPath) — the directory of the lint
//      targets file the child build imports. #498 moved that file to a
//      per-run copy in <tempRoot>/tool, a sibling of the run dir, so it
//      lies under the closed /tmp tmpfs and the build would fail without
//      the bind (MSB4019); read-only, so the build cannot rewrite what the
//      gate imports. Skipped when already visible through a known root:
//      under --self-policy the targets live in the repository's own bin
//      folder (a writable root), and before #498 they sit in the tool
//      directory (item 3) — the duplicate is fine (BuildSandboxArguments
//      deduplicates ordinally). Next to it, the target's own directory (the
//      target itself when it is a directory) is bound read-only in both
//      plans. In affected mode the target is the selection the gate wrote
//      into `<base>/artifacts/sy11a-lint/<run-id>` (#499), which now lies
//      inside the repository, a writable root of both plans; when the request
//      carries a SelectionHash the bind is added unconditionally, so the
//      restore (it runs repository code) cannot rewrite the selection, and it
//      is added after the writable roots so the narrower bind wins. Without a
//      selection hash — --full and --changed build a repository file the gate
//      never wrote — the known-root filter skips it, as it did before #499.
//   5. Profile mode only (Policy is not null, 0006 R-112): every verified
//      policy copy (Policy.Packages[i].PackageDirectory, the copies the
//      inject loads so a DLL swap in the global packages folder cannot
//      profile-mode fail open), the directory of the demoted globalconfig
//      copy, the directory of the demoted test-projects config copy, the
//      house-rules directory (the directory of the BannedSymbols.txt copy),
//      and the inject files themselves (InjectFile, InjectGlobalConfigPath),
//      and <tempRoot>/profile/, which is ALWAYS bound read-only in profile
//      mode (the inject writer always creates it, so the build can neither
//      change the profile overlay nor create one when no profile is named).
//   6. Request.SandboxReadOnlyBinds (decision 0009): the effective NuGet
//      config chain - every config file `dotnet nuget config paths` reports
//      plus every local folder feed and fallback folder those files name -
//      resolved on the host by NuGetConfigBinds BEFORE the sandbox starts,
//      joined by the walked-up build files (AncestorBuildFiles) that would
//      sit under the tmpfs mounts. The restore and the build run under bwrap
//      with a closed `--tmpfs /tmp`, so a chain under /tmp would be invisible
//      and the sandboxed restore would silently lose sources (the policy
//      package would never reach the build). Entries equal to or under a
//      writable root of the plan, or equal to or under the packages root,
//      are already visible and are skipped (ReadOnlyPaths) - with ONE
//      exception: an entry EQUAL to the build working directory is NOT
//      visible read-only (the working directory is bound writable by both
//      plans, so that writable bind shadows the read-only one), so such an
//      entry stays in the list and the working-directory guard refuses the
//      working directory that equals it (#1070's delta round). The list
//      otherwise contains only paths that exist on the host (a missing
//      read-only bind would fail the sandbox in BuildSandboxArguments). Null
//      on the platforms without sandbox support (nothing hides the NuGet
//      chain there); a resolution failure is the SY-SANDBOX fail-closed path
//      in CheckPipeline, before any plan is built.
//   7. Request.Workspace (#1447): the profile workspace, by its real path,
//      in both plans (ProfileWorkspaceBind, through RunTreeClosure): it
//      holds gate.json, the manifest and the verdicts a later run judges
//      by, and the host writes the reports there after the sandbox. No bind
//      under the read-only $HOME or the closed /tmp and /run; pinned
//      by its spelling wherever it lies; a workspace that is or contains a
//      writable root of the plan (the repository, the build working
//      directory, the run directory, the packages root, the temp root) or
//      the real $HOME is refused. Null outside profile mode.
//
// The network (#1437): the build's is unshared. The build runs
// `--no-restore` and needs none, and a network namespace of its own closes
// the host's abstract unix sockets - the X server (peer-uid auth, XTEST),
// the session manager's ICE socket and the rest - which no tmpfs hides; a
// build that fetches at build time now fails closed. The restore fetches
// from NuGet, so it gets a network namespace of its own instead (#1438
// part b, ForRestore sets BuildSandbox.OwnNetwork): setpriv, unshare and pasta -
// the decision's resolved, trusted, probed paths - in front of bwrap, a
// user-mode network stack with no host listener and no abstract socket of
// the host reachable, and a resolv.conf the plan writes into the run
// directory naming pasta's DNS forwarder. The graph read runs under the
// restore's plan (SandboxedGraphRead) but drops that network again
// (#1438): it runs no -restore and fetches nothing, so it gets none.
//
// Writable, in this order: for the restore (ForRestore) the packages
// folder first — but only when it lies OUTSIDE the read-only $HOME (#962);
// the restore is the step that writes it, and a packages root under $HOME
// that one of the three throwaway paths covers (the default
// ~/.nuget/packages) is never made writable: warm it stays
// read-only through the $HOME bind, and a restore that must write an
// absent package into it fails like any build that writes a read-only
// root (R-026: retried once, then exit 2, the cause named in the report) —
// the consumer warms the real cache outside the gate; cold or partial, the
// throwaway bind at $HOME/.nuget covers it. A CONFIGURED packages root
// under $HOME outside those three paths is working cache, not home state
// (#1033): it is writable at its own path - the ONE configured root, for
// TMPDIR is no candidate (R1: a writable TMPDIR under $HOME would hold
// the gate's own run tree, exposed to rename attacks from sandboxed
// repository code). The WARM .local path's http-cache child is NOT a
// writable root since R2 (amended by R2'): a warm
// .local/share/NuGet gets no throwaway of the three, so the http-cache
// directory gets its own per-run private view - the R2' OVERLAY of the
// real cache (`--overlay-src`/`--tmp-overlay`: the read-only lower
// layer, writes to an invisible tmpfs that dies with the sandbox,
// nothing copied), or on an older bwrap / a failed overlay probe the
// EMPTY, unseeded throwaway bind - the vulnerability refresh has a
// writable place whose writes
// die with the run, while a real writable bind would persist unhashed
// content later restores read - and a cold one's http-cache is writable
// inside the throwaway that covers the whole path. That per-run private
// view is the ONE writable home state the BUILD sandbox mounts too
// (#1070: the build's dotnet invocation does an implicit restore, and
// the vulnerability refresh writes through the cache - the same cover,
// the same shape, decided once per run). Then for both plans the
// repository (its obj/ and bin/ stay writable), the build's working
// directory, and the run directory (the SARIF and the logger's record must
// stay writable even when they lie under /tmp, which the sandbox covers
// with a closed tmpfs), and the restore plan appends its configured
// writable root under $HOME last (RestoreHome.WritableHomeRoots, already
// refusal-guarded and coverage-filtered by RestoreHomeBinds). A build that
// tries to write a
// read-only root fails like any build (0009 "Failure"), and the report
// names the read-only roots, so the cause is visible.
//
// The build's working directory - the process cwd, captured verbatim
// before the target resolution (CliTargetRoot.ResolveEntryAsync) - is
// additionally REFUSED at plan time when it lies at or inside a
// read-only root of the plan, or at or inside the packages root the
// lists legitimately omit, while it lies OUTSIDE the repository
// (#1070's delta round, WritablePaths ->
// RequireWorkingDirectoryOutsideReadOnlyRoots): its writable --bind
// would sit inside a subtree the plan protects read-only, the argument
// builder's #1070 skip would then drop the covering bind inside the
// read-only $HOME (outside it the builder throws), and the trusted
// folder would be writable through the working directory - silently,
// the build keeps working. A working directory inside the repository,
// or outside every read-only root, stays legitimate. The EQUALITY case
// counts as well: a read-only root that IS the working directory (a
// NuGet chain entry that names it) is not visible read-only - the
// working directory's own writable bind shadows it - so the known-root
// filter keeps such an entry in the plan's read-only list and the guard
// refuses the working directory that equals it.
internal static class BuildSandboxPlan
{
    // The build plan with the NuGet config chain resolved first (decision
    // 0009): NuGetConfigBinds.ResolveAsync runs on the host BEFORE the
    // sandbox starts, because the restore and the build run under bwrap with
    // a closed `--tmpfs /tmp` and a chain under it would be invisible to
    // them. NuGet resolves its config chain from the project's directory,
    // not from the lint process's cwd, so it is resolved for the target's
    // directory (the target itself when it is a directory) FIRST and for the
    // build working directory second; a null target directory, or one equal
    // to the build working directory, needs only the one resolution. The
    // resolved chain comes back (joined by the walked-up build files) so the
    // caller can stamp it on the request
    // (request.SandboxReadOnlyBinds) and the restore plan (ForRestore) binds
    // it read-only too. `bubblewrapPath` is the bwrap full path the sandbox
    // decision resolved once before any repository code runs (#951); both
    // plans carry it on the BuildSandbox value they return, so every start
    // — the probe, the restore, the build — runs that one path. A failing
    // resolution (the trusted dotnet could not
    // report the chain) is translated into the BuildSandboxException the
    // check pipeline maps to the SY-SANDBOX exit-2 condition - fail closed,
    // before any build runs, like every other sandbox-setup failure.
    public static async Task<(BuildSandbox Sandbox, IReadOnlyList<string> ExtraBinds)> ForWithNuGetChainAsync(BuildRequest request, string runDir, string bubblewrapPath, CancellationToken cancellationToken)
    {
        string? targetDirectory = Directory.Exists(request.Target)
            ? request.Target
            : Path.GetDirectoryName(request.Target);
        List<string> merged = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        try
        {
            if (!string.IsNullOrEmpty(targetDirectory)
                && !string.Equals(Canonical(targetDirectory), Canonical(request.BuildWorkingDirectory), StringComparison.Ordinal))
            {
                AddUnseen(await NuGetConfigBinds.ResolveAsync(request.DotnetPath, targetDirectory, cancellationToken).ConfigureAwait(false), seen, merged);
            }

            AddUnseen(await NuGetConfigBinds.ResolveAsync(request.DotnetPath, request.BuildWorkingDirectory, cancellationToken).ConfigureAwait(false), seen, merged);
        }
        catch (TrustFailureException ex)
        {
            throw new BuildSandboxException("the NuGet config chain could not be resolved for the sandbox: " + ex.Message + " (decision 0009)", ex);
        }

        // The walked-up build inputs the closed tmpfs would hide (decision
        // 0009, AncestorBuildFiles) join the resolved chain: NuGet entries
        // first, then the ancestor files, deduplicated ordinally with the
        // first occurrence winning (a walked-up file the chain already
        // contains is not bound twice). The walk starts at the target's own
        // directory (the target itself when it is a directory) and at the two
        // writable roots; a file above those and under a tmpfs mount is one
        // the sandboxed restore and build would silently lose otherwise.
        List<string> startDirectories = [request.RepositoryRoot, request.BuildWorkingDirectory];
        if (!string.IsNullOrEmpty(targetDirectory))
        {
            startDirectories.Insert(0, targetDirectory);
        }

        AddUnseen(AncestorBuildFiles.Collect(startDirectories), seen, merged);

        // The combined list goes through SandboxBindValidator before it is
        // stamped on the request: the NuGet chain is partly
        // repository-controlled (a NuGet.config "local feed" can name a host
        // socket directory under a tmpfs mount), and binding such a path
        // would re-expose host Unix sockets to the sandboxed build (see the
        // SandboxBindValidator header). A BuildSandboxException from it
        // propagates as it is — the SY-SANDBOX fail-closed path.
        // Only the entries the plan would actually re-bind are validated
        // (#486): one already visible through a writable root of the plan
        // (IsExtraBindCovered - an in-repository feed under /tmp, say) is
        // never bound, so a socket inside it is no reason to refuse the run.
        // Everything that IS bound still passes the validator, fail closed.
        IReadOnlyList<string> extraBinds = SandboxBindValidator.Validate([.. merged.Where(bind => !IsExtraBindCovered(bind, request, runDir))]);
        BuildSandbox sandbox = For(request with { SandboxReadOnlyBinds = extraBinds }, runDir, bubblewrapPath);
        return (sandbox, extraBinds);
    }

    // First-occurrence-wins ordinal dedup into `merged`: a path already seen
    // (an earlier chain entry or walked-up file) is not added again.
    private static void AddUnseen(IEnumerable<string> paths, HashSet<string> seen, List<string> merged) =>
        FirstWinsPaths.AddAll(paths, seen, merged);

    // `bubblewrapPath` (#951) is stamped on the returned value unchanged:
    // the path the sandbox decision resolved once, the one path every
    // sandboxed start runs. `home` (#962, M-3) is the RestoreHome the run
    // prepared for the restore; it changes the plan only when its .nuget
    // throwaway covers the run's packages root: the real root - empty of
    // the run's packages by construction - is then not bound at all
    // (BuildSandboxArguments fails closed on a missing read-only root),
    // and the throwaway is mounted read-only at the real $HOME/.nuget
    // path instead (BuildSandbox.ReadOnlyThrowawayBinds), so the build
    // loads its analyzers from the packages the restore wrote. The
    // covering case also adds the throwaway root to the read-only list,
    // as an identity bind (see the class comment, #962's Opus final
    // round): the echo alone leaves the throwaway's SOURCE spelling
    // writable at its own path, and a build-time target could swap the
    // analyzer DLLs through it, past the post-restore closure check.
    // Since #1023 a non-null `home` also puts the real $HOME FIRST in the
    // read-only list - the restore amendment's own early slot, before the
    // writable stage, so nothing later can shadow it - and runs the
    // restore plan's two guards over the build's lists: a writable root
    // of the build (the repository, the build working directory, the run
    // directory) that equals or contains $HOME is refused (M-1), and
    // every read-only destination under $HOME - the packages root of the
    // default ~/.nuget layout, an SDK under ~/.dotnet, a NuGet chain
    // entry, the covering case's echo destination and throwaway root -
    // is link-checked (M-2). The soundness pass (M-2 and m-6) runs against
    // the home the build MOUNTS (BuildPlanMountedHome) - the reduced home
    // plus the covering throwaway - not the run's full one, whose other
    // throwaways the build never mounts, so their refusals would be an
    // over-refusal with a false reason (#1070). The warm http-cache's
    // cover is not an exception any more: since N13 item 6 the build
    // mounts NO cover (the build's NuGet writes its http-cache into the
    // run's own directory, named by NUGET_HTTP_CACHE_PATH), so its two
    // rules judge the restore's list alone. Every one of these refusals
    // names the sandbox that throws it, so the build's names the build
    // sandbox and never the restore's (M-1's shape, #1070). The value the
    // plan returns carries home
    // REDUCED to that read-only bind (BuildPlanHome): no writable
    // throwaway of the three $HOME paths, no writable home roots - the
    // measured build needs none (see the class comment) - and no
    // http-cache cover either (N13 item 6). A null `home`
    // (the probe, the pre-#962 callers, and the plan the sandbox decision
    // builds before the $HOME is prepared) keeps the pre-#1023 plan
    // exactly: the real packages root bound read-only, no $HOME bind of
    // its own.
    public static BuildSandbox For(BuildRequest request, string runDir, string bubblewrapPath, RestoreHome? home = null)
    {
        ThrowawayBind? covering = home?.PackagesThrowaway;
        if (home is { } buildHome && covering is { } packagesEcho)
        {
            // M-2 for the echo (#1023): the effective packages root's
            // $HOME/.nuget spelling is a read-only destination under $HOME
            // like any other, so it passes the same component link walk
            // the restore amendment's RequireHomePathsSound applies to the
            // plan's list - the same helper, reused. The echo itself is
            // not on that list (it mounts in its own stage), so it carries
            // its own walk here. The refusal names the build sandbox, the
            // one that throws it (#1070).
            SandboxBindValidator.ValidateHomeReadOnlyPath(packagesEcho.Destination, buildHome.Home, BuildSandboxSubject);
        }

        List<string> readOnlyPaths = [.. ReadOnlyPaths(request, runDir, includePackagesRoot: covering is null, BuildPlanMountedHome(home), BuildSandboxSubject, HomeBindSubject)];
        AddThrowawayRootIdentityBind(readOnlyPaths, home);
        (IReadOnlyList<string> writablePaths, IReadOnlyList<string>? closedRoots, IReadOnlyList<SandboxRootPin>? pins) = WritableAndClosedRoots(request, runDir, restore: false, home, BuildSandboxSubject, readOnlyPaths);
        return new BuildSandbox(
            readOnlyPaths,
            writablePaths,
            bubblewrapPath,
            BuildPlanHome(home),
            ReadOnlyThrowawayBinds: covering is null ? null : [covering],
            ClosedRoots: closedRoots,
            PinnedRoots: pins,
            GateStores: GateStores(request, runDir, BuildPlanMountedHome(home)));
    }

    // The subject the build plan's $HOME bind carries in the guarded-add
    // refusals (#1023): the same early slot the restore binds, named for
    // the plan that binds it.
    private const string HomeBindSubject = "the real $HOME (build)";

    // The subject the refusals name: the SANDBOX that throws it. The
    // restore's call sites say restore, the build's say build - the same
    // shape as the $HOME bind subject above (the message names the plan
    // it refuses for), because since #1023 the build plan refuses its own
    // writable roots the same way and the shared wording must not tell
    // the operator that the RESTORE sandbox is the one that cannot keep
    // $HOME read-only. Since #1070 the same subject names the plan in the
    // read-only soundness refusals (M-2, m-6 and the http-cache overlay
    // and fallback): the build plan runs RequireHomePathsSound over its
    // own read-only list, so its refusal must not speak for the restore
    // either. The restore's wording stays byte-identical.
    private const string RestoreSandboxSubject = "the restore sandbox";
    private const string BuildSandboxSubject = "the build sandbox";

    // The run's $HOME plan reduced to what the BUILD sandbox carries
    // (#1023): the real $HOME, read-only, and NONE of the restore's
    // writable home state - no throwaway binds of the three paths, no
    // configured writable home roots. The shared argument builder mounts
    // exactly that writable state off this value, so the reduction is what
    // keeps the build's $HOME read-only all by itself; the M-3 echo rides
    // ReadOnlyThrowawayBinds separately, and the identity fields (the
    // covering throwaway, the effective root spelling, the throwaway
    // root) ride along inert, the run's bookkeeping unchanged.
    //
    // The warm http-cache's per-run cover does NOT ride along any more
    // (N13 item 6, decision 0009's #1043 follow-up): the build's NuGet
    // writes its http-cache into the run's own directory, which the
    // build's invocation names through NUGET_HTTP_CACHE_PATH (the build
    // runner creates it, empty, inside the run's temp directory - the
    // run's tree, writable in the build sandbox and gone with the run).
    // So the build mounts no overlay of the real cache and no empty
    // fallback throwaway: the real cache stays visible read-only through
    // the read-only $HOME bind, and nothing the build writes into it
    // survives the run. The RESTORE keeps the cover - its own shape, the
    // restore's one decision (RestoreHomeBinds.PrepareWarmHttpCache).
    private static RestoreHome? BuildPlanHome(RestoreHome? home) => ReduceHomeForBuild(home, []);

    // The home the build's soundness pass judges against (#1070): the same
    // reduction plus the covering .nuget throwaway as its ONLY throwaway
    // bind, because that one is what the build actually mounts - read-only
    // at its $HOME/.nuget spelling (ReadOnlyThrowawayBinds). The restore's
    // soundness pass judges the FULL run home; the build's must not, or it
    // would refuse paths the build does not mount from a throwaway at all
    // (the read-only $HOME shows them as they are) with a reason -
    // "cannot mount it" - that is false for the build. The warm
    // http-cache's cover is not one of those either: since N13 item 6 the
    // build mounts NO cover (the build's NuGet writes into the run's own
    // directory), so its two rules - the overlay's lower layer must hold
    // a read-only path under it, the EMPTY fallback throwaway can hold
    // none - judge the restore's list alone, through the same helpers and
    // with the restore's own wording.
    private static RestoreHome? BuildPlanMountedHome(RestoreHome? home) =>
        ReduceHomeForBuild(home, home?.PackagesThrowaway is { } covering ? [covering] : []);

    // The reduction both build-plan homes share (see BuildPlanHome): the
    // three paths' throwaway binds and the writable home roots go (the
    // measured build writes neither), and so does the warm http-cache's
    // per-run cover (N13 item 6: the build's NuGet writes its http-cache
    // into the run's own directory, named by NUGET_HTTP_CACHE_PATH, so the
    // build mounts no overlay of the real cache and no empty fallback
    // throwaway - the restore keeps both).
    private static RestoreHome? ReduceHomeForBuild(RestoreHome? home, IReadOnlyList<ThrowawayBind> throwawayBinds)
    {
        if (home is null)
        {
            return null;
        }

        return home with
        {
            ThrowawayBinds = throwawayBinds,
            WritableHomeRoots = [],
            HttpCacheThrowaway = null,
            HttpCacheOverlay = null,
        };
    }

    // The identity --ro-bind of the throwaway root in the BUILD plan
    // (#962, the Opus final round; see the class comment for the threat):
    // a no-op unless the run's .nuget throwaway covers the packages root -
    // the warm case, the probe and the pre-#962 callers bind nothing
    // extra. A covering throwaway without its root is the fail-closed
    // BuildSandboxException, never a silently unprotected build: the root
    // is what closes the throwaway's source spelling, and only a
    // hand-built RestoreHome can carry the one without the other. The
    // bind is guarded like every other read-only bind
    // (RequireNotAMountRoot), and the restore plan never sees it - its
    // throwaway binds stay writable, because the restore populates them.
    // Since #1023 the bind also passes the read-only-destination link
    // walk (M-2) when its destination lies under $HOME: it is appended
    // AFTER the list's own RequireHomePathsSound run, so it carries its
    // own - the same helper that walk uses, reused. The refusal names the
    // build sandbox, the one that throws it (#1070).
    private static void AddThrowawayRootIdentityBind(List<string> paths, RestoreHome? home)
    {
        if (home?.PackagesThrowaway is null)
        {
            return;
        }

        if (home.ThrowawayRoot is not { } throwawayRoot)
        {
            throw new BuildSandboxException(
                "the restore-home plan carries the covering packages throwaway without the throwaway root; the build sandbox cannot close the throwaway's source spelling (decision 0009, #962)");
        }

        AddBindGuarded(paths, throwawayRoot, "the restore-home throwaway root");
        if (home is not { } plan || !PathEqualsOrUnder(throwawayRoot, plan.Home))
        {
            return;
        }

        SandboxBindValidator.ValidateHomeReadOnlyPath(throwawayRoot, plan.Home, BuildSandboxSubject);
    }

    // The restore's plan: the For lists plus the real $HOME read-only and
    // the throwaway binds (decision 0009 as amended 2026-10-28, #962 — see
    // the class comment), with the packages root left out of the writable
    // list when it lies under that read-only $HOME, carrying the same
    // resolved bwrap path (#951). `home` is what RestoreHomeBinds.Prepare
    // returned: the warm tests have run, the throwaway directories are
    // seeded and the empty mount points exist in the real $HOME. The null
    // default keeps the pre-#962 callers compiling; production
    // (BuildSandboxStage) always passes it — the restore's $HOME is
    // read-only, always. `network` is the sandbox decision's setpriv, unshare and
    // pasta (#1438 part b): the plan writes `<runDir>/resolv.conf` (the
    // run directory is the gate's own; the file is written after every
    // refusal of the lists, before the sandbox starts) and the restore
    // runs in pasta's network namespace, never the host's.
    public static BuildSandbox ForRestore(BuildRequest request, string runDir, string bubblewrapPath, RestoreNetworkPrograms network, RestoreHome? home = null)
    {
        ArgumentNullException.ThrowIfNull(network);
        // The list is hoisted so the working-directory guard below
        // (#1070's delta round) judges the very list this plan binds -
        // the restore's, without the packages root the restore never
        // binds read-only (the guard carries that root on its own axis).
        // #1506: the list carries the absent gate ids' placeholders
        // (ReadOnlyPaths); they are created only after every refusal.
        List<string> readOnlyPaths = [.. ReadOnlyPaths(request, runDir, includePackagesRoot: false, home, RestoreSandboxSubject)];
        (IReadOnlyList<string> writablePaths, IReadOnlyList<string>? closedRoots, IReadOnlyList<SandboxRootPin>? pins) = WritableAndClosedRoots(request, runDir, restore: true, home, RestoreSandboxSubject, readOnlyPaths);
        RequireRunDirectory(runDir);
        RestoreNetwork ownNetwork = RestoreNetwork.Prepare(network, runDir);
        GateToolDirectories.CreatePlaceholders(PlaceholderEntries(request, readOnlyPaths), RestoreSandboxSubject);
        return new BuildSandbox(
            readOnlyPaths,
            writablePaths,
            bubblewrapPath,
            home,
            ClosedRoots: closedRoots,
            PinnedRoots: pins,
            OwnNetwork: ownNetwork,
            GateStores: GateStores(request, runDir, home));
    }

    // The restore's run directory, created before its resolv.conf is
    // written into it (#1438 part b). It is the directory the restore runs
    // in (BuildRunner.RestoreAsync creates the same one before the child
    // starts; the plan now needs it one step earlier): the build's
    // per-attempt directory under the run's temp root, or the graph read's
    // own run directory, both the gate's fresh trees - never a directory
    // the plan did not name. Created after every refusal of the lists and
    // the pins, so a refused plan creates nothing. A temp root that cannot
    // hold it is the plan's BuildSandboxException (SY-SANDBOX), not an
    // unhandled IOException.
    private static void RequireRunDirectory(string runDir)
    {
        try
        {
            _ = Directory.CreateDirectory(runDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(
                $"the restore sandbox's run directory {runDir} cannot be created: {ex.Message}; the restore does not run without its own network (decision 0009, #1438)", ex);
        }
    }

    // The writable roots of one plan (WritablePaths, after the read-only
    // list it judges), then, #1417, the open run temp root closed and the
    // run tree's roots pinned, with the profile workspace's pin (#1447),
    // after every refusal above (RunTreeClosure).
    private static (IReadOnlyList<string> Writable, IReadOnlyList<string>? ClosedRoots, IReadOnlyList<SandboxRootPin>? Pins) WritableAndClosedRoots(BuildRequest request, string runDir, bool restore, RestoreHome? home, string sandboxSubject, IReadOnlyList<string> readOnlyPaths)
    {
        IReadOnlyList<string> writablePaths = WritablePaths(request, runDir, restore, home, sandboxSubject, readOnlyPaths);
        (IReadOnlyList<string>? closedRoots, IReadOnlyList<SandboxRootPin>? pins) = RunTreeClosure.ForPlan(request, runDir, home, writablePaths, sandboxSubject);
        return (writablePaths, closedRoots, pins);
    }

    // The restore plan's read-only list, computed for the writable-home-
    // root refusals of #1033's rulings (R1: a candidate root that equals
    // or contains any read-only path of the plan fails closed,
    // RestoreHomeBinds.RequireNotARefusedWritableRoot) BEFORE the roots
    // are decided - RestoreHomeBinds.Prepare calls this with a
    // provisional RestoreHome that carries the throwaways of the run (the
    // m-6 soundness walk inside reads them) and no writable roots yet,
    // which the list does not depend on. It is the same list ForRestore
    // binds, so the refusal and the plan cannot drift apart. A null
    // `runDir` (a hand-built caller) only weakens the known-root filters
    // below - it never adds a wrong entry.
    internal static IReadOnlyList<string> RestoreReadOnlyPaths(BuildRequest request, string? runDir, RestoreHome home) =>
        ReadOnlyPaths(request, runDir ?? string.Empty, includePackagesRoot: false, home, RestoreSandboxSubject);

    // The read-only roots in binding order (see the class comment for what
    // each root is and why). The restore plan omits the packages root — the
    // restore is the step that writes that folder — and both plans put the
    // real $HOME FIRST (#962 restore, #1023 build): everything else under
    // $HOME is then read-only except what the builder mounts inside the
    // bind - the restore's throwaway binds, and in the build nothing at
    // all. Extra binds (the NuGet chain and the walked-up build files)
    // already visible through a writable root or the packages root are
    // skipped - with the ONE exception of an entry EQUAL to the build
    // working directory, which the writable working-directory bind would
    // shadow (IsExtraBindCovered); dedup and existence handling belong to
    // BuildSandboxArguments, not here. `sandboxSubject` names the plan that
    // owns the list, so the refusals the soundness checks below raise speak
    // for that plan and not for the other one (#1070).
    private static IReadOnlyList<string> ReadOnlyPaths(BuildRequest request, string runDir, bool includePackagesRoot, RestoreHome? home, string sandboxSubject, string? homeBindSubject = null)
    {
        List<string> paths = [];

        // The real $HOME (#962 restore, #1023 build): guarded the way
        // every read-only bind is guarded (a $HOME that IS a tmpfs mount
        // or the root would bind far too much - the SY-SANDBOX fail-closed
        // path), and FIRST, so the SDK, the tool directory and every other
        // read-only root under $HOME nest inside it and the throwaway
        // binds nest inside it too. The subject names the plan whose bind
        // was refused. Null (the probe, the decision-time plan, the
        // pre-#962 callers) adds nothing.
        AddBindGuarded(paths, home?.Home, homeBindSubject ?? "the real $HOME (restore)");

        AddWhenNotEmpty(paths, includePackagesRoot ? request.Trust.PackagesRoot : null);
        AddWhenNotEmpty(paths, request.Trust.NetCoreRoot);
        if (!request.SelfPolicy)
        {
            AddWhenNotEmpty(paths, AppContext.BaseDirectory);
        }

        AddGateToolFolders(paths, request, runDir, home, sandboxSubject);

        // The directory of the lint targets the child build imports
        // (request.TargetsPath, passed as -p:CustomAfterDirectoryBuildTargets=),
        // in both plans: #498 moved that import to a per-run copy in
        // <tempRoot>/tool, a sibling of the run dir, so it lies under the
        // closed /tmp tmpfs and the build would fail without the bind
        // (MSB4019). Read-only, so the build under check cannot rewrite the
        // targets the gate injects. Skipped when already visible through a
        // known root (IsUnderKnownRoot, the filter the two per-run binds
        // use): with --self-policy the targets live in the repository's own
        // bin folder, a writable root, and a read-only bind inside it would
        // break that project's build. Before #498 the targets live in the
        // tool directory, which is already bound when not --self-policy; the
        // duplicate is fine (BuildSandboxArguments deduplicates ordinally).
        // A directory that IS a tmpfs mount or the root is never bound
        // (RequireNotAMountRoot).
        AddBindOutsideKnownRoots(paths, DirectoryName(request.TargetsPath), "the lint targets directory", request, runDir);

        // The target's own directory (the target itself when it is a
        // directory), in both plans: read-only, so neither the restore nor
        // the build can rewrite what the gate points the build at. #499:
        // the affected selection now lives inside the repository, a
        // writable root of both plans, so the known-root filter would skip
        // this bind and leave the run directory writable - and the restore
        // runs repository code. With a selection hash the run directory is
        // therefore bound read-only unconditionally (BuildSandboxArguments
        // applies the read-only binds after the writable ones, so this
        // narrower bind wins over the writable repository root). Without
        // one -- --full and --changed build a repository file the gate
        // never wrote -- today's known-root filter applies unchanged.
        AddTargetBind(paths, request, runDir);

        AddPolicyAndExtraBinds(paths, request, runDir);
        paths.AddRange(RunTreeClosure.WorkspaceReadOnly(request, runDir, home, sandboxSubject));
        AddGateIdPlaceholders(paths, request, runDir, includePackagesRoot, home, sandboxSubject);
        RequireHomePathsSound(paths, home, sandboxSubject);
        return paths;
    }

    // The restore plan's own soundness checks on its read-only list
    // (#962 review): every destination under the read-only $HOME is
    // link-checked (M-2) and every destination under a throwaway path
    // must have been materialized by the seed (m-6) - a destination bwrap
    // resolves INSIDE the throwaway mount that is not there fails the
    // sandbox at start time and would surface as a failed restore
    // (R-026, SY-BUILD) instead of this named SY-SANDBOX shape. Since the
    // delta review 2's finding 4 the warm http-cache's own cover joins
    // the loop: a read-only destination under the cache refuses here
    // (SY-SANDBOX, the path named) instead of surfacing as SY-BUILD -
    // the OVERLAY shape only serves what the real cache's lower layer
    // holds (SeededExists checks exactly that), and the EMPTY fallback
    // throwaway serves nothing at all (nothing is ever copied into it).
    // No-op for a null home - the probe, the decision-time plan and the
    // pre-#962 callers; the restore plan runs it, and since #1023 the
    // build plan runs it on its own list, over the home the build mounts
    // (BuildPlanMountedHome) - the full run home would refuse paths the
    // build binds through the read-only $HOME alone, naming throwaways
    // the build never mounts (#1070). The warm http-cache's cover is not
    // one of those either: since N13 item 6 the build mounts NO cover
    // (the build's NuGet writes its http-cache into the run's own
    // directory), so the build's reduced home carries neither the overlay
    // nor the empty fallback throwaway and these two rules judge the
    // restore's list alone. Every refusal names the SANDBOX
    // that throws it (`sandboxSubject`, the M-1 shape): the restore's
    // wording is byte-identical to the one it always had, and the build's
    // names the build sandbox, because the build plan runs these very
    // checks over its own read-only list (#1070).
    private static void RequireHomePathsSound(List<string> paths, RestoreHome? home, string sandboxSubject)
    {
        if (home is null)
        {
            return;
        }

        foreach (string path in paths)
        {
            if (PathEqualsOrUnder(path, home.Home))
            {
                SandboxBindValidator.ValidateHomeReadOnlyPath(path, home.Home, sandboxSubject);
            }

            if (home.HttpCacheOverlay is { } overlay
                && PathEqualsOrUnder(path, overlay.Destination)
                && !SeededExists(overlay, path))
            {
                throw new BuildSandboxException(
                    $"sandbox read-only path {path} is under the warm http-cache overlay of {overlay.Destination} but the overlay's lower layer {overlay.Source} does not hold the path; {sandboxSubject} cannot mount it (decision 0009, #962, #1033)");
            }

            if (home.HttpCacheThrowaway is { } httpCache && PathEqualsOrUnder(path, httpCache.Destination))
            {
                throw new BuildSandboxException(
                    $"sandbox read-only path {path} is under the warm http-cache throwaway for {httpCache.Destination}; the throwaway is empty by design (R2', nothing is copied from the real cache), so {sandboxSubject} cannot mount the path inside it (decision 0009, #962, #1033)");
            }

            foreach (ThrowawayBind bind in home.ThrowawayBinds)
            {
                RequireMountPointInThrowaway(path, bind, sandboxSubject);
            }
        }
    }

    // One read-only destination against one throwaway: the link walk to
    // its mount point (#1421) and the m-6 rule that the seed materialized
    // it. The plans run it over every throwaway they mount, and the build
    // retry over the .nuget echo again (RecheckBuildWorkingDirectory): a
    // missing mount point passes the walk (ENOENT ends it), and without
    // this check bwrap would fail to start without naming the path.
    private static void RequireMountPointInThrowaway(string path, ThrowawayBind bind, string sandboxSubject)
    {
        RequireMountPointLinkFree(path, bind, sandboxSubject);
        if (!PathEqualsOrUnder(path, bind.Destination) || SeededExists(bind, path))
        {
            return;
        }

        throw new BuildSandboxException(
            $"sandbox read-only path {path} is under the throwaway for {bind.Destination} but its seed did not materialize the path in {bind.Source}; {sandboxSubject} cannot mount it (decision 0009, #962). {ColdHomeHint}");
    }

    // #1421: a read-only destination under a throwaway's destination is
    // mounted on the spelling bwrap resolves inside the throwaway - the
    // throwaway source plus the destination's tail below it, a directory
    // the restore sandbox wrote. The seed makes that tree of directories
    // and regular files only (M-4), so it holds no link of the gate's own;
    // but the restore runs repository code with the throwaway writable,
    // and a mount point is protected from a rename only itself, not the
    // directories between it and the throwaway's mount: the code renames
    // one of them away and puts a directory there whose last part is a
    // relative link. The next sandbox from the plan (the restore's retry,
    // a graph read, the build, whose echo of the .nuget throwaway is
    // mounted the same way) would put the read-only bind at the link's
    // target and leave the $HOME spelling a link the code controls, so a
    // read-only input could be substituted. So every component below the
    // throwaway source down to the mount point is held to be no link -
    // when the plan is made (the restore plan, its recheck before every
    // reused restore plan, the build plan after the restore) and before
    // the build retry (RecheckBuildWorkingDirectory). A component that
    // cannot be inspected is refused, fail closed; a destination outside
    // the throwaway checks nothing.
    private static void RequireMountPointLinkFree(string path, ThrowawayBind bind, string sandboxSubject)
    {
        if (!PathEqualsOrUnder(path, bind.Destination))
        {
            return;
        }

        string inThrowaway = Path.Combine(bind.Source, Path.GetRelativePath(bind.Destination, path));
        WorkingDirectorySpelling.RequireNoLinkBelowRoot(
            inThrowaway,
            bind.Source,
            $"the mount point of the read-only {path} in the throwaway for {bind.Destination}",
            $"{sandboxSubject} mounts {path} read-only on that spelling, which the restore could write, and bwrap would follow a link there to its target",
            "the gate's throwaway holds no link of its own, so one there was planted by repository code an earlier sandbox ran (#1421)");
    }

    // The way out of the m-6 refusal (#1220, the PR #1075 review): the
    // usual shape is a cold ~/.nuget (no user NuGet.Config, so the home
    // gets an empty throwaway) whose packages folder already holds the
    // tool - a CI cache of ~/.nuget/packages alone, or a deleted config.
    // One restore outside the gate warms the home, and a warm path gets
    // no throwaway.
    private const string ColdHomeHint =
        "A cold home (no NuGet.Config under ~/.nuget/NuGet yet) whose packages folder holds the tool gives this shape: run `dotnet tool restore` once outside the gate so the home is warm";

    // The throwaway's spelling of one read-only destination that lies
    // under it: the same relative tail under the throwaway's source
    // directory, where the seed must have created it.
    private static bool SeededExists(ThrowawayBind bind, string path)
    {
        string seeded = Path.Combine(bind.Source, Path.GetRelativePath(bind.Destination, path));
        return Directory.Exists(seeded) || File.Exists(seeded);
    }

    // The tail of the read-only list: the profile-mode policy binds, then the
    // NuGet chain and the walked-up build files - after the trust roots and the
    // per-run binds, with no ordering requirement of their own
    // (BuildSandboxArguments deduplicates ordinally). Both are null outside
    // profile mode and outside the sandboxed runs.
    private static void AddPolicyAndExtraBinds(List<string> paths, BuildRequest request, string runDir)
    {
        if (request.Policy is not null)
        {
            paths.AddRange(ProfilePolicyPaths(request.Policy, request));
        }

        if (request.SandboxReadOnlyBinds is null)
        {
            return;
        }

        paths.AddRange(ExtraBindsOutsideKnownRoots(request.SandboxReadOnlyBinds, request, runDir));
    }

    // The target's own directory (the target itself when it is a
    // directory): with a selection hash (#499) the run directory holding
    // the generated selection is bound read-only even though it lies in
    // the writable repository, so the restore cannot rewrite it; without
    // one, the known-root filter applies unchanged.
    private static void AddTargetBind(List<string> paths, BuildRequest request, string runDir)
    {
        if (request.SelectionHash is not null)
        {
            AddBindGuarded(paths, DirectoryName(request.Target), "the affected selection directory");
            return;
        }

        string? targetBind = Directory.Exists(request.Target) ? request.Target : DirectoryName(request.Target);
        AddBindOutsideKnownRoots(paths, targetBind, "the target's directory", request, runDir);
    }

    // One of the two per-run binds (the lint targets directory, the target's
    // own directory — the target itself when it is a directory): skipped when
    // already visible through a known root (IsUnderKnownRoot), guarded against
    // a whole-mount or root bind, and only then added.
    private static void AddBindOutsideKnownRoots(List<string> paths, string? directory, string what, BuildRequest request, string runDir)
    {
        if (string.IsNullOrEmpty(directory) || IsUnderKnownRoot(directory, request, runDir))
        {
            return;
        }

        AddBindGuarded(paths, directory, what);
    }

    // The bind itself, guarded the way both callers need it: an empty path is
    // skipped (an empty root would never reach bwrap) and a path that IS a
    // tmpfs mount or the root is refused (RequireNotAMountRoot) - the
    // SY-SANDBOX fail-closed path.
    private static void AddBindGuarded(List<string> paths, string? directory, string what)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        RequireNotAMountRoot(directory, what);
        paths.Add(Canonical(directory));
    }

    // A read-only bind whose directory IS the tmpfs mount — a targets or
    // target file lying directly in /tmp or /run (the whole of /run is a
    // tmpfs mount since #1465, /run/user no longer one) — would bind the whole
    // mount and expose every other run's files under it to the build under
    // check; a directory of "/" would expose the whole file system. The gate
    // binds only the exact directory, never /tmp itself (review,
    // decision 0009), so such a bind is the SY-SANDBOX fail-closed path.
    private static void RequireNotAMountRoot(string directory, string what)
    {
        string canonical = Canonical(directory);
        if (!IsTmpfsMount(canonical)
            && !string.Equals(Path.GetPathRoot(canonical), canonical, StringComparison.Ordinal))
        {
            return;
        }

        throw new BuildSandboxException(
            $"sandbox read-only path {directory} ({what}) is a whole tmpfs mount or the root; the gate binds only the exact directory (decision 0009)");
    }

    // Ordinal equality with one of BuildSandboxArguments.ClosedMounts: the
    // trimmed directory IS a mount the sandbox closes (since #1473 also
    // ~/.cache, ~/.ssh, ~/.gnupg and a TMPDIR under $HOME - a read-only
    // bind of one would reopen everything its tmpfs hides).
    private static bool IsTmpfsMount(string trimmedDirectory)
    {
        foreach (string mount in BuildSandboxArguments.ClosedMounts(HomeCredentialDirectories.HomeFromEnvironment()))
        {
            if (string.Equals(trimmedDirectory, mount, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The extra read-only binds that are NOT already visible: an entry equal
    // to or under a known root of the plan (IsExtraBindCovered) is skipped —
    // the path is already reachable, and a read-only bind inside the
    // repository would break a build that packs into an in-repo feed.
    private static IEnumerable<string> ExtraBindsOutsideKnownRoots(IReadOnlyList<string> binds, BuildRequest request, string runDir)
    {
        foreach (string bind in binds)
        {
            if (!IsExtraBindCovered(bind, request, runDir))
            {
                yield return bind;
            }
        }
    }

    // Whether an extra read-only bind is already visible through a known
    // root of the plan: the repository, the run directory and the packages
    // root cover it as before (an entry at or under them is already
    // reachable through that root), and the build working directory covers
    // only a bind STRICTLY under it - the working directory's own writable
    // bind already covers that one, and a read-only bind inside it would
    // break the build.
    //
    // The EQUALITY case is NOT covered (#1070's delta round): the working
    // directory is bound WRITABLE by BOTH plans, so a read-only bind at the
    // very same path is shadowed by that writable bind - the trusted folder
    // would be writable through the working directory, silently, and the
    // plan's own guard would not even see the path (it judges the list the
    // plan binds). Such a bind therefore STAYS in the plan's read-only
    // list, where RequireWorkingDirectoryOutsideReadOnlyRoots refuses the
    // working directory that equals it. A working directory that is itself
    // at or under another known root (the repository, the run directory,
    // the packages root) is unaffected: the entry is dropped by that root
    // first, exactly as before.
    //
    // The two per-run binds (the lint targets directory, the target's own
    // directory) keep the OLD filter (AddBindOutsideKnownRoots ->
    // IsUnderKnownRoot), where the equality counts: a target directory
    // equal to the working directory is legitimately writable and must
    // keep being skipped.
    private static bool IsExtraBindCovered(string path, BuildRequest request, string runDir)
    {
        if (PathEqualsOrUnder(path, request.RepositoryRoot)
            || PathEqualsOrUnder(path, runDir)
            || PathEqualsOrUnder(path, request.Trust.PackagesRoot))
        {
            return true;
        }

        return PathStrictlyUnder(path, request.BuildWorkingDirectory);
    }

    // Whether `path` is already visible through a known root of the plan.
    // This is NOT the same set as IsExtraBindCovered (#1070's nit, kept
    // apart on purpose): this one counts the build working directory with
    // equality, IsExtraBindCovered only strictly below it. Equal to or
    // under a writable root (the repository, the build working
    // directory, the run dir) or under the packages root (For binds that
    // root read-only itself). Used by the two per-run binds
    // (AddBindOutsideKnownRoots); the extra read-only binds use the
    // stricter IsExtraBindCovered, whose equality with the build working
    // directory does not count. Containment is PathEqualsOrUnder.
    private static bool IsUnderKnownRoot(string path, BuildRequest request, string runDir)
    {
        List<string> roots =
        [
            request.RepositoryRoot,
            request.BuildWorkingDirectory,
            runDir,
            request.Trust.PackagesRoot,
        ];
        foreach (string root in roots)
        {
            if (PathEqualsOrUnder(path, root))
            {
                return true;
            }
        }

        return false;
    }

    // The containment test of PathEqualsOrUnder WITHOUT its equality case:
    // `path` lies STRICTLY under `root`. It is PathEqualsOrUnder minus the
    // equal paths, so the one shared containment helper
    // (PathHelper.EqualsOrUnder) is the only place a prefix is built.
    private static bool PathStrictlyUnder(string path, string? root)
    {
        return PathEqualsOrUnder(path, root)
            && !string.Equals(Canonical(path), Canonical(root!), TrustRoots.PathComparison);
    }

    // One small containment test shared by the restore plan's guarded
    // adds (M-1/m-6), the warm/throwaway tests of RestoreHomeBinds (M-3)
    // and ExtraBindsOutsideKnownRoots: `path` equals `root`, or lies
    // under it (root + separator prefix), compared with
    // TrustRoots.PathComparison (ordinal, except on Windows).
    internal static bool PathEqualsOrUnder(string path, string? root)
    {
        return PathHelper.EqualsOrUnder(
            Canonical(path),
            root is null ? null : Canonical(root),
            TrustRoots.PathComparison);
    }

    // The profile-mode policy binds (0006 R-112): the verified policy copies
    // first, then the directories that hold the demoted globalconfig copies
    // and the house-rules BannedSymbols.txt copy (the inject loads those
    // files from inside them), then the two inject files themselves, and
    // the profile directory (`<tempRoot>/profile/`: the restored profile
    // package and the overlay globalconfig, which the inject loads by its
    // fixed path). The profile directory is ALWAYS bound read-only in
    // profile mode: the inject writer creates it on every Write, so the
    // build can neither change the profile overlay nor create one when no
    // profile is named. A null or empty path is skipped (the inject skips
    // the corresponding property too); a path that is set but missing
    // reaches BuildSandboxArguments and fails closed there.
    private static IReadOnlyList<string> ProfilePolicyPaths(PolicyResolution policy, BuildRequest request)
    {
        List<string> paths = [];
        foreach (ResolvedPackage package in policy.Packages)
        {
            AddWhenNotEmpty(paths, package.PackageDirectory);
        }

        AddWhenNotEmpty(paths, DirectoryName(request.InjectDemotedMainConfigPath));
        AddWhenNotEmpty(paths, DirectoryName(request.InjectDemotedTestProjectsConfigPath));
        AddWhenNotEmpty(paths, DirectoryName(request.InjectBannedSymbolsCopyPath));
        AddWhenNotEmpty(paths, request.InjectFile);
        AddWhenNotEmpty(paths, request.InjectGlobalConfigPath);
        if (!string.IsNullOrEmpty(request.InjectFile))
        {
            paths.Add(Path.Combine(DirectoryName(request.InjectFile)!, "profile"));
        }

        // The same bind checks as the extra binds (#550): tool-created, but a
        // path under a tmpfs mount is bound back from the host all the same.
        SandboxBindValidator.ValidateToolCreated(paths);
        return paths;
    }

    // The writable roots in binding order. The restore plan (restore: true)
    // puts the packages root first — the restore is the step that writes
    // it — but only when the packages root lies OUTSIDE the read-only $HOME
    // (#962): a real packages folder under $HOME (the default
    // ~/.nuget/packages) is never made writable, because a writable real
    // .nuget would be the cross-run plant the amendment closes (#961) —
    // warm it stays read-only through the $HOME bind, cold or partial the
    // throwaway bind at $HOME/.nuget covers it. The test is on the
    // spelling, which is what the bind covers; a root spelled outside
    // $HOME whose REAL path lies at, under or over the real $HOME was held
    // to the writable-home-root refusals by RestoreHomeBinds before this
    // plan is built (#1389). Since #1033 the restore
    // plan also carries the CONFIGURED writable root under $HOME
    // (RestoreHome.WritableHomeRoots: the packages root ALONE, the one
    // configured root - TMPDIR is no candidate, R1, and the warm
    // http-cache has its own per-run private view instead (R2, since R2'
    // the overlay of the real cache, or the EMPTY fallback throwaway))
    // — a configured root is working cache the restore populates, repopulated
    // and hash-checked per the closure rules, not the executed home state
    // the amendment's throwaway paths cover — with a real writable
    // bind at its own path, nested inside the read-only $HOME exactly like
    // a repository checked out under $HOME (the $HOME bind comes first, so
    // the writable mounts nest inside it). RestoreHomeBinds decided the
    // list: every candidacy was refusal-guarded there (R1/R3: a root over
    // a throwaway path, the throwaway root, the temp root, the repository
    // or a read-only path of this plan, or the executed-state deny-list,
    // fails closed) and coverage-filtered. The
    // BUILD plan (restore: false)
    // binds none of them: its view of the packages root is the read-only
    // bind it already has, and its TMPDIR is the sandbox's own /tmp.
    // Since #1023 it passes the home as well, so its three writable roots
    // - the repository, the build working directory, the run directory -
    // hit the same M-1 refusal below (the measured build needs no
    // writable home path; see the class comment). An
    // empty root (failed trust) is skipped like any empty path. With a
    // $HOME plan in hand no writable root may EQUAL $HOME or contain it
    // either (M-1): such a root's later --bind at the same or a shallower
    // path would cover the read-only $HOME and make all of it writable -
    // the plant channel the amendment closes - so the plan fails closed
    // instead, naming the root and $HOME. `sandboxSubject` names the
    // sandbox the refusal speaks for - the restore's or the build's.
    // `readOnlyPaths` is the read-only list THIS plan just built (For and
    // ForRestore both compute it first), so the last guard judges exactly
    // what the plan binds: RequireWorkingDirectoryOutsideReadOnlyRoots
    // (#1070's delta round) refuses a working directory that lies at or
    // inside one of those roots - or at or inside the packages root the
    // list legitimately omits - while it lies outside the repository.
    //
    // #1396: both plans first refuse a packages root or working directory
    // that is not fully qualified, and, after the guards below, a working
    // directory whose spelling inside one of the plan's writable roots
    // passes through a link or does not resolve where it says, and one
    // that keeps a bind of its own (no bound writable root above it) whose
    // real path is not its spelling (RequireWorkingDirectorySpelling, on
    // the file system as it is when the plan is made - the build plan is
    // made after the restore ran). #1404: last, the repository and the run
    // directory, bound writable by their own spelling, must resolve to it,
    // and so must the restore's packages root outside $HOME (#1409)
    // (RequireBoundRootsSpelling).
    private static IReadOnlyList<string> WritablePaths(BuildRequest request, string runDir, bool restore, RestoreHome? home, string sandboxSubject, IReadOnlyList<string> readOnlyPaths)
    {
        RequireFullyQualifiedSpellings(request, sandboxSubject);
        List<string> paths = [];
        if (BindsOutsidePackagesRootWritable(request, restore, home))
        {
            RequireNotCoveringHome(request.Trust.PackagesRoot, "the packages root", home, sandboxSubject);
            RequireNotOverTheProbeBase(request.Trust.PackagesRoot, home, sandboxSubject);
            AddWhenNotEmpty(paths, request.Trust.PackagesRoot);
        }

        RequireNotCoveringHome(request.RepositoryRoot, "the repository", home, sandboxSubject);
        RequireNotCoveringHome(request.BuildWorkingDirectory, "the build working directory", home, sandboxSubject);
        RequireNotCoveringHome(runDir, "the run directory", home, sandboxSubject);
        RequireWorkingDirectoryOutsideReadOnlyRoots(request, runDir, home, restore, readOnlyPaths, sandboxSubject);
        RequireWorkingDirectorySpelling(request, runDir, restore, home, sandboxSubject);
        RequireBoundRootsSpelling(request, runDir, restore, home, sandboxSubject);
        paths.Add(Canonical(request.RepositoryRoot));
        paths.Add(Canonical(request.BuildWorkingDirectory));
        paths.Add(Canonical(runDir));
        if (restore && home?.WritableHomeRoots is { Count: > 0 } writableHomeRoots)
        {
            foreach (string root in writableHomeRoots)
            {
                RequireNotCoveringHome(root, "a configured writable root under $HOME", home, sandboxSubject);
                AddWhenNotEmpty(paths, root);
            }
        }

        return paths;
    }

    // #1396: the plan's working-directory guards again, before a sandbox
    // that reuses a plan made earlier - the restore's retry (called from
    // RestoreHomeBinds.RecheckBeforeRetry), on the file system the first
    // attempt left: the spellings, the swap check over the restore's
    // writable roots and the working directory's own bind, and the
    // read-only-root and real-$HOME refusals
    // (#1070, #1023) over the restore's read-only list, re-resolved, and
    // the repository's, the run directory's and the outside-$HOME packages
    // root's own spelling (#1404, #1409) - in the plan's order, so a
    // recheck refuses with the plan's reason.
    internal static void RecheckRestoreWorkingDirectory(BuildRequest request, string runDir, RestoreHome home, BuildSandbox plan)
    {
        RequireFullyQualifiedSpellings(request, RestoreSandboxSubject);
        RequireWorkingDirectoryOutsideReadOnlyRoots(request, runDir, home, restore: true, RestoreReadOnlyPaths(request, runDir, home), RestoreSandboxSubject);
        RequireWorkingDirectorySpelling(request, runDir, restore: true, home, RestoreSandboxSubject);
        RequireBoundRootsSpelling(request, runDir, restore: true, home, RestoreSandboxSubject);
        RequireGateIdFoldersInPlace(request, plan);
    }

    // #1506 (the Opus final review's minor 2): before the retry (or the
    // next graph read) reuses `plan`, every gate id folder the plan's OWN
    // read-only list carries - the present ids and the placeholders, under
    // the packages root and in the running tool's store - is still a
    // directory at its own spelling (GateToolDirectories.RequireInPlace,
    // fail closed). Nothing is recomputed: the folders are the plan's
    // entries, so the check and the binds agree by construction.
    private static void RequireGateIdFoldersInPlace(BuildRequest request, BuildSandbox plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        GateToolDirectories.RequireInPlace(PlannedGateIdFolders(request, plan.ReadOnlyPaths), RestoreSandboxSubject);
    }

    // The entries of `readOnlyPaths` that name a gate id folder of the
    // packages root or of the running tool's store, in the list's order.
    private static string[] PlannedGateIdFolders(BuildRequest request, IReadOnlyList<string> readOnlyPaths)
    {
        List<string> folders = [];
        string packagesRoot = request.Trust.PackagesRoot;
        if (!string.IsNullOrWhiteSpace(packagesRoot) && Path.IsPathFullyQualified(packagesRoot))
        {
            folders.AddRange(GateToolDirectories.AllFoldersIn(packagesRoot));
        }

        if (GateToolDirectories.InstalledStore(AppContext.BaseDirectory) is { } toolStore)
        {
            folders.AddRange(GateToolDirectories.AllFoldersIn(toolStore));
        }

        return [.. readOnlyPaths.Distinct(StringComparer.Ordinal).Where(path => folders.Contains(path, StringComparer.Ordinal))];
    }

    // #1396: the build's retry (BuildRetry) reuses the build plan after the
    // first build ran repository code - a first build that fails on purpose
    // earns the retry (BuildRetry.ShouldRetry). The same refusals as the
    // restore's recheck run again first, over the plan's own read-only list
    // and its (reduced) home, re-resolved: the spellings, the swap check
    // over the build's writable roots and the working directory's own bind,
    // the read-only-root and real-$HOME refusals (#1070, #1023), the
    // repository's and the run directory's own spelling (#1404), the own
    // spelling of the read-only roots that hold trusted inputs (#1416,
    // RequireBoundRootsSpelling) and the mount points under the .nuget
    // echo, link-free and still there (#1421, RequireMountPointInThrowaway). The plan's pins (#1417,
    // #1421) are compared by BuildProcess before the retry's sandbox
    // starts, after this recheck. No plan
    // handed in means the plan For builds without a $HOME plan: its
    // read-only list is computed again, and there is no $HOME to refuse.
    internal static void RecheckBuildWorkingDirectory(BuildRequest request, string runDir, BuildSandbox? sandbox = null)
    {
        RequireFullyQualifiedSpellings(request, BuildSandboxSubject);
        RestoreHome? home = sandbox?.RestoreHome;
        IReadOnlyList<string> readOnlyPaths = sandbox?.ReadOnlyPaths
            ?? ReadOnlyPaths(request, runDir, includePackagesRoot: true, home: null, BuildSandboxSubject, HomeBindSubject);
        RequireWorkingDirectoryOutsideReadOnlyRoots(request, runDir, home, restore: false, readOnlyPaths, BuildSandboxSubject);
        RequireWorkingDirectorySpelling(request, runDir, restore: false, home, BuildSandboxSubject);
        RequireBoundRootsSpelling(request, runDir, restore: false, home, BuildSandboxSubject);
        foreach (ThrowawayBind echo in sandbox?.ReadOnlyThrowawayBinds ?? [])
        {
            foreach (string path in readOnlyPaths)
            {
                RequireMountPointInThrowaway(path, echo, BuildSandboxSubject);
            }
        }
    }

    private static void RequireFullyQualifiedSpellings(BuildRequest request, string sandboxSubject)
    {
        WorkingDirectorySpelling.RequireFullyQualified(request.Trust.PackagesRoot, "the packages root", sandboxSubject);
        WorkingDirectorySpelling.RequireFullyQualified(request.BuildWorkingDirectory, "the build working directory", sandboxSubject);
    }

    // The writable roots of the plan a working directory inside them is
    // reached through (#1396): the repository and the run directory, and in
    // the restore its writable packages root outside $HOME and its kept
    // writable home roots - the roots the plan binds writable. The run's
    // temp root is walked as well, though the plan does not bind it (only
    // the run directory inside it): it is the user's directory, writable to
    // the sandboxed code through --dev-bind / / wherever no tmpfs or
    // read-only bind covers it, so a part of a spelling below it can be
    // swapped too. Because it is not bound, a working directory under it
    // outside the run directory keeps a bind of its own and is held to the
    // own-bind check below like one outside every root.
    private static void RequireWorkingDirectorySpelling(BuildRequest request, string runDir, bool restore, RestoreHome? home, string sandboxSubject)
    {
        List<(string? Root, string What)> roots =
        [
            (request.RepositoryRoot, "the repository"),
            (runDir, "the run directory"),
        ];
        if (BindsOutsidePackagesRootWritable(request, restore, home))
        {
            roots.Add((request.Trust.PackagesRoot, "the packages root"));
        }

        if (restore)
        {
            foreach (string root in home?.WritableHomeRoots ?? [])
            {
                roots.Add((root, "a configured writable root under $HOME"));
            }
        }

        WorkingDirectorySpelling.RequireResolvesAsSpelled(request.BuildWorkingDirectory, [.. roots, (request.TempRoot, "the run's temp root")], sandboxSubject);
        WorkingDirectorySpelling.RequireOwnBindResolvesAsSpelled(request.BuildWorkingDirectory, roots, sandboxSubject);
    }

    // #1404: the repository and the run directory keep a writable bind of
    // their own in both plans, by their spelling, and bwrap resolves it
    // again in every sandbox that reuses the plan; a parent outside every
    // writable root may still be writable to the sandboxed code, so both
    // must resolve to their own spelling at plan time and at every recheck
    // (PathSpelling.RequireResolvesAsOwnSpelling). #1409: so
    // must the restore's packages root outside $HOME, which the restore
    // plan binds writable by its spelling too (WritablePaths); its refusal
    // names the fix, NUGET_PACKAGES at the real path. #1416: the build plan
    // binds the read-only roots that hold the run's trusted inputs by their
    // spelling too - the packages root outside $HOME when no throwaway
    // covers it, else the covering .nuget throwaway's source and the
    // throwaway root's identity bind - and the closure check verified the
    // trees those spellings led to. A first build that swaps a parent of
    // one for a link would point the retry's read-only bind at a tree the
    // check never saw, so they resolve to their own spelling too, at plan
    // time and before the retry (the pins hold the directories themselves,
    // RunTreeClosure). The restore made each of them so (#1409, #1415).
    private static void RequireBoundRootsSpelling(BuildRequest request, string runDir, bool restore, RestoreHome? home, string sandboxSubject)
    {
        string use = $"{sandboxSubject} binds it writable by that spelling in every sandbox of the plan";
        PathSpelling.RequireResolvesAsOwnSpelling(request.RepositoryRoot, "the repository", use);
        PathSpelling.RequireResolvesAsOwnSpelling(runDir, "the run directory", use);
        if (!restore)
        {
            RequireReadOnlyTrustRootsSpelling(request, home, sandboxSubject);
        }

        if (!BindsOutsidePackagesRootWritable(request, restore, home))
        {
            return;
        }

        PathSpelling.RequireResolvesAsOwnSpelling(
            request.Trust.PackagesRoot, "the packages root", use, "point NUGET_PACKAGES at that real path (#1409)");
    }

    // The build plan's half of #1416 (see RequireBoundRootsSpelling); no
    // $HOME plan (the probe, the decision-time plan) checks nothing.
    private static void RequireReadOnlyTrustRootsSpelling(BuildRequest request, RestoreHome? home, string sandboxSubject)
    {
        if (home is null)
        {
            return;
        }

        string use = $"{sandboxSubject} binds it read-only by that spelling in every sandbox of the plan, and the gate trusts what the closure check verified there";
        const string throwawayRemedy = "the gate's own run tree holds no link, so one there was planted; set TMPDIR to a directory the sandbox closes, under /tmp or the read-only $HOME (#1416)";
        if (home.PackagesThrowaway is not { } echo)
        {
            if (!PathEqualsOrUnder(request.Trust.PackagesRoot, home.Home))
            {
                PathSpelling.RequireResolvesAsOwnSpelling(
                    request.Trust.PackagesRoot, "the packages root", use, "point NUGET_PACKAGES at that real path (#1416)");
            }

            return;
        }

        PathSpelling.RequireResolvesAsOwnSpelling(home.ThrowawayRoot, "the restore's throwaway root", use, throwawayRemedy);
        PathSpelling.RequireResolvesAsOwnSpelling(echo.Source, $"the packages throwaway for {echo.Destination}", use, throwawayRemedy);
    }

    // The restore plan binds the packages root writable when it lies
    // outside $HOME (or there is no $HOME plan); under $HOME it is the
    // writable-home-root path's (RestoreHomeBinds) or stays read-only.
    private static bool BindsOutsidePackagesRootWritable(BuildRequest request, bool restore, RestoreHome? home) =>
        restore && (home is null || !PathEqualsOrUnder(request.Trust.PackagesRoot, home.Home));

    // Whether a writable root of the restore plan reaches the packages
    // root: bound writable itself outside $HOME
    // (BindsOutsidePackagesRootWritable), or equal to or under one of the
    // plan's other writable roots (`writableRoots`: the repository, the
    // build working directory, the run directory, the configured writable
    // home roots), compared by spelling AND by real path
    // (PathHelper.ResolveFinal), as RestoreHomeBinds'
    // RequireNotThroughAWritableRootOfThePlan does, since a root may be
    // spelled through a link. A real path that cannot be resolved counts as
    // reached, fail closed. Only a root no writable bind reaches is not:
    // read-only through $HOME, or hidden by a throwaway (the .nuget one, the
    // .local/share/NuGet family, the http-cache fallback) or a closed home
    // tmpfs; a write there never reaches the real root - unless, #1506,
    // its real path lies outside the real $HOME, open through
    // `--dev-bind / /` (RealPackagesRootOpenOutsideTheHome). The build plan
    // asks this too, with the restore's roots: its extra read-only binds
    // inside its own read-only packages root are intended, redundant overlap.
    private static bool AWritableRootReachesPackagesRoot(BuildRequest request, string runDir, RestoreHome? home, IReadOnlyList<string> writableRoots)
    {
        if (home is null || BindsOutsidePackagesRootWritable(request, restore: true, home))
        {
            return true;
        }

        string packagesRoot = request.Trust.PackagesRoot;
        if (PathHelper.ResolveFinal(packagesRoot) is not { Length: > 0 } realPackagesRoot)
        {
            return true;
        }

        foreach (string root in writableRoots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            if (PathEqualsOrUnder(packagesRoot, root) || PathEqualsOrUnder(realPackagesRoot, root))
            {
                return true;
            }

            if (PathHelper.ResolveFinal(root) is not { Length: > 0 } realRoot || PathEqualsOrUnder(realPackagesRoot, realRoot))
            {
                return true;
            }
        }

        return RealPackagesRootOpenOutsideTheHome(request, runDir, home, realPackagesRoot);
    }

    // #1506: `--dev-bind / /` leaves every path outside the real $HOME
    // writable unless a bind closes it, so a packages root whose REAL path
    // lies outside the real $HOME counts as reached whatever its spelling
    // (a warm ~/.nuget whose packages folder is a link to /data/pk: M-2
    // walks only down to ~/.nuget, RestoreHomeBinds.PrepareBinds), and its
    // gate ids are bound at that real path. Not reached: a real path under
    // a mount every sandbox closes with a tmpfs (/tmp, /run,
    // SandboxHomeTmpfs.ClosedMounts) or in the run's own temp root (the
    // covering .nuget throwaway as the effective root, closed with the run
    // tree, RunTreeClosure); and a root Prepare holds to its own spelling
    // (RestoreHomeBinds.HoldsPackagesRootToItsSpelling), which refuses the
    // link there, so the run keeps that refusal. An unresolvable real
    // $HOME counts as reached, fail closed.
    private static bool RealPackagesRootOpenOutsideTheHome(BuildRequest request, string runDir, RestoreHome home, string realPackagesRoot)
    {
        if (PathHelper.ResolveFinal(home.Home) is not { Length: > 0 } realHome)
        {
            return true;
        }

        if (PathEqualsOrUnder(realPackagesRoot, realHome) || RestoreHomeBinds.HoldsPackagesRootToItsSpelling(request, home.Home, runDir))
        {
            return false;
        }

        return !UnderAClosedMount(request, home, realPackagesRoot);
    }

    // Whether a real path lies under a mount every sandbox closes with a
    // tmpfs, or in the run's own temp roots (Trust.RunTempRoot, TempRoot;
    // a packages root there is the run's per-run throwaway, the covering
    // .nuget one as the effective root): GateToolDirectories.UnderAClosedMount,
    // shared with the arch tool plans since #1508.
    private static bool UnderAClosedMount(BuildRequest request, RestoreHome? home, string realPath) =>
        GateToolDirectories.UnderAClosedMount(realPath, RunTempRoots(request), home?.Home);

    // The run's own temp roots the gate store exemption reads (#1506).
    private static string?[] RunTempRoots(BuildRequest request) => [request.Trust.RunTempRoot, request.TempRoot];

    // #1506 (the Opus final review's MAJOR): the real stores whose gate
    // tool folders the plan binds read-only (BuildSandbox.GateStores): the
    // running tool's own store (GateToolDirectories.InstalledStore; none
    // from a bin/ dev build) and the packages root when its gate ids are
    // bound (PackagesRootGateIdsReached), so the argument builder mounts
    // each store and the folders above it on themselves and no rename of
    // an ancestor can move a store away and leave a planted one at its
    // spelling. A store in the run's temp roots or under a closed tmpfs
    // needs none (GateToolDirectories.StoresToPin, shared with the arch
    // tool plans since #1508); null when no store is left.
    private static IReadOnlyList<string>? GateStores(BuildRequest request, string runDir, RestoreHome? home)
    {
        List<string> stores = [];
        if (GateToolDirectories.InstalledStore(AppContext.BaseDirectory) is { } toolStore)
        {
            stores.Add(toolStore);
        }

        if (PackagesRootGateIdsReached(request, runDir, home))
        {
            stores.Add(GateToolDirectories.RealStore(request.Trust.PackagesRoot));
        }

        return GateToolDirectories.StoresToPin(stores, RunTempRoots(request), home?.Home);
    }

    // #1506 (the Opus final review's minor 1): the placeholders are the
    // entries of the plan's own read-only list (computed once, by
    // ReadOnlyPaths) that name a gate id folder of the packages root and
    // are not there yet; ForRestore creates exactly those.
    private static string[] PlaceholderEntries(BuildRequest request, IReadOnlyList<string> readOnlyPaths) =>
        [.. PlannedGateIdFolders(request, readOnlyPaths).Where(folder => !Path.Exists(folder) && new FileInfo(folder).LinkTarget is null)];

    // D-8 (#1220): the restore's packages root outside $HOME is bound
    // writable as it is, so it must not be, or contain, a private base
    // root of the gate's own probe chain (a cache root outside $HOME,
    // GateNuGetConfig.WritableRootOverProbeBase): the restore could plant
    // a nuget.config there that answers the next run's probe. The roots
    // under $HOME are RestoreHomeBinds' own refusal (#1064). No home (the
    // probe and the pre-#962 callers) and an empty root (failed trust)
    // check nothing, like RequireNotCoveringHome.
    private static void RequireNotOverTheProbeBase(string? root, RestoreHome? home, string sandboxSubject)
    {
        if (home is null || string.IsNullOrEmpty(root))
        {
            return;
        }

        if (GateNuGetConfig.WritableRootOverProbeBase(root) is not { } reason)
        {
            return;
        }

        throw new BuildSandboxException(
            $"sandbox writable root {root} (the packages root) {reason}; {sandboxSubject} would let the restore plant a nuget.config that answers the gate's probe on the next run; move the packages folder (point NUGET_PACKAGES at a folder outside the gate's own cache root) (decision 0009, #1064, #1220)");
    }

    // M-1 (#962 review, fail closed as proposed): a writable root that
    // EQUALS $HOME or is an ANCESTOR of it must never reach a sandbox's
    // argument list - a later --bind at the same or a shallower path
    // covers every earlier mount below it, so the writable bind would sit
    // on top of the read-only $HOME and make all of $HOME writable.
    // Checked at plan time, in the guarded adds; the restore ran it from
    // #962, and since #1023 the build plan passes the run's home too and
    // refuses its own writable roots the same way. The shape of the
    // message is the one both plans share; the sandbox it names is the
    // one that throws it (`sandboxSubject`), so the build's refusal does
    // not speak for the restore.
    private static void RequireNotCoveringHome(string? root, string what, RestoreHome? home, string sandboxSubject) =>
        SandboxHomeGuards.RequireNotCoveringHome(root, what, home, sandboxSubject);

    // #1070's delta MAJOR, fail closed on the PLAN side: the build
    // working directory is the process cwd, captured verbatim before the
    // target resolution (CliTargetRoot.ResolveEntryAsync) and bound
    // writable by BOTH plans - the same directory serves the build and
    // the restore - while every other writable root is already guarded
    // (the repository can never sit at or inside a trusted root,
    // TrustRoots' ValidateRoot refuses both directions; the run directory
    // is the gate's own fresh tree; the restore's kept writable home
    // roots are writable on purpose and refusal-guarded by
    // RestoreHomeBinds). A cwd at or inside a read-only root of the plan
    // - the packages root, the SDK root, the tool directory, a NuGet
    // chain entry: ~/.nuget/packages/<pkg>/<ver>, ~/.dotnet/sdk/<ver> -
    // with an absolute target elsewhere puts a writable --bind INSIDE a
    // subtree the plan protects read-only, and BuildSandboxArguments'
    // #1070 skip then DROPS the covering read-only bind inside the
    // read-only $HOME (outside it the builder throws): the trusted
    // folder is writable through the working directory, silently - the
    // build keeps working. The plan refuses such a working directory
    // instead (the BuildSandboxException the plan builders' callers map
    // to SY-SANDBOX, exit 2 before any sandbox starts). The repository
    // exemption keeps the legitimate layouts working: a working
    // directory INSIDE the repository covers nothing the plan could
    // refuse, and one outside every read-only root refuses nothing. The
    // list walk skips the $HOME entry itself - a writable root nested
    // inside the read-only $HOME is the sanctioned layout (a checkout
    // under $HOME), not a refusal. The two trust roots get their own
    // axes besides the walk because the lists legitimately omit them:
    // the restore never binds the packages root read-only (outside $HOME
    // it WRITES it, and PlanKeepsPackagesRootReadOnly gates the axis on
    // the shapes where the plan really keeps the root protected), the
    // build's covering case serves the packages root through the
    // $HOME/.nuget echo instead of a list entry, and the SDK root rides
    // the walk in both lists anyway - its axis only sharpens the
    // message's label. The EQUALITY case reaches the walk too: a
    // read-only root that IS the working directory (a NuGet chain entry
    // that names it) stays in the plan's read-only list - the
    // known-root filter skips only a bind STRICTLY under the working
    // directory (IsExtraBindCovered), because the working directory's
    // own writable bind would shadow a read-only bind at the very same
    // path - so the walk sees it and refuses the working directory that
    // equals it.
    private static void RequireWorkingDirectoryOutsideReadOnlyRoots(BuildRequest request, string runDir, RestoreHome? home, bool restore, IReadOnlyList<string> readOnlyPaths, string sandboxSubject)
    {
        string workingDirectory = request.BuildWorkingDirectory;
        if (PathEqualsOrUnder(workingDirectory, request.RepositoryRoot))
        {
            return;
        }

        if (PlanKeepsPackagesRootReadOnly(request, home, restore)
            && PathEqualsOrUnder(workingDirectory, request.Trust.PackagesRoot))
        {
            throw new BuildSandboxException(ReadOnlyWorkingDirectoryMessage(workingDirectory, request.RepositoryRoot, request.Trust.PackagesRoot, "the packages root", sandboxSubject));
        }

        if (PathEqualsOrUnder(workingDirectory, request.Trust.NetCoreRoot))
        {
            throw new BuildSandboxException(ReadOnlyWorkingDirectoryMessage(workingDirectory, request.RepositoryRoot, request.Trust.NetCoreRoot, "the SDK root", sandboxSubject));
        }

        foreach (string path in readOnlyPaths)
        {
            if ((home is null || !string.Equals(path, home.Home, TrustRoots.PathComparison))
                && PathEqualsOrUnder(workingDirectory, path))
            {
                throw new BuildSandboxException(ReadOnlyWorkingDirectoryMessage(workingDirectory, request.RepositoryRoot, path, "a read-only root of this plan", sandboxSubject));
            }
        }

        RequireWorkingDirectoryOutsideTheRealHome(workingDirectory, runDir, home, sandboxSubject);
    }

    // #1023 (the Opus final of PR #1212, MAJOR 2): the working directory is
    // bound writable as it is, so one under the real $HOME that is neither
    // inside the repository (the caller returned already) nor inside the
    // run's own temp root would make a real-$HOME path writable
    // (`cd ~/.local/bin && sy11a-lint check /abs/repo` plants a bwrap that
    // outlives the run). The plan refuses it, naming the path; the two
    // sanctioned writable places under $HOME are the repository and the
    // per-run directory. A working directory that equals $HOME or contains
    // it is RequireNotCoveringHome's, earlier.
    private static void RequireWorkingDirectoryOutsideTheRealHome(string workingDirectory, string runDir, RestoreHome? home, string sandboxSubject)
    {
        if (home is null)
        {
            return;
        }

        // One real spelling (#1043): the working directory is a real path
        // (getcwd) while $HOME is the unresolved environment value, so the
        // two are compared as written AND resolved; a path that cannot be
        // resolved is refused, naming the one that did not resolve (#1220).
        string? realWorkingDirectory = PathHelper.ResolveFinal(workingDirectory);
        string? realHome = PathHelper.ResolveFinal(home.Home);
        if (realWorkingDirectory is null || realHome is null)
        {
            string unresolved = realWorkingDirectory is null
                ? $"the build working directory {workingDirectory}"
                : $"$HOME ({home.Home})";
            throw new BuildSandboxException(
                $"{unresolved} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {sandboxSubject} cannot prove the build working directory {workingDirectory} lies outside $HOME (decision 0009, #1043)");
        }

        if (!PathEqualsOrUnder(workingDirectory, home.Home) && !PathEqualsOrUnder(realWorkingDirectory, realHome))
        {
            return;
        }

        string? realRunDir = PathHelper.ResolveFinal(runDir);
        if (PathEqualsOrUnder(workingDirectory, runDir)
            || (realRunDir is not null && PathEqualsOrUnder(realWorkingDirectory, realRunDir)))
        {
            return;
        }

        throw new BuildSandboxException(
            $"the build working directory {workingDirectory} lies under $HOME ({home.Home}) but neither inside the repository nor inside the run directory; {sandboxSubject} would make a real $HOME path writable. Run from the repository or from outside $HOME (decision 0009, #1023)");
    }

    // Whether THIS plan keeps the packages root protected read-only (see
    // the guard above): the build always does - the real bind outside the
    // covering case, the $HOME/.nuget echo in it; the restore does only
    // through the read-only $HOME, and only while nothing it mounts
    // writable covers the root (a covering throwaway, or a kept
    // configured root - the shapes where writing the root is the
    // restore's own job).
    private static bool PlanKeepsPackagesRootReadOnly(BuildRequest request, RestoreHome? home, bool restore)
    {
        if (!restore)
        {
            return true;
        }

        return home is not null
            && PathEqualsOrUnder(request.Trust.PackagesRoot, home.Home)
            && home.PackagesThrowaway is null
            && !CoveredByKeptWritableRoot(request.Trust.PackagesRoot, home);
    }

    // Whether one of the restore's kept writable home roots (#1033)
    // already covers the path: a root at or under it is writable by
    // design, so the plan makes no read-only claim about it. Null (a
    // hand-built value) counts as empty, the value's own convention.
    private static bool CoveredByKeptWritableRoot(string path, RestoreHome home)
    {
        foreach (string root in home.WritableHomeRoots ?? [])
        {
            if (PathEqualsOrUnder(path, root))
            {
                return true;
            }
        }

        return false;
    }

    // The one refusal shape for a working directory at or inside a
    // read-only root (#1070): it names the covered WRITABLE root (the
    // working directory itself), the read-only path it lies at or inside
    // and the repository it lies outside, the fix - and, through
    // `sandboxSubject`, the SANDBOX whose plan refuses, the M-1 shape:
    // the build's refusal names the build sandbox, the restore's the
    // restore, and neither speaks for the other.
    private static string ReadOnlyWorkingDirectoryMessage(string workingDirectory, string repositoryRoot, string path, string what, string sandboxSubject) =>
        $"sandbox writable root {workingDirectory} (the build working directory) lies at or inside {path} ({what}) and outside the repository {repositoryRoot}; {sandboxSubject} cannot keep {path} protected and bind the working directory writable under it at once - run the gate from inside the repository or from any working directory outside {path} (decision 0009, #1070)";

    // Trust roots are empty strings when trust failed, and the profile paths
    // are null outside profile mode; an empty path must never reach the
    // sandbox builder (bwrap would bind "" and BuildSandboxArguments would
    // fail on the wrong path).
    private static void AddWhenNotEmpty(List<string> paths, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        paths.Add(Canonical(path));
    }

    // One spelling for every comparison and bind (#1043): an absolute path is
    // collapsed (GetFullPath folds "//", "." and, lexically, ".." segments;
    // every input here is already a full path, so no working directory is
    // involved) and loses its trailing separators, but the file system root keeps its one separator,
    // so "/x/tool/" and "/x/tool" are the same entry and "//" is "/".
    private static string Canonical(string path)
    {
        string full = Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string? DirectoryName(string? path) =>
        string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);

    // #1369 S3-2: the gate's installed tool folders beside this tool
    // (GateToolDirectories: every version of sy11a.{lint,arch,test,docs,git,opsec}
    // in the tool's store; none from a bin/ dev build), read-only in both
    // plans so a restore or build cannot plant code the next gate run
    // executes where the store lies outside the read-only $HOME. A folder
    // reached through a link, or one that is or contains a writable root
    // of the plans, is refused (SY-SANDBOX). The Opus review's MAJOR on
    // #1369 S3-2: the restore binds an outside-$HOME packages root
    // writable, so the gate's ids under Trust.PackagesRoot (local tools)
    // are bound read-only too, whatever layout this tool runs from; a
    // relative root adds none here (RequireFullyQualifiedSpellings refuses it).
    // The review minor on that fix (fail-closed over-refusal) kept them off
    // a root the read-only $HOME, or the .nuget throwaway, already covers.
    // The security review on that minor: gating on the outside-$HOME
    // predicate alone failed open, since a root at or under a configured
    // writable home root (a NUGET_PACKAGES under $HOME, RestoreHomeBinds)
    // is bound writable by the restore too and its sy11a.* ids stayed
    // writable. The delta review on that fix found a second fail-open: a
    // root under $HOME and strictly under the repository or the build
    // working directory (~/src/repo/.packages via NUGET_PACKAGES or the
    // repository's globalPackagesFolder) is skipped as a writable home root
    // (RestoreHomeBinds, UnderAWritableRootOfThePlan) yet stays writable
    // through the repository bind, so its ids stayed writable too. They are
    // now added whenever a writable root of the restore plan reaches the
    // root, by spelling or real path (AWritableRootReachesPackagesRoot).
    // #1510, #1511: a global or `--tool-path` layout's `<path>` is bound
    // read-only as a whole too (GateToolDirectories.ToolPathFolder, shared
    // with the arch tool plans), so the gate's launcher shims there and the
    // gate ids absent from its `.store` stay read-only where `<path>` lies
    // outside the read-only $HOME; one under it needs none.
    // #1513: a local layout's store that is not the packages root (a local
    // tool restored with another NUGET_PACKAGES) is bound read-only as a
    // whole where nothing else holds it (GateToolDirectories.LocalStoreFolder,
    // shared with the arch tool plans), in both plans, so a gate id absent
    // from it cannot be created there; the packages root itself keeps the
    // binds and #1506 placeholders above. A local store that is no packages
    // root the run knows (HostPackagesRoot.KnownRoots: the packages root,
    // NUGET_PACKAGES, `<real $HOME>/.nuget/packages`) is refused: a global
    // layout launched as `dotnet <dll>` through a `.store` link reads so.
    private static void AddGateToolFolders(List<string> paths, BuildRequest request, string runDir, RestoreHome? home, string sandboxSubject)
    {
        string[] writable = GateToolWritableRoots(request, runDir, home);
        IReadOnlyList<string> inPackagesRoot = PackagesRootGateIdsReached(request, runDir, home)
            ? GateToolDirectories.ReadOnlyFoldersIn(request.Trust.PackagesRoot, writable, sandboxSubject)
            : [];
        IReadOnlyList<string> toolPath = GateToolDirectories.ToolPathFolder(AppContext.BaseDirectory, Environment.ProcessPath, writable, RunTempRoots(request), home?.Home, sandboxSubject);
        IReadOnlyList<string> localStore = GateToolDirectories.LocalStoreFolder(AppContext.BaseDirectory, request.Trust.PackagesRoot, HostPackagesRoot.KnownRoots(request.Trust.PackagesRoot, home?.Home), writable, RunTempRoots(request), home?.Home, sandboxSubject);
        foreach (string folder in toolPath.Concat(localStore).Concat(GateToolDirectories.ReadOnlyFolders(AppContext.BaseDirectory, writable, sandboxSubject)).Concat(inPackagesRoot).Distinct(StringComparer.Ordinal))
        {
            AddWhenNotEmpty(paths, folder);
        }
    }

    // #1506: the restore-shaped list (no packages root: ForRestore,
    // RestoreReadOnlyPaths - the writable-home-root refusals, the retry's
    // recheck, and through the restore plan the graph read) ends with the
    // placeholders, so every guard and every sandbox of the restore judges
    // and binds one list. The build's list binds the packages root
    // read-only itself and needs none.
    private static void AddGateIdPlaceholders(List<string> paths, BuildRequest request, string runDir, bool includePackagesRoot, RestoreHome? home, string sandboxSubject)
    {
        if (includePackagesRoot)
        {
            return;
        }

        paths.AddRange(GateIdPlaceholders(request, runDir, home, sandboxSubject));
    }

    // #1506: the restore's placeholders for the gate ids ABSENT under a
    // packages root a writable root of the plan reaches (the predicate
    // AddGateToolFolders applies to the ids that are there):
    // `<packagesRoot>/<id>` (the root's real path), refused when one is or
    // contains a writable root (GateToolDirectories.AbsentFoldersIn).
    // The restore's read-only list carries them (AddGateIdPlaceholders)
    // and ForRestore creates them empty after every refusal, so the
    // restore cannot create a gate tool folder there, and the retry,
    // which reuses the plan, binds them too.
    // A repository that restores a gate id as a package (#1505) then fails
    // closed. None when the root is not reached, or not fully qualified,
    // and none for a root the restore home's preparation refuses anyway
    // (PackagesRootRefusedByTheHome): the placeholders must not change
    // the refusal such a layout gets.
    private static IReadOnlyList<string> GateIdPlaceholders(BuildRequest request, string runDir, RestoreHome? home, string sandboxSubject)
    {
        return PackagesRootGateIdsReached(request, runDir, home) && !PackagesRootRefusedByTheHome(request, runDir, home)
            ? GateToolDirectories.AbsentFoldersIn(request.Trust.PackagesRoot, GateToolWritableRoots(request, runDir, home), sandboxSubject)
            : [];
    }

    // #1506: a packages root whose real path cannot be resolved, or is not
    // its own spelling, under a home RestoreHomeBinds.Prepare holds it to
    // (RestoreHomeBinds.HoldsPackagesRootToItsSpelling): Prepare refuses
    // the run (#1379, #1409), so no sandbox of the plan starts, and
    // placeholders under its real path would only swap that refusal for a
    // read-only-path one. With no home (a hand-built plan) or a root the
    // home does not hold to it, the placeholders stay, fail closed.
    private static bool PackagesRootRefusedByTheHome(BuildRequest request, string runDir, RestoreHome? home)
    {
        if (home is null || !RestoreHomeBinds.HoldsPackagesRootToItsSpelling(request, home.Home, runDir))
        {
            return false;
        }

        string packagesRoot = request.Trust.PackagesRoot;
        return PathHelper.ResolveFinal(packagesRoot) is not { Length: > 0 } real
            || !string.Equals(Path.TrimEndingDirectorySeparator(real), Path.TrimEndingDirectorySeparator(Path.GetFullPath(packagesRoot)), StringComparison.Ordinal);
    }

    // Whether the gate ids under Trust.PackagesRoot are bound (and, #1506,
    // the absent ones held by a placeholder): a fully qualified root a
    // writable root of the restore plan reaches (AWritableRootReachesPackagesRoot).
    private static bool PackagesRootGateIdsReached(BuildRequest request, string runDir, RestoreHome? home)
    {
        string packagesRoot = request.Trust.PackagesRoot;
        return !string.IsNullOrWhiteSpace(packagesRoot)
            && Path.IsPathFullyQualified(packagesRoot)
            && AWritableRootReachesPackagesRoot(request, runDir, home, OtherGateToolWritableRoots(request, runDir, home));
    }

    // The writable roots no gate tool folder may be or contain: the plan's
    // other writable roots and the packages root itself.
    private static string[] GateToolWritableRoots(BuildRequest request, string runDir, RestoreHome? home) =>
        [.. OtherGateToolWritableRoots(request, runDir, home), request.Trust.PackagesRoot];

    // The repository, the build working directory, the run directory and
    // the configured writable home roots.
    private static string[] OtherGateToolWritableRoots(BuildRequest request, string runDir, RestoreHome? home) =>
        [request.RepositoryRoot, request.BuildWorkingDirectory, runDir, .. home?.WritableHomeRoots ?? []];
}
