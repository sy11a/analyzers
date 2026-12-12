using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Decision 0009 as amended 2026-10-28 (#962): the preparation of the
// restore sandbox's $HOME, run once per run BEFORE the restore's bwrap
// starts. BuildSandboxStage.PrepareAsync calls Prepare inside its
// BuildSandboxException catch, so every failure below is the SY-SANDBOX
// exit-2 condition, fail closed, with the path and the reason named - a
// mount point that cannot be created or seeded, or a bind the validator
// refuses, never falls back to a writable real directory and never drops
// the read-only $HOME bind instead.
//
// The law in short: the real $HOME is READ-ONLY in the restore sandbox,
// always - warm and cold alike - so repository code in the restore can
// persist nothing in it (#961's cross-run plant); what a restore may write
// goes to per-run THROWAWAY directories under the run directory, deleted
// with the run, so nothing a restore writes survives it; a warm path gets
// NO bind, and only the three paths the amendment names may get a
// throwaway - everything else under $HOME, ~/.local/bin included, is
// read-only to the restore. The three paths:
//   $HOME/.dotnet             the CLI's first-time-use state;
//   $HOME/.nuget              the user NuGet.Config and the packages;
//   $HOME/.local/share/NuGet  the HTTP cache and the migrations marker.
//
// "Warm" is a presence test on the host's real state, per path (the lab of
// 2026-10-28): .dotnet is warm when it holds the CLI's first-use marker
// files, .nuget when the user NuGet.Config AND the global packages folder
// exist, .local/share/NuGet when it holds the HTTP cache. Twice measured,
// a restore on a warm host writes nothing under $HOME at all and succeeds
// on a fully read-only $HOME. A path whose state is absent or partial at
// that level gets a throwaway, and the accepted cost is that such a
// restore re-downloads into the throwaway every run, because the gate
// never warms the real caches. The re-download replaces the copy: the
// seed holds ONLY the decision-named state (m-7, #962 review) - the CLI's
// first-use marker files, the user NuGet.Config, the migrations marker -
// never a whole .nuget or .dotnet tree, so no multi-gigabyte copy lands in
// the run directory on every run. The HTTP cache itself is NEVER copied
// (decision 0009, #1065): not on the warm path (the R2' overlay of the
// real cache, or the empty fallback throwaway), and not on the cold path
// either - a cache that appears between the warmth test and the seed
// simply stays invisible in the throwaway, and NuGet re-fetches (the
// accepted cost).
//
// The one exception to "everything else under $HOME is read-only" besides
// the throwaways (#1033, ruling the #962 amendment always meant): ONLY
// the CONFIGURED/effective packages root - whatever NUGET_PACKAGES or the
// settings resolved to, Trust.PackagesRoot - when it sits under $HOME and
// OUTSIDE the three throwaway paths, gets a REAL writable bind at its own
// path, not a throwaway. The 2026-10-18 amendment's rule ("only the
// packages folder, the repository, the build's working directory and the
// run directory are writable" in the restore) meant exactly this root:
// a configured packages root is working cache the restore populates -
// repopulated and hash-checked per the closure rules, read back through
// the host spelling by the post-restore closure check and the build's
// read-only bind - not the executed home state the three throwaway paths
// stand in for, so read-only-ing it broke every configured layout under
// $HOME (the local-ci failure, #1033). The default ~/.nuget keeps the
// throwaway machinery untouched - only a root outside the three paths
// gets the writable bind, so a warm real .nuget stays read-only by the
// amendment's measured law and a cold one keeps its throwaway. TMPDIR is
// NOT a candidate (R1, #1033's rulings round): a writable TMPDIR under
// $HOME would hold the gate's OWN run tree - CheckCommand puts the run
// temp root at TMPDIR/sy11a-lint-<guid>, with sy11a.inject.props, the
// inject globalconfig, the demoted configs, the house-rules dir, tool/
// and profile/ - and though those are bound read-only individually, the
// temp root itself is not a mount point: sandboxed repository code could
// rename the tree inside a writable TMPDIR and put a forged one at the
// same path, and the host gate and the later build sandbox would read
// the forged inject/policy - analyzers off, the gate bypassed; it would
// also expose concurrent runs' temp dirs and the host tool caches in
// TMPDIR ($TMPDIR/.net).
//
// Every candidate root, configured or not, is refusal-guarded at plan
// time, fail closed with SY-SANDBOX naming the reason (R1/R3): a root
// that EQUALS or CONTAINS one of the three throwaway paths, the
// restore's own throwaway root, the run's temp root, the repository or
// any read-only path of the plan, a root that is, contains or lies
// under one of the executed-state directories the deny-list names -
// ~/.local/bin, ~/.local/share/systemd, ~/.config, ~/.ssh (R3: a root
// like ~/.local would make ~/.local/bin and the real ~/.local/share/NuGet
// writable) - never mounts. The guard is for the roots that would REALLY
// be bound writable (#1072): a candidate that gets NO writable bind - it
// lies under a throwaway path or under a writable root of the plan -
// covers nothing, so it is skipped before the refusals; the default
// layout (the packages root under ~/.nuget, the tool inside it) is such
// a candidate, and the read-only-path refusal would have failed every
// default-layout run closed.
//
// A root that is, or contains, a directory of the gate's own probe chain
// - the private base root the dotnet nuget locals probe runs under and
// the cache root above it (#1064: a writable root there would let the
// restore plant a nuget.config that answers the probe of the next run) -
// never mounts. The comparison is on the real paths (the links resolved,
// the `..` collapsed), so a root spelled differently but standing in the
// same directory is refused as well.
//
// The warm HTTP cache (#1033, ruling (b) of PR #1037, amended by R2'):
// a WARM .local/share/NuGet gets no throwaway of the three, and left
// read-only it broke every restore whose sources answer NuGet's audit -
// the vulnerability-data refresh writes through the HTTP cache - but a
// REAL writable bind would persist unhashed content the operator's own
// later restores read. So the http-cache directory ALONE gets a per-run
// private view at its own path ($HOME/.local/share/NuGet/http-cache), in
// one of TWO shapes, decided here once per run:
//   - the OVERLAY (R2', the primary shape): the real cache becomes a
//     bwrap overlay - `--overlay-src <realCache> --tmp-overlay
//     <realCache>` - the read-only lower layer, the restore's writes
//     going to an invisible tmpfs upper layer. NOTHING is copied,
//     nothing persists, links resolve inside the sandbox. Gated on
//     bwrap >= 0.11.0 (read once per run off `bwrap --version` of the
//     resolved bwrap path the sandbox decision carries) AND a setup
//     probe that mounts the overlay flags successfully.
//   - the FALLBACK: an EMPTY, unseeded per-run throwaway at the same
//     path, mounted through the throwaway machinery - NuGet
//     re-downloads into it, and NOTHING is copied from the real cache.
//     The R2 seed copy is deleted (finding 1 of the delta review): no
//     CopyTree, no seed sources, no type walk on the warm cache - the
//     gate opens nothing in the real cache either way.
// The migrations marker keeps the real read-only tree: on a
// non-warm host the throwaway covers the whole .local/share/NuGet path
// - its own http-cache is writable inside it, and no extra bind lands
// there - and on a warm host the real marker exists and no migration
// is pending.
//
// The cover is decided HERE, once per run, and mounted by BOTH sandboxes
// (#1070): the restore's own, and the build's - the build's dotnet
// invocation does an implicit restore, and NuGet's vulnerability-index
// refresh writes the same cache; under the build's read-only $HOME that
// write is refused (EROFS), the restore exits 1 and the gate retries it.
// The build plan reuses this decision (BuildSandboxPlan.BuildPlanHome)
// and the argument builder reuses this stage's mount
// (BuildSandboxArguments.ThrowawayBinds), so the rule is not written a
// second time and the two sandboxes can never disagree on the shape.
//
// Warm paths are link-checked too (M-2, #962 review): a ro-bind does not
// follow symlinks, so a warm path that passes its presence test through a
// link (a warm ~/.nuget -> /big-disk/.nuget) would leave every restore
// write landing on the link's target through the --dev-bind / / -
// outside every protection. $HOME itself must be a real directory, every
// component below $HOME down to each of the three paths must be
// link-free (warm and cold alike), and the restore plan link-checks its
// read-only destinations under $HOME the same way (BuildSandboxPlan).
//
// The seed copy touches REGULAR FILES only (M-4, #962 review): a regular
// file is copied - a link through to its REGULAR target, as bytes - and
// anything else (a link to a FIFO, device or socket, or such an entry
// itself) is SKIPPED, never opened, because CopyTo on a FIFO blocks the
// gate on the host peer and on /dev/zero fills the run directory's disk.
// .NET's own attributes cannot tell those entries from regular files, so
// the classification is the trusted /usr/bin/find (SandboxBindValidator.
// FindZeroSeparated). A skipped entry is named nowhere; if the restore
// later needs it, it fails read-only, visibly.
internal static class RestoreHomeBinds
{
    // What the seed of one non-warm path holds (m-7): only the
    // decision-named state, never the whole real tree.
    private enum SeedKind
    {
        // .dotnet: the CLI's first-use marker files, and nothing else.
        FirstUseSentinels,

        // .nuget: the user NuGet.Config (the config chain's user level),
        // and nothing else - the packages are re-downloaded.
        UserNuGetConfig,

        // .local/share/NuGet: the Migrations marker tree, and nothing
        // else. The marker is not re-downloadable state: a throwaway
        // without it is a pending migration, and with the host SDK at
        // 10.0.113 a pending migration takes NuGet's NuGet-Migrations
        // mutex, whose /run/user/<uid> backing store the sandbox's
        // pre-existing tmpfs closes (/run/user then, all of /run since #1465) - the restore dies MSB4018
        // into SY-BUILD (m62f's finding, #962). The HTTP cache is NOT
        // seeded (decision 0009, #1065): the cache is never copied, so a
        // cache that appears between the warmth test and the seed is
        // simply not visible in the throwaway - NuGet re-fetches, the
        // accepted cost.
        MigrationsMarker,
    }

    // The name of the one candidate writable home root in a refusal
    // (ConfiguredWritableRootCandidates, RealPathOf).
    private const string CandidateName = "the packages root";

    // The restore's throwaway root under the temp root (Prepare).
    private const string ThrowawayRootName = "restore-home";

    // #1415: the wording of the throwaways' own-spelling refusals (RequireThrowawaysResolveAsSpelled).
    private const string ThrowawayRootWhat = "the restore's throwaway root";

    private const string ThrowawayRootUse = "the restore sandbox never binds the throwaway root itself, but it binds every throwaway under it writable by a spelling through it in every sandbox of the plan";

    private const string ThrowawaySourceUse = "the restore sandbox binds the throwaway writable by that spelling in every sandbox of the plan";

    private const string PlanTimeRemedy = "at plan time a link lies on the run's temp root as the caller spelled it, or was planted under it while the plan was made; set TMPDIR to a directory the restore sandbox closes, under /tmp or the read-only $HOME, reached without links (#1415)";

    // #1417 (m1): the outside-$HOME packages root's spelling refusal before
    // it is created, worded as the plan's own (#1409, BuildSandboxPlan).
    private const string OutsidePackagesRootUse = "the restore sandbox binds it writable by that spelling in every sandbox of the plan";

    // #1417 (m1): the outside-$HOME packages root and the ancestors made
    // with it are the user's own (0700, owner-only).
    private const UnixFileMode OutsidePackagesRootMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const string RecheckRemedy = "the gate's own run tree holds no link, so one there was planted; set TMPDIR to a directory the restore sandbox closes, under /tmp or the read-only $HOME (#1415)";

    // The .local path under $HOME - the third of the three, the one whose
    // WARM state gets the http-cache child's per-run cover (the R2' shape,
    // PrepareWarmHttpCache). Named once, above the paths that use it, so
    // the cover's test names the PATH it is about - not the seed kind that
    // happens to ride on it.
    private static readonly string _localShareNuGetRelative = Path.Combine(".local", "share", "NuGet");

    // The three paths, in the decision's order. Relative is under $HOME;
    // What names the state the throwaway stands in for (and lands in every
    // fail-closed message); Warm is the presence test above, run against
    // the host's real state before the sandbox starts; Seed is what the
    // throwaway is seeded with (m-7).
    private static readonly HomePath[] _paths =
    [
        // Warm when the CLI's first-use marker files are there: the CLI
        // writes one "<version>.dotnetFirstUseSentinel" per product
        // version after the first-run experience, so any one of them says
        // the first-use writes are done.
        new(".dotnet", "the CLI's first-time-use state", static (path, _) =>
            Directory.Exists(path) && Directory.EnumerateFiles(path, "*.dotnetFirstUseSentinel").Any(),
            SeedKind.FirstUseSentinels),

        // Warm when the user NuGet.Config (the config chain's user level,
        // which the CLI writes on first use) and the global packages folder
        // (the run's trust root: NUGET_PACKAGES or the dotnet default)
        // both exist - the two things a first restore would create.
        new(".nuget", "the user NuGet.Config and the packages", static (path, request) =>
            File.Exists(Path.Combine(path, "NuGet", "NuGet.Config"))
            && !string.IsNullOrEmpty(request.Trust.PackagesRoot)
            && Directory.Exists(request.Trust.PackagesRoot),
            SeedKind.UserNuGetConfig),

        // Warm when the HTTP cache directory is there; the throwaway it
        // gets is seeded with the migrations marker alone (#1065 - the
        // cache itself is never copied). A read-only cache would cost the
        // restore only its cache (best-effort, no diagnostic), but a
        // MISSING one costs the 50 "Failed to download" retries and the
        // NU1900 the lab saw, so it gets a throwaway.
        new(_localShareNuGetRelative, "the HTTP cache and the migrations marker", static (path, _) =>
            Directory.Exists(Path.Combine(path, "http-cache")),
            SeedKind.MigrationsMarker),
    ];

    // The executed-state directories of R3's deny-list (#1033's rulings
    // round), relative to $HOME: a writable home root equal to,
    // containing or under any of them would hand the restore write
    // access to state a later gate run - or the operator - executes:
    // ~/.local/bin (the user's PATH), ~/.local/share/systemd (the user
    // units), ~/.config, ~/.ssh. Host-only input (the environment and
    // the user's home, not the repository), but the candidate roots are
    // configured, so the check fails closed rather than trimming the
    // root.
    private static readonly string[] _executedStateDirectories =
    [
        Path.Combine(".local", "bin"),
        Path.Combine(".local", "share", "systemd"),
        ".config",
        ".ssh",
    ];

    // The restore sandbox's $HOME plan: the resolved real $HOME (bound
    // read-only, always) plus one throwaway bind per non-warm path, in the
    // decision's order, and - when one of them covers the run's packages
    // root - the covering bind and the EFFECTIVE packages root it implies
    // (M-3, see EffectivePackages). Since #1033 the plan also carries the
    // ONE CONFIGURED writable root under $HOME (the packages root, alone -
    // TMPDIR is no candidate, R1), validated and materialized here so the
    // restore's writable bind finds its mount point, and - when
    // .local/share/NuGet is warm - the http-cache directory's own per-run
    // private view (R2': the OVERLAY of the real cache when the resolved
    // bwrap can mount it - `bubblewrapPath` - else the EMPTY, unseeded
    // throwaway; nothing is copied either way). The throwaway directories
    // live under <tempRoot>/restore-home and die with the run; nothing a
    // restore writes survives it. The root itself is recorded on the
    // returned value (ThrowawayRoot) so the BUILD plan can close its
    // source spelling with an identity read-only bind (#962, the Opus
    // final round - see BuildSandboxPlan.For); it stays null when no
    // throwaway exists to close (a fully warm run - since R2' the warm
    // http-cache's EMPTY fallback throwaway counts as one, while its
    // OVERLAY leaves nothing under the root to close and does not count).
    // `bubblewrapPath` is the bwrap full path the sandbox decision
    // resolved once (#951): the R2' version gate reads `bwrap --version`
    // of that one path and probes the overlay mount with it, once per
    // run; null (a hand-built caller) skips the gate and always takes the
    // empty-throwaway fallback - it never weakens a guard. `network` is the
    // same decision's setpriv, unshare and pasta (#1438 part b): the overlay is the
    // restore's mount, so its probe runs under the restore's own network
    // chain; null (a hand-built caller) probes the plain sandbox
    // (--unshare-net), and the real restore still fails closed on a mount
    // its own shape cannot make. `tempRoot` is
    // the run's OWN
    // directory (BuildRequest.TempRoot) - M-3, f8: the throwaway is the
    // run's effective packages root for the WHOLE run, so it must outlive
    // the build retry; the pipeline resets the per-attempt build directory
    // between its two build attempts, and a throwaway under it would be
    // deleted with the run's packages before the retry's build sandbox
    // mounts it. It is NOT that per-attempt directory - the name says so,
    // and BuildSandboxStage fails the run closed if a throwaway ever
    // lands under it. `runDirectory` IS that per-attempt build directory
    // (the plan's run directory, the one WritablePaths binds): the
    // already-writable skip of the candidacy compares against it (item 3,
    // #1033's rulings round), and R1's read-only refusal needs the plan's
    // read-only list, computed through BuildSandboxPlan with the
    // throwaways this run made. Null (a hand-built caller) only weakens
    // those two lookups, never a guard.
    internal static RestoreHome Prepare(BuildRequest request, string tempRoot, string? runDirectory = null, string? bubblewrapPath = null, RestoreNetworkPrograms? network = null)
    {
        string home = ResolveHome();

        // #1379: the run's temp root must not equal or lie under a writable
        // bind of the restore or the build plan (the repository, the build
        // working directory, a packages root outside $HOME); decided before
        // the throwaway tree is created under it and before any sandboxed
        // step runs, fail closed with SY-SANDBOX (RunTempRootPlacement). The
        // TMPDIR spelling compared is the one the command read once
        // (Trust.RunTempDirectorySpelling).
        if (RunTempRootPlacement.RestoreRefusal(request, tempRoot, home) is { } placementRefusal)
        {
            throw new BuildSandboxException(placementRefusal);
        }

        string throwawayRoot = Path.Combine(tempRoot, ThrowawayRootName);

        // Freshness (#962, the Opus final round): the throwaway tree is
        // created once per run and dies with it (DeleteRunRoot removes
        // the whole temp root). A second Prepare over the same temp root
        // would CopyTo(overwrite: true) over a tree a previous run - or
        // anything else - could have planted links into, and the seed's
        // regular-file copy would follow them; the seed's own find
        // classifies the tree it walks, not one that was swapped
        // underneath it between runs. Refused, fail closed, naming the
        // path; never seeded over, never deleted as a "reset".
        if (Directory.Exists(throwawayRoot) || File.Exists(throwawayRoot))
        {
            throw new BuildSandboxException(
                $"the restore sandbox's throwaway root {throwawayRoot} already exists; the throwaway tree is created once per run and dies with it, and seeding over an existing tree could carry links a previous run planted (decision 0009, #962)");
        }

        // #1389: an outside-$HOME packages root is refused before a throwaway is seeded or a mount point made.
        RequireOutsidePackagesRootSound(request, home, tempRoot, throwawayRoot, runDirectory, readOnlyPaths: []);
        RequireThrowawayRootSpelledBeforeCreate(throwawayRoot);
        (List<ThrowawayBind> binds, ThrowawayBind? warmHttpCacheThrowaway, ThrowawayBind? httpCacheOverlay) =
            PrepareBinds(request, home, throwawayRoot, bubblewrapPath, network);

        (ThrowawayBind? covering, string? effectiveRoot) = EffectivePackages(binds, request.Trust.PackagesRoot);

        // R1's read-only refusal needs the plan's own read-only list, and
        // the writable roots do not exist yet: the provisional value
        // carries everything the list computation reads (the throwaways
        // of the m-6 soundness walk, and the warm http-cache's shape so
        // the walk covers the cache's own target, finding 4 of the delta
        // review) and no writable roots - the read-only list does not
        // depend on them.
        string? recordedThrowawayRoot = binds.Count is 0 && warmHttpCacheThrowaway is null ? null : throwawayRoot;
        RestoreHome provisional = new(
            home, binds, covering, effectiveRoot, recordedThrowawayRoot, [],
            HttpCacheThrowaway: warmHttpCacheThrowaway, HttpCacheOverlay: httpCacheOverlay);
        IReadOnlyList<string> readOnlyPaths = BuildSandboxPlan.RestoreReadOnlyPaths(request, runDirectory, provisional);
        List<string> writableRoots = PrepareWritableRoots(request, home, tempRoot, throwawayRoot, runDirectory, readOnlyPaths);
        RestoreHome prepared = new(
            home, binds, covering, effectiveRoot, recordedThrowawayRoot, writableRoots,
            HttpCacheThrowaway: warmHttpCacheThrowaway, HttpCacheOverlay: httpCacheOverlay);
        // #1415: the throwaways it made resolve as spelled before any sandbox binds them.
        RequireThrowawaysResolveAsSpelled(prepared, PlanTimeRemedy);
        CreateOutsidePackagesRoot(request, home);
        return prepared;
    }

    // #1417: a packages root outside $HOME that does not exist yet is
    // created here, last, after every refusal above. The restore plan binds
    // it writable by its spelling, and the argument builder skips a missing
    // writable path: the sandboxed restore would then create the root
    // through --dev-bind / / as a plain directory of the host's root mount,
    // where it can hard-link the packages it writes to a path the build
    // writes later, under the build's read-only bind of the root. Created
    // before the plan, the root is a bind of its own (a hard link out of it
    // is EXDEV) and the plans can pin it (RunTreeClosure).
    //
    // What holds (the review's m1): the existing part of the spelling is
    // first held to it (#1409's check, WorkingDirectorySpelling), and the
    // missing directories are then made by UserDirectoryCreation - the way
    // walked from "/" with O_NOFOLLOW directory descriptors, each missing
    // name made with mkdirat inside its parent's descriptor, 0700 (as
    // a run directory gets), and opened back without
    // following it as a directory the gate's account owns. A link planted
    // on the way after the spelling check is refused, never followed, so no
    // directory is made at its target. On a Linux architecture UnixStat does
    // not declare the creation is refused. A root that cannot be created, or
    // a way that changed, is the plan's BuildSandboxException, naming it;
    // the plan's own spelling check and pin of the root run after this.
    //
    // #1426: the pin holds the tree that is there, not whose it is. An
    // existing root - and a root just made, whose parents were there before
    // - is therefore held to the ownership rule over its whole chain
    // (OwnedDirectoryChain, TmpEntryOwnership's rule, read through O_NOFOLLOW
    // descriptors): the root is the gate's account's own and no other
    // account can write to it, and every ancestor is the account's or
    // root's and writable by another account only with the sticky bit. So
    // another local account can neither make /var/tmp/pk first nor rename
    // and replace the user's root between runs under a parent it can write,
    // and seed the packages the gate trusts. A root that fails is SY-TRUST
    // (TrustFailureException, BuildSandboxStage.PrepareHome), naming the path
    // with the owner and mode found. An existing root's contents are then
    // held to the same rule (the contents walk): an entry another account
    // owns or can write to is SY-TRUST too, naming the entry. Both checks
    // are the gate's (HostPackagesRootTrust, #1369 S3-1), which the arch
    // tool's host packages root shares. The spelling check runs first for
    // an existing root as well, so a link in its spelling stays the #1409
    // refusal. Off Linux nothing here changes: no restore sandbox binds the
    // root there (the sandbox decision refuses or skips the platform before
    // Prepare), Windows refuses a missing root as before, and a missing root
    // elsewhere is made by path.
    private static void CreateOutsidePackagesRoot(BuildRequest request, string home)
    {
        if (request.Trust.PackagesRoot is not { Length: > 0 } packagesRoot
            || BuildSandboxPlan.PathEqualsOrUnder(packagesRoot, home))
        {
            return;
        }

        PathSpelling.RequireResolvesAsOwnSpelling(
            packagesRoot, "the packages root", OutsidePackagesRootUse, "point NUGET_PACKAGES at that real path (#1409)");
        bool existed = Directory.Exists(packagesRoot);
        if (!existed)
        {
            CreateMissingOutsidePackagesRoot(packagesRoot);
        }

        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        if (HostPackagesRootTrust.Refusal(packagesRoot, walkContents: existed) is not { } refusal)
        {
            return;
        }

        throw refusal.Failure is null
            ? new TrustFailureException(refusal.Message)
            : new TrustFailureException(refusal.Message, refusal.Failure);
    }

    private static void CreateMissingOutsidePackagesRoot(string packagesRoot)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new BuildSandboxException(
                $"the packages root {packagesRoot} outside $HOME does not exist, and this platform has no restore sandbox to create it for (decision 0009, #1417)");
        }

        if (UserDirectoryCreation.CreateMissing(packagesRoot, OutsidePackagesRootMode) is not { } reason)
        {
            return;
        }

        throw new BuildSandboxException(
            $"the packages root {packagesRoot} outside $HOME does not exist and cannot be created: {reason}; the restore sandbox binds it writable as a mount of its own and cannot let the restore create it on the host; create it, or point NUGET_PACKAGES at a folder that exists (decision 0009, #1417)");
    }

    // #1415: the throwaway root's spelling - the temp root and every parent
    // above it - resolves as spelled before Prepare creates the throwaway
    // tree or a mount point in the real $HOME, after its earlier refusals;
    // the walk accepts the root itself not existing yet (ResolveFinal). The
    // root is checked again, with the sources, once they exist.
    private static void RequireThrowawayRootSpelledBeforeCreate(string throwawayRoot) =>
        PathSpelling.RequireResolvesAsOwnSpelling(throwawayRoot, ThrowawayRootWhat, ThrowawayRootUse, PlanTimeRemedy);

    // The per-path walk of Prepare (extracted only for the MA0051 line
    // budget - Prepare keeps the freshness guard and the plan's assembly):
    // each of the three paths in the decision's order is warm-tested
    // (IsWarm), warm paths are link-checked (M-2) and - the .local path -
    // handed their R2' cover (PrepareWarmHttpCache), non-warm paths get
    // their per-run throwaway (PrepareThrowaway). The warm http-cache's
    // shape rides out beside the binds.
    private static (List<ThrowawayBind> Binds, ThrowawayBind? Throwaway, ThrowawayBind? Overlay) PrepareBinds(
        BuildRequest request, string home, string throwawayRoot, string? bubblewrapPath, RestoreNetworkPrograms? network)
    {
        List<ThrowawayBind> binds = [];
        ThrowawayBind? warmHttpCacheThrowaway = null;
        ThrowawayBind? httpCacheOverlay = null;
        foreach (HomePath path in _paths)
        {
            string realPath = Path.Combine(home, path.Relative);
            if (IsWarm(path, realPath, request))
            {
                // M-2: the warm path is never link-checked by the
                // throwaway validation below, so the same component walk
                // runs here - see the class comment.
                SandboxBindValidator.ValidateHomeWarmPath(realPath, home);
                if (path.Relative == _localShareNuGetRelative)
                {
                    // #1033, ruling (b) amended by R2': the warm .local
                    // path's http-cache child gets a per-run private view
                    // at its own path - the throwaway of the three that
                    // would cover it does not exist, read-only it broke
                    // the restores whose sources answer NuGet's audit,
                    // and a real writable bind would persist unhashed
                    // content later restores read. The shape - the
                    // overlay, or the empty fallback throwaway - is
                    // decided once per run (see PrepareWarmHttpCache).
                    (warmHttpCacheThrowaway, httpCacheOverlay) =
                        PrepareWarmHttpCache(throwawayRoot, realPath, home, bubblewrapPath, network);
                }

                continue;
            }

            binds.Add(new ThrowawayBind(PrepareThrowaway(throwawayRoot, path, realPath, home), realPath));
        }

        return (binds, warmHttpCacheThrowaway, httpCacheOverlay);
    }

    // The warm HTTP cache's per-run cover (#1033, ruling (b) amended by
    // R2'): the parent .local/share/NuGet path is warm, so no throwaway of
    // the three covers it, and the http-cache directory ALONE gets a
    // private writable view at its own path - the vulnerability-data
    // refresh still has a writable place, and nothing it writes outlives
    // the run, because a real writable bind would persist unhashed
    // content the operator's own later restores read. TWO shapes, decided
    // here once per run:
    //   - the OVERLAY (R2', the primary shape): bwrap >= 0.11.0 - read
    //     once per run off `bwrap --version` of the RESOLVED bwrap path
    //     the sandbox decision carries (bubblewrapPath, #951; null, a
    //     hand-built caller, skips the gate) - AND a setup probe that
    //     mounts the overlay pair successfully. The real cache is the
    //     overlay's read-only lower layer and the restore's writes go to
    //     an invisible tmpfs upper layer: nothing is copied, nothing
    //     persists, links resolve inside the sandbox. Noted on
    //     RestoreHome.HttpCacheOverlay (Source and Destination both name
    //     the real cache - it is not a throwaway).
    //   - the FALLBACK (the version older, or the overlay mount failing
    //     its probe): an EMPTY, unseeded per-run throwaway at the same
    //     path, mounted through the throwaway machinery - NuGet
    //     re-downloads into it, and NOTHING is copied from the real
    //     cache. The R2 seed copy is deleted (finding 1 of the delta
    //     review): no CopyTree, no seed sources, no type walk on the
    //     warm cache - the gate opens nothing in the real cache in
    //     either shape. Noted on RestoreHome.HttpCacheThrowaway.
    // The parent's other content - the migrations marker - stays on the
    // real read-only tree: only the http-cache child is covered. The
    // mount point exists by construction (the parent's warmth IS the
    // http-cache directory's presence) and is validated like every bind
    // destination in both shapes: link-free from $HOME down to the cache
    // (bwrap resolves the destination on the host). The source nests
    // under the throwaway root exactly like the three paths' own
    // throwaways, dying with the run.
    //
    // The cover is the run's ONE decision and the RESTORE mounts it: the
    // restore's own refresh writes the cache, and under the restore's
    // read-only $HOME that write is refused (EROFS), the restore exits 1
    // and the gate retries it. The argument builder reuses this stage's
    // mount (BuildSandboxArguments' throwaway stage), so the rule is not
    // written a second time. The BUILD mounts no cover since N13 item 6:
    // its NuGet writes the http-cache into the run's own directory, which
    // the build's invocation names through NUGET_HTTP_CACHE_PATH, so the
    // build's reduced home drops the cover (BuildSandboxPlan).
    private static (ThrowawayBind? Throwaway, ThrowawayBind? Overlay) PrepareWarmHttpCache(
        string throwawayRoot, string warmLocalPath, string home, string? bubblewrapPath, RestoreNetworkPrograms? network)
    {
        string realCache = Path.Combine(warmLocalPath, "http-cache");
        try
        {
            SandboxBindValidator.ValidateHomeThrowawayPath(realCache, home);
            if (bubblewrapPath is not null
                && BuildSandboxProbe.SupportsTmpOverlay(bubblewrapPath)
                && BuildSandboxProbe.TmpOverlayProbeSucceeds(bubblewrapPath, realCache, home, network))
            {
                return (null, new ThrowawayBind(realCache, realCache));
            }

            // The fallback throwaway is EMPTY by design: no seed, no seed
            // sources, no copy.
            string throwawayPath = Path.Combine(throwawayRoot, ".local", "share", "NuGet", "http-cache");
            _ = Directory.CreateDirectory(throwawayPath);
            return (new ThrowawayBind(throwawayPath, realCache), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BuildSandboxException(
                $"the restore sandbox's throwaway for {realCache} (the HTTP cache) cannot be created: {ex.Message}", ex);
        }
    }

    // m-5 (#962 review): the warm test reads the host's real state and can
    // fail with the file system's own exceptions - Directory.EnumerateFiles
    // answers UnauthorizedAccessException on an unreadable ~/.dotnet. That
    // is the plan's BuildSandboxException (SY-SANDBOX, the path named),
    // never a raw crash out of the stage.
    private static bool IsWarm(HomePath path, string realPath, BuildRequest request)
    {
        return SandboxReadGuard.Refusing(
            () => path.Warm(realPath, request),
            ex => $"the restore sandbox's $HOME path {realPath} ({path.What}) cannot be tested for warmth: {ex.Message}");
    }

    // The real $HOME (M-2, #962): SandboxHomeGuards.ResolveHome since
    // #1369, shared with sy11a-arch's restore sandbox - the same refusals,
    // the same words.
    private static string ResolveHome() => SandboxHomeGuards.ResolveHome();

    // One non-warm path: validate the bind the way every other bind is
    // validated (#962 keeps the validator's rules intact - a link on any
    // component below $HOME down to the path is refused: bwrap resolves
    // a bind's destination on the host and a linked component would land
    // the throwaway mount outside $HOME; and the DECISION-NAMED seed
    // sources - the entries the seed may copy - must hold no Unix
    // socket, FIFO or device, because the seed copy would carry them
    // into the writable layer the restore sees, and copying a FIFO would
    // block the gate on the host peer. The type walk is scoped to the
    // seed sources, not the whole real tree: the seed copies only the
    // decision-named state, so a socket elsewhere under the path - a big
    // ~/.nuget/packages, a stray socket in it - no longer refuses the
    // run, #962's Opus final round), create the per-run throwaway
    // directory, seed it with the decision-named state the path holds
    // (m-7), and create the missing mount point EMPTY in the real $HOME
    // - bwrap resolves a bind's destination on the host and cannot
    // create the mount point inside the read-only $HOME bind, and an
    // empty directory executes nothing, reaches no PATH by itself, and
    // the throwaway bind covers it at once. Only these three paths and
    // the configured writable roots' own mount points (see
    // PrepareWritableRoot) are ever created under the real $HOME -
    // never anything else. Every failure is the BuildSandboxException
    // the caller maps to SY-SANDBOX, exit 2.
    private static string PrepareThrowaway(string throwawayRoot, HomePath path, string realPath, string home)
    {
        string throwawayPath = Path.Combine(throwawayRoot, path.Relative);
        try
        {
            SandboxBindValidator.ValidateHomeThrowawayPath(realPath, home);
            if (Directory.Exists(realPath))
            {
                SandboxBindValidator.ValidateHomeSeedSources(SeedSources(path.Seed, realPath));
            }

            _ = Directory.CreateDirectory(throwawayPath);
            if (Directory.Exists(realPath))
            {
                Seed(path.Seed, realPath, throwawayPath);
            }
            else if (File.Exists(realPath))
            {
                throw new BuildSandboxException(
                    $"the restore sandbox's mount point {realPath} ({path.What}) exists but is not a directory");
            }
            else
            {
                _ = Directory.CreateDirectory(realPath);
            }

            return throwawayPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BuildSandboxException(
                $"the restore sandbox's throwaway for {realPath} ({path.What}) cannot be created or seeded: {ex.Message}", ex);
        }
    }

    // The CONFIGURED writable roots of the restore plan (#962/#1033 - see
    // the class comment): the ONE candidate is the run's packages root
    // (whatever NUGET_PACKAGES or the settings resolved to,
    // Trust.PackagesRoot - TMPDIR is NOT a candidate, R1). A candidate
    // that lies strictly under $HOME and is already writable another way
    // is SKIPPED first (#1072): STRICTLY under one of the three throwaway
    // paths (the default ~/.nuget keeps the throwaway machinery
    // untouched - cold its throwaway covers the root, warm it stays the
    // read-only real thing by the amendment's measured law), strictly
    // under a writable root of the plan (the repository, the build
    // working directory, the plan's run directory - the per-attempt BUILD
    // directory, not the whole temp root), or strictly under a wider kept
    // root. Such a candidate gets NO writable bind of its own, so it
    // covers NOTHING: it cannot make a read-only path writable, and it is
    // therefore not refused for covering one - the refusals and their
    // messages belong to the roots that would really be bound writable.
    // The skip is strict, so the refusals that name a candidate in their
    // own right still speak: a root that IS a throwaway path (R3) or the
    // repository (R1) is refused, never skipped. A candidate that
    // survives the skip is REFUSED - fail closed with the
    // BuildSandboxException the caller maps to SY-SANDBOX, exit 2, the
    // reason named (RequireNotARefusedWritableRoot, R1/R3) - and only a
    // candidate that survives that is kept, validated and with its mount
    // point materialized by PrepareWritableRoot. The warm HTTP cache is
    // no candidate at all since R2: it rides its own per-run cover
    // (PrepareWarmHttpCache - the R2' overlay of the real cache, or the
    // empty fallback throwaway), never the writable stage. The
    // build's sandbox binds none of the kept roots - its view of the
    // packages root is the read-only bind it already has, and its TMPDIR
    // is the sandbox's own private /tmp.
    private static List<string> PrepareWritableRoots(
        BuildRequest request,
        string home,
        string tempRoot,
        string throwawayRoot,
        string? runDirectory,
        IReadOnlyList<string> readOnlyPaths)
    {
        List<string> kept = [];
        foreach (string candidate in ConfiguredWritableRootCandidates(request))
        {
            if (!BuildSandboxPlan.PathEqualsOrUnder(candidate, home))
            {
                RequireNotHomeStateThroughAnOutsideSpelling(candidate, request, home, tempRoot, throwawayRoot, readOnlyPaths);
                continue;
            }

            if (string.Equals(candidate, home, TrustRoots.PathComparison))
            {
                continue;
            }

            // The skip comes FIRST (#1072): a candidate that gets no
            // writable bind covers nothing, so it is not refused for
            // covering a read-only path of the plan. The skip is STRICT:
            // a candidate that IS a throwaway path (R3) or the repository
            // (R1) is refused in its own right, not skipped.
            if (UnderAThrowawayPath(candidate, home)
                || UnderAWritableRootOfThePlan(candidate, request, runDirectory)
                || kept.Exists(root => StrictlyUnder(candidate, root)))
            {
                continue;
            }

            RequireNotARefusedWritableRoot(candidate, request, home, tempRoot, throwawayRoot, readOnlyPaths);
            kept.Add(PrepareWritableRoot(candidate, home));
        }

        return kept;
    }

    // #1506: whether Prepare holds the packages root to its own spelling
    // and its real path, refusing a link in it or a root that cannot be
    // resolved (BuildSandboxPlan.GateIdPlaceholders adds no placeholder
    // for such a root, so the layout keeps the refusal it always had). A
    // root outside $HOME: always - the run's temp-root placement
    // (RunTempRootPlacement.RestoreRefusal, #1379) and
    // CreateOutsidePackagesRoot (#1409), both run by every Prepare. A root
    // strictly under $HOME: when it survives PrepareWritableRoots' skips,
    // as a candidate gets RealPathOf (#1379) and PrepareWritableRoot's
    // link walk (SandboxBindValidator.ValidateHomeWritableRoot). A skipped
    // root (under a throwaway path or a writable root of the plan) or
    // $HOME itself is not held to it here.
    internal static bool HoldsPackagesRootToItsSpelling(BuildRequest request, string home, string? runDirectory)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Trust.PackagesRoot is not { Length: > 0 } packagesRoot)
        {
            return false;
        }

        if (!BuildSandboxPlan.PathEqualsOrUnder(packagesRoot, home))
        {
            return true;
        }

        return !string.Equals(packagesRoot, home, TrustRoots.PathComparison)
            && !UnderAThrowawayPath(packagesRoot, home)
            && !UnderAWritableRootOfThePlan(packagesRoot, request, runDirectory);
    }

    // The R1/R3 refusals of one candidate writable home root (#1033's
    // rulings round; the class comment and PrepareWritableRoots' carry the
    // reasons), each failing closed with the path and the protected path
    // named - never a silently dropped candidate and never a bind over
    // state the sandbox must keep read-only. The checks run on every
    // candidate that WOULD be a writable home root (strictly under $HOME),
    // configured or not, at plan time: the skips of PrepareWritableRoots
    // come first (#1072), so a candidate that gets NO bind - one under a
    // throwaway path or under a writable root of the plan - is not
    // refused here at all (it covers nothing); a candidate that would
    // really be bound writable is refused outright when it would cover
    // protected state.
    private static void RequireNotARefusedWritableRoot(
        string candidate,
        BuildRequest request,
        string home,
        string tempRoot,
        string throwawayRoot,
        IReadOnlyList<string> readOnlyPaths)
    {
        // Finding 3 (delta review 2): the temp-root refusal runs FIRST.
        // The throwaway root hangs under the temp root, so a candidate
        // containing the temp root also contains the throwaway root -
        // checking the throwaway state first would shadow the temp-root
        // message with the throwaway-root one, and the unreachable
        // message would never name the gate's own run tree.
        //
        // #1379: every refusal below compares the spelled paths (the
        // lexical full paths: `..` collapsed, links kept) AND the REAL
        // paths (RealPathOf: links resolved), and refuses when EITHER
        // comparison hits. The writable bind covers the spelled path, so
        // a link inside the candidate (TMPDIR spelled ~/pkgs/t with
        // t -> /tmp/x) can be repointed from inside the sandbox even when
        // the real paths do not meet. $HOME may be spelled through a link
        // ABOVE it (ResolveHome refuses only a $HOME that is itself a
        // link, and the no-link walk starts below $HOME), so a candidate
        // spelled under that $HOME and a protected path spelled with its
        // real name (the temp root from TMPDIR, the repository, a
        // read-only path of the plan) would never meet in a spelled
        // comparison while the writable bind covers the protected path. A
        // path that cannot be resolved is refused, fail closed.
        string realCandidate = RealPathOf(candidate, CandidateName);
        RequireNotOverTheRunTempRoot(candidate, realCandidate, request, tempRoot);
        RequireNotOverTheThrowawayState(candidate, realCandidate, home, throwawayRoot);
        RequireNotInsideTheRunTempRoot(candidate, realCandidate, request, tempRoot);
        RequireNotOverTheProbeChain(candidate, realCandidate, home);
        RequireNotAnExecutedStateDirectory(candidate, realCandidate, home);
        RequireNotOverThePlansProtectedPaths(candidate, realCandidate, request, readOnlyPaths);
    }

    // #1389, the Opus review's MAJOR: the restore plan binds a packages root
    // spelled OUTSIDE $HOME by its spelling, and bwrap resolves that spelling
    // at mount time, on every attempt. A root whose real path, or a link on
    // its resolution, lies at or under a writable root of the restore - the
    // repository, the build working directory, the run directory - can be
    // swapped by the repository code of one attempt (the real <repo>/pk
    // replaced by a link to $HOME/.local), and the next attempt would bind
    // the swapped target writable. Such a root is refused outright, and both
    // this refusal and the home-state one are run again before the
    // restore's retry (RecheckBeforeRetry). Spelled under $HOME, a root
    // gets the writable-home-root path instead (PrepareWritableRoots).
    private static void RequireOutsidePackagesRootSound(
        BuildRequest request,
        string home,
        string tempRoot,
        string throwawayRoot,
        string? runDirectory,
        IReadOnlyList<string> readOnlyPaths)
    {
        if (request.Trust.PackagesRoot is not { Length: > 0 } packagesRoot || BuildSandboxPlan.PathEqualsOrUnder(packagesRoot, home))
        {
            return;
        }

        RequireNotThroughAWritableRootOfThePlan(packagesRoot, request, runDirectory);
        RequireNotHomeStateThroughAnOutsideSpelling(packagesRoot, request, home, tempRoot, throwawayRoot, readOnlyPaths);
    }

    // The restore's retry (BuildSandboxStage.RestoreAsync) reuses the plan,
    // and the plan binds the packages root by its spelling: between the
    // attempts the first attempt's repository code may have swapped what the
    // spelling resolves to. Before the retry the run's placement refusals
    // (RunTempRootPlacement.RestoreRefusal) and the outside-$HOME packages
    // root's refusals run again, over the plan's full read-only list, and so
    // do the working directory's (#1396: a swapped part of its spelling
    // inside a writable root, the read-only-root and real-$HOME refusals)
    // and, last, the throwaways' own spelling (#1415); a swap is refused
    // (SY-SANDBOX), never bound or entered.
    // `plan` (#1506) is the restore plan the retry reuses: its own gate id
    // folders are checked in place (BuildSandboxPlan.RecheckRestoreWorkingDirectory).
    internal static void RecheckBeforeRetry(BuildRequest request, string runDirectory, RestoreHome home, BuildSandbox plan) =>
        RecheckRestorePlanBefore(request, runDirectory, home, plan, ("the restore's retry", "the first attempt", "the retry", "#1389"));

    // The same recheck before every graph read of a load after the first
    // (SandboxedGraphRead, #1396's review): one restore plan serves all
    // reads, each of which ran repository code. `request` must be the one
    // the plan was made from (the extra read-only binds and the effective
    // packages root stamped), or the read-only list recomputed here would
    // miss what the plan protects. The refusal names the graph read.
    internal static void RecheckBeforeNextGraphRead(BuildRequest request, string runDirectory, RestoreHome home, BuildSandbox plan) =>
        RecheckRestorePlanBefore(request, runDirectory, home, plan, ("the next graph read", "the earlier read", "the next read", "#1396"));

    // The recheck of the two callers above, its refusal worded for the run
    // it precedes: `Next` (the sandbox about to start), `Earlier` (the one
    // that ran repository code), `Refused` (what is refused) and `Cite`.
    private static void RecheckRestorePlanBefore(BuildRequest request, string runDirectory, RestoreHome home, BuildSandbox plan, (string Next, string Earlier, string Refused, string Cite) wording)
    {
        try
        {
            RecheckRestorePlan(request, runDirectory, home, plan);
        }
        catch (BuildSandboxException ex)
        {
            throw new BuildSandboxException($"before {wording.Next}: {ex.Message}; {wording.Earlier} ran repository code that may have changed what the plan's spellings resolve to, so {wording.Refused} is refused (decision 0009, {wording.Cite})", ex);
        }
    }

    private static void RecheckRestorePlan(BuildRequest request, string runDirectory, RestoreHome home, BuildSandbox plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(home);
        if (RunTempRootPlacement.RestoreRefusal(request, request.TempRoot, home.Home) is { } placementRefusal)
        {
            throw new BuildSandboxException(placementRefusal);
        }

        RequireOutsidePackagesRootSound(
            request, home.Home, request.TempRoot, Path.Combine(request.TempRoot, ThrowawayRootName), runDirectory,
            BuildSandboxPlan.RestoreReadOnlyPaths(request, runDirectory, home));
        BuildSandboxPlan.RecheckRestoreWorkingDirectory(request, runDirectory, home, plan);
        RequireThrowawaysResolveAsSpelled(home, RecheckRemedy);
    }

    // #1415: the restore binds every throwaway writable by its source's
    // spelling (`--bind <tempRoot>/restore-home/<x> $HOME/<x>`,
    // BuildSandboxArguments.ThrowawayBindEntries, whose Directory.Exists
    // follows links), and bwrap resolves that spelling again in every
    // sandbox of the plan. The throwaway root is no mount point of the
    // plan and lies under the run's temp root, which the sandboxed code
    // reaches writable through --dev-bind / / wherever no tmpfs or
    // read-only bind covers it (a TMPDIR outside /tmp and $HOME, such as
    // /var/tmp): the first restore may swap a source for a link to real
    // home state (~/.ssh) and fail on purpose, and the retry or the next
    // graph read would bind that directory writable at the $HOME path.
    // The run tree is created under the resolved TMPDIR and holds no link
    // of its own, so the throwaway root, each throwaway source and the
    // warm http-cache's empty fallback throwaway must resolve to their own
    // spelling - no link anywhere on the way - when Prepare makes them and
    // before every reused restore plan (RecheckRestorePlan, after the
    // earlier refusals, which keep their messages); Prepare checks the
    // root's spelling once more before it creates anything. The throwaway
    // root is never bound itself, only the sources under it, so its refusal
    // says so. At plan time a link on the way lies in the temp root as the
    // caller spelled it (PlanTimeRemedy); before a reused plan it was
    // planted in the run tree (RecheckRemedy). The OVERLAY shape
    // names the real cache under the read-only $HOME, which the
    // sandboxed code cannot swap, and has no throwaway source; a null
    // root (a fully warm run) has nothing to check.
    private static void RequireThrowawaysResolveAsSpelled(RestoreHome home, string remedy)
    {
        PathSpelling.RequireResolvesAsOwnSpelling(home.ThrowawayRoot, ThrowawayRootWhat, ThrowawayRootUse, remedy);
        foreach (ThrowawayBind bind in home.ThrowawayBinds)
        {
            PathSpelling.RequireResolvesAsOwnSpelling(bind.Source, $"the throwaway source for {bind.Destination}", ThrowawaySourceUse, remedy);
        }

        if (home.HttpCacheThrowaway is not { } httpCache)
        {
            return;
        }

        PathSpelling.RequireResolvesAsOwnSpelling(httpCache.Source, $"the http-cache throwaway source for {httpCache.Destination}", ThrowawaySourceUse, remedy);
    }

    // The MAJOR's refusal: the outside-$HOME packages root's real path, or a
    // link its resolution follows (PathHelper.ResolveFinalRecordingLinks),
    // at or under the repository, the build working directory or the run
    // directory, by the root's spelling or its real path
    // (RunTempDirectory.LinkHopAtOrUnder, the TMPDIR's own check). A root
    // that cannot be resolved is refused, fail closed.
    private static void RequireNotThroughAWritableRootOfThePlan(string packagesRoot, BuildRequest request, string? runDirectory)
    {
        List<string> linkHops = [];
        if (PathHelper.ResolveFinalRecordingLinks(packagesRoot, linkHops) is not { Length: > 0 } realPackagesRoot)
        {
            throw new BuildSandboxException(
                $"the packages root {packagesRoot} cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know what the restore sandbox would bind writable at that spelling, so it refuses the run (decision 0009, #1389)");
        }

        (string? Root, string What)[] writableRoots =
        [
            (request.RepositoryRoot, "the repository"),
            (request.BuildWorkingDirectory, "the build working directory"),
            (runDirectory, "the run directory"),
        ];
        foreach ((string? root, string what) in writableRoots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            string realRoot = RealPathOf(root, what);
            if (BuildSandboxPlan.PathEqualsOrUnder(realPackagesRoot, root) || BuildSandboxPlan.PathEqualsOrUnder(realPackagesRoot, realRoot))
            {
                throw HostPackagesRootTrust.ThroughAWritableRoot(packagesRoot, $"resolves to {realPackagesRoot}", what, root);
            }

            if (RunTempDirectory.LinkHopAtOrUnder(linkHops, root, realRoot) is { } hop)
            {
                throw HostPackagesRootTrust.ThroughAWritableRoot(packagesRoot, $"resolves through the link {hop}", what, root);
            }
        }
    }

    // #1389: the restore plan binds a packages root spelled OUTSIDE $HOME
    // writable as it is spelled (BuildSandboxPlan.WritablePaths), and the
    // kernel binds its real directory. A root like /pk -> $HOME/.local is
    // therefore a writable bind over real home state that the spelled
    // classification never held to R1/R3: ~/.local/bin, the throwaway
    // paths' real trees, the probe chain. When the real path of such a
    // root equals, lies under or contains the real $HOME, it gets every
    // refusal a writable home root gets, and one more: a real path
    // strictly under a throwaway path is refused too - spelled under
    // $HOME it would get no writable bind at all (the skip of
    // PrepareWritableRoots), so the real tree there (a warm
    // ~/.nuget/packages) stays read-only by the amendment's law, while the
    // outside spelling would bind it writable. A root that cannot be
    // resolved is refused (RealPathOf), fail closed. Each refusal names the
    // spelled and the real path.
    private static void RequireNotHomeStateThroughAnOutsideSpelling(
        string candidate,
        BuildRequest request,
        string home,
        string tempRoot,
        string throwawayRoot,
        IReadOnlyList<string> readOnlyPaths)
    {
        string realCandidate = RealPathOf(candidate, CandidateName);
        string realHome = RealPathOf(home, "$HOME");
        if (!BuildSandboxPlan.PathEqualsOrUnder(realCandidate, realHome) && !BuildSandboxPlan.PathEqualsOrUnder(realHome, realCandidate))
        {
            return;
        }

        string prefix = $"the packages root {candidate} is spelled outside $HOME {home} but resolves to {realCandidate}, at, under or over the real $HOME {realHome}; the restore sandbox binds it writable as spelled, so its real tree is held to the writable-home-root refusals";
        if (Array.Find(_paths, path => StrictlyUnder(realCandidate, Path.Combine(realHome, path.Relative))) is { } throwawayPath)
        {
            throw new BuildSandboxException(
                $"{prefix}: it lies inside the throwaway path {Path.Combine(realHome, throwawayPath.Relative)} ({throwawayPath.What}), whose real tree the restore sandbox must keep read-only; move the packages folder outside $HOME or spell it under $HOME (decision 0009, #962, #1389)");
        }

        try
        {
            RequireNotARefusedWritableRoot(candidate, request, home, tempRoot, throwawayRoot, readOnlyPaths);
        }
        catch (BuildSandboxException ex)
        {
            throw new BuildSandboxException($"{prefix}: {ex.Message} (#1389)", ex);
        }
    }

    // Whether the protected path equals or lies under the candidate - the
    // one comparison of the R1/R3 refusals (#1379): by the spelled paths
    // (the writable bind covers the candidate's spelling, and a link in a
    // protected spelling under it can be repointed from the sandbox) or by
    // the real paths (a link above $HOME, or a protected path spelled with
    // its real name). The real path is resolved first, so an unresolvable
    // protected path is refused (RealPathOf) whatever the spelling says.
    // An empty protected path (a failed trust's repository) is covered by
    // nothing.
    private static bool Covers(string candidate, string realCandidate, string protectedPath, string what)
    {
        if (string.IsNullOrEmpty(protectedPath))
        {
            return false;
        }

        string realProtected = RealPathOf(protectedPath, what);
        return BuildSandboxPlan.PathEqualsOrUnder(protectedPath, candidate)
            || BuildSandboxPlan.PathEqualsOrUnder(realProtected, realCandidate);
    }

    // The gate's own probe chain (#1064): the dotnet nuget locals probe
    // runs in a private root under the user's cache root, and NuGet walks
    // the ancestors of that root itself - a nuget.config planted in the
    // private base root or in the cache root above it answers the probe of
    // the next run. A writable home root at (or over) one of them hands
    // the restore write access to that chain, and the config the restore
    // plants there is read as the user's own config on the next run. The
    // refusal names both roots and says to move the packages folder.
    //
    // The comparison is on the REAL paths (the full path, the links
    // resolved, the `..` collapsed): a packages root spelled differently
    // but standing in the same directory as one of the chain's directories
    // is the same writable root, and the spelled comparison would let it
    // through. A path that cannot be resolved is refused, fail closed:
    // the comparison cannot be made, and a comparison that did not run is
    // not a pass. So is a chain the gate cannot walk: the home or the cache
    // root that does not resolve leaves the gate without a chain at all. The
    // runtime directory is the optional candidate of the chain, and an
    // unresolvable one is skipped, not refused (#1064).
    private static void RequireNotOverTheProbeChain(string candidate, string realCandidate, string home)
    {
        (IReadOnlyList<string> chain, string? refusal) = GateNuGetConfig.ProbeChainUnder(home);
        if (refusal is not null)
        {
            throw new BuildSandboxException(
                $"{SandboxBindValidator.RestoreWritableSubject} {candidate} cannot be checked against the gate's own probe chain: {refusal}; the gate does not know where its own probe chain stands, so it refuses the run (decision 0009, #962, #1064)");
        }

        if (chain.Count is 0)
        {
            // No directory of the chain stands under the home: nothing a
            // writable home root could cover.
            return;
        }

        foreach (string chainDirectory in chain)
        {
            if (!Covers(candidate, realCandidate, chainDirectory, "a directory of the gate's own probe chain"))
            {
                continue;
            }

            throw new BuildSandboxException(
                $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains {chainDirectory}, a directory of the gate's own probe chain (the private base root the dotnet nuget locals probe runs under, and the cache root above it); a writable home root there would let the restore plant a nuget.config that answers the gate's probe on the next run; move the packages folder (point NUGET_PACKAGES at a folder outside the gate's own probe chain) (#1064)");
        }
    }

    // The real path of one side of an R1/R3 comparison (#1064, #1379):
    // the full path, the links resolved and the `..` collapsed (the
    // gate's own resolver, PathHelper.ResolveFinal). A path that cannot
    // be resolved (a link cycle, a chain of more than 40 links, or access
    // denied on a link) is refused with SY-SANDBOX, fail closed: the gate
    // does not know what the candidate would cover, and a check that did
    // not run is not a pass. The candidate is named as the writable root,
    // a protected path by what it is.
    private static string RealPathOf(string path, string what)
    {
        if (PathHelper.ResolveFinal(path) is { Length: > 0 } resolved)
        {
            return resolved;
        }

        string named = string.Equals(what, CandidateName, StringComparison.Ordinal)
            ? $"{SandboxBindValidator.RestoreWritableSubject} {path} ({what})"
            : $"{what} {path}, which {SandboxBindValidator.RestoreWritableSubject} is checked against,";
        throw new BuildSandboxException(
            $"{named} cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know what the writable root would cover, so it refuses the run (decision 0009, #962, #1064, #1379)");
    }

    // R3's first refusal: a root that EQUALS or CONTAINS one of the three
    // throwaway paths would make the real executed/executed-adjacent home
    // state under it writable - the cross-run plant the amendment closes
    // (a root like ~/.local makes the real ~/.local/share/NuGet writable;
    // a root of ~/.nuget itself would be that same plant) - and the same
    // for the restore's own throwaway root, the run's private tree under
    // the temp root.
    private static void RequireNotOverTheThrowawayState(string candidate, string realCandidate, string home, string throwawayRoot)
    {
        foreach (HomePath path in _paths)
        {
            string throwawayPath = Path.Combine(home, path.Relative);
            if (Covers(candidate, realCandidate, throwawayPath, "a throwaway path"))
            {
                throw new BuildSandboxException(
                    $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains the throwaway path {throwawayPath}, whose real tree the restore sandbox must keep read-only; a writable root over it would reopen the cross-run plant the amendment closes (decision 0009, #962, #1033)");
            }
        }

        // The guard is inverted, so the throw ends the method (RCS1208).
        if (!Covers(candidate, realCandidate, throwawayRoot, "the restore's throwaway root"))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains the restore's throwaway root {throwawayRoot}; the throwaway tree is the run's own state, never a writable home root (decision 0009, #962, #1033)");
    }

    // R3's deny-list: a root equal to, containing or under one of the
    // executed-state directories would hand the restore write access to
    // state a later gate run - or the operator - executes: ~/.local/bin
    // (a PATH entry), ~/.local/share/systemd (the user units), ~/.config,
    // ~/.ssh.
    private static void RequireNotAnExecutedStateDirectory(string candidate, string realCandidate, string home)
    {
        foreach (string relative in _executedStateDirectories)
        {
            string denied = Path.Combine(home, relative);
            string realDenied = RealPathOf(denied, "an executed-state directory");
            if (BuildSandboxPlan.PathEqualsOrUnder(candidate, denied) || BuildSandboxPlan.PathEqualsOrUnder(denied, candidate)
                || BuildSandboxPlan.PathEqualsOrUnder(realCandidate, realDenied) || BuildSandboxPlan.PathEqualsOrUnder(realDenied, realCandidate))
            {
                throw new BuildSandboxException(
                    $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is, contains or lies under the executed-state directory {denied}, which the restore sandbox must keep read-only (decision 0009, #962, #1033)");
            }
        }
    }

    // R1's first refusal, run before the throwaway-state refusal (finding
    // 3, delta review 2): the run's temp root - the gate's OWN run tree.
    // #1379: two roots are protected, not one. The temp root the plan was
    // handed is the run's own temp root on the restore, but only a
    // sub-root of it when the graph read calls Prepare; the run's real
    // temp root then is Trust.RunTempRoot. A candidate is refused when it
    // is or contains either root, and when it lies strictly inside the
    // run's temp root: a writable bind inside the run tree but outside the
    // sub-root would still hand sandboxed code part of the gate's own run
    // tree (the inject, the policy copies, the tool and profile copies).
    // The "strictly inside" refusal is its own step
    // (RequireNotInsideTheRunTempRoot), run after the throwaway-state
    // refusal so a candidate at the throwaway root keeps that message. The
    // comparisons are on the spelled and the real paths,
    // either hit refuses; a root that cannot be resolved is refused
    // (RealPathOf), fail closed - an unresolvable RunTempRoot is refused
    // before this, by RunTempRootPlacement.RestoreRefusal in Prepare.
    private static void RequireNotOverTheRunTempRoot(string candidate, string realCandidate, BuildRequest request, string tempRoot)
    {
        // The temp root: CheckCommand puts it at
        // Path.GetTempPath()/sy11a-lint-<guid>, holding
        // sy11a.inject.props, the inject globalconfig, the demoted
        // configs, the house-rules dir, tool/ and profile/. They are
        // bound read-only individually, but the temp root is not a mount
        // point: inside a writable parent, sandboxed repository code could
        // rename the tree and put a forged one at the same path - the
        // host gate and the later build sandbox would read the forged
        // inject/policy, the analyzers go off, the gate is bypassed. A
        // writable root over the temp root would also expose concurrent
        // runs' temp dirs and the host tool caches in TMPDIR.
        if (Covers(candidate, realCandidate, tempRoot, "the run's temp root"))
        {
            throw new BuildSandboxException(
                $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains the run's temp root {tempRoot}, the gate's own run tree (the inject, the tool and the profile copies); a writable bind there would expose it to rename attacks from sandboxed repository code (decision 0009, #962, #1033)");
        }

        // The run's own temp root (#1379), when the run has one: the same
        // refusal over it.
        if (request.Trust.RunTempRoot is not { Length: > 0 } runTempRoot)
        {
            return;
        }

        RequireNotOverTheRunsOwnTempRoot(candidate, realCandidate, runTempRoot);
    }

    // R1's refusal of a candidate strictly inside the run's temp root
    // (#1379), after the throwaway-state refusal: Trust.RunTempRoot when
    // the run has one, else the handed temp root, so a caller without a
    // RunTempRoot cannot fail open. Spelled or real, either hit refuses.
    private static void RequireNotInsideTheRunTempRoot(string candidate, string realCandidate, BuildRequest request, string tempRoot)
    {
        string insideRoot = request.Trust.RunTempRoot is { Length: > 0 } runTempRoot ? runTempRoot : tempRoot;

        // The guard is inverted, so the throw ends the method (RCS1208).
        if (!BuildSandboxPlan.PathEqualsOrUnder(candidate, insideRoot)
            && !BuildSandboxPlan.PathEqualsOrUnder(realCandidate, RealPathOf(insideRoot, "the run's temp root")))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{SandboxBindValidator.RestoreWritableSubject} {candidate} lies inside the run's temp root {insideRoot}, the gate's own run tree (the inject, the policy copies, the tool and the profile copies); a writable bind inside it would hand sandboxed repository code part of that tree to rename or plant into (decision 0009, #962, #1379)");
    }

    // The covering refusal over Trust.RunTempRoot (#1379), the run's own
    // temp root when the plan was handed a sub-root of it.
    private static void RequireNotOverTheRunsOwnTempRoot(string candidate, string realCandidate, string runTempRoot)
    {
        // The guard is inverted, so the throw ends the method (RCS1208).
        if (!Covers(candidate, realCandidate, runTempRoot, "the run's temp root"))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains the run's temp root {runTempRoot}, the gate's own run tree (the inject, the tool and the profile copies); a writable bind there would expose it to rename attacks from sandboxed repository code (decision 0009, #962, #1033, #1379)");
    }

    // R1's remaining refusals (after the temp root, finding 3): the
    // repository, and every read-only path of the plan.
    private static void RequireNotOverThePlansProtectedPaths(
        string candidate,
        string realCandidate,
        BuildRequest request,
        IReadOnlyList<string> readOnlyPaths)
    {
        // The repository: the plan keeps its own read-only binds inside
        // it (the affected selection, walked-up build files), and a
        // writable home root must not sit over repository code.
        if (Covers(candidate, realCandidate, request.RepositoryRoot, "the repository"))
        {
            throw new BuildSandboxException(
                $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains the repository {request.RepositoryRoot}; a writable home root must not cover the repository (decision 0009, #962, #1033)");
        }

        // Any read-only path of the plan - the SDK root, the tool
        // directory, the lint targets, the policy copies, the NuGet
        // chain - computed by BuildSandboxPlan with this run's
        // throwaways, the same list ForRestore binds.
        foreach (string readOnlyPath in readOnlyPaths)
        {
            if (Covers(candidate, realCandidate, readOnlyPath, "a read-only path of the plan"))
            {
                throw new BuildSandboxException(
                    $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is or contains the plan's read-only path {readOnlyPath}; a writable home root must not cover what the plan binds read-only (decision 0009, #962, #1033)");
            }
        }
    }

    // The ONE configured root (R1, #1033's rulings round): the run's
    // packages root - whatever NUGET_PACKAGES or the settings resolved
    // to. TMPDIR is NOT a candidate anymore: a writable TMPDIR under
    // $HOME would hold the gate's own run tree (see
    // RequireNotARefusedWritableRoot), the sandbox gives the restore its
    // own /tmp as TMPDIR anyway, and a packages root under a TMPDIR that
    // contains the temp root is refused by R1 rather than silently
    // covered. An empty packages root (failed trust) is skipped like any
    // empty path.
    private static IReadOnlyList<string> ConfiguredWritableRootCandidates(BuildRequest request)
    {
        List<string> candidates = [];
        if (!string.IsNullOrEmpty(request.Trust.PackagesRoot))
        {
            candidates.Add(request.Trust.PackagesRoot);
        }

        return candidates;
    }

    // Whether the candidate lies STRICTLY under one of the amendment's
    // three throwaway paths ($HOME/.dotnet, $HOME/.nuget,
    // $HOME/.local/share/NuGet) - warm or not: the paths keep the
    // throwaway machinery, and only roots OUTSIDE them get the writable
    // bind. Strictly under, because a root that EQUALS or CONTAINS one of
    // them is not skipped but REFUSED (RequireNotARefusedWritableRoot,
    // R3 - a root of ~/.nuget itself would be that same plant), and the
    // refusal speaks for the equality too. The warm HTTP cache never
    // passes through here either way - since R2' it has its own per-run
    // cover (the overlay of the real cache, or the empty fallback
    // throwaway), never a writable root.
    private static bool UnderAThrowawayPath(string candidate, string home) =>
        _paths.Any(path => StrictlyUnder(candidate, Path.Combine(home, path.Relative)));

    // The strict form of BuildSandboxPlan.PathEqualsOrUnder: the path
    // lies under the root but is not the root itself (the equality is
    // R3's case, never the skip's).
    private static bool StrictlyUnder(string path, string root)
    {
        return !string.Equals(path, root, TrustRoots.PathComparison)
            && BuildSandboxPlan.PathEqualsOrUnder(path, root);
    }

    // Whether the candidate is already writable through a root of the
    // plan: the repository, the build working directory, or the plan's
    // run directory - the per-attempt BUILD directory WritablePaths
    // actually binds (<tempRoot>/build), NOT the whole temp root: only
    // that one child of the temp root is writable, while the run tree's
    // other content (tool/, profile/, the inject copies) stays
    // read-only - which is exactly why R1 refuses a root that contains
    // the temp root instead of skipping it. The repository and the build
    // working directory (which IS the repository in every run) are
    // matched STRICTLY: a candidate that IS one of them is refused in
    // its own right (R1 - a writable home root must not cover the
    // repository), and only a root INSIDE one of them is skipped - it is
    // already writable through the plan's own bind. The run directory's
    // own spelling stays skipped as before: no refusal names it, and a
    // writable bind there would hand the restore the build's own
    // directory. A candidate that lies under one of these roots gets NO
    // writable bind of its own (#1072), so it covers nothing and is not
    // refused for covering a read-only path.
    private static bool UnderAWritableRootOfThePlan(string candidate, BuildRequest request, string? runDirectory)
    {
        return StrictlyUnder(candidate, request.RepositoryRoot)
            || StrictlyUnder(candidate, request.BuildWorkingDirectory)
            || BuildSandboxPlan.PathEqualsOrUnder(candidate, runDirectory);
    }

    // One configured writable root: validated under the SAME guards as
    // every bind of the plan (#962/#1033) - the no-link component walk
    // below $HOME (SandboxBindValidator.ValidateHomeWritableRoot, a
    // link on any component would land the writable mount over state
    // the gate never chose) and the socket/FIFO/device refusal for the
    // entry itself (SandboxBindValidator.HomeWritableRootEntryIsSpecial
    // - a host channel the writable bind would hand the restore write
    // access to) - and its mount point materialized like the throwaway
    // mounts: a path that does not exist is created EMPTY (bwrap
    // resolves a bind's destination on the host and cannot create it
    // inside the read-only $HOME bind; an empty directory executes
    // nothing), a path that exists as a regular file is refused (the
    // restore writes into the root as a directory), and every failure
    // is the BuildSandboxException the caller maps to SY-SANDBOX, exit
    // 2, naming the path - never a silently read-only configured root
    // and never a dropped read-only $HOME bind.
    private static string PrepareWritableRoot(string candidate, string home)
    {
        try
        {
            SandboxBindValidator.ValidateHomeWritableRoot(candidate, home);
            if (SandboxBindValidator.HomeWritableRootEntryIsSpecial(candidate))
            {
                throw new BuildSandboxException(
                    $"{SandboxBindValidator.RestoreWritableSubject} {candidate} is a host Unix socket, FIFO or device; the restore cannot bind it writable (decision 0009, #962, #1033)");
            }

            if (!Directory.Exists(candidate))
            {
                if (File.Exists(candidate))
                {
                    throw new BuildSandboxException(
                        $"{SandboxBindValidator.RestoreWritableSubject} {candidate} exists but is not a directory (decision 0009, #962, #1033)");
                }

                _ = Directory.CreateDirectory(candidate);
            }

            return candidate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BuildSandboxException(
                $"{SandboxBindValidator.RestoreWritableSubject} {candidate} cannot be validated or created: {ex.Message}", ex);
        }
    }

    // The decision-named seed SOURCES of one non-warm path (#962, the
    // Opus final round): the concrete host entries the seed may copy -
    // the mirror of what Seed copies, and the only ones the validator's
    // type walk scans (SandboxBindValidator.ValidateHomeSeedSources).
    // The sentinel listing matches by NAME alone, without -type f: a
    // socket or FIFO a hostile or broken host named like a first-use
    // sentinel is decision-named state in a corrupt shape, and the walk
    // refuses it (fail closed, the path named) instead of letting the
    // seed's -type f filter skip it silently. Only called for a real
    // path that exists - find on a missing path exits nonzero, and a
    // missing path seeds nothing.
    private static IReadOnlyList<string> SeedSources(SeedKind kind, string realPath)
    {
        return kind switch
        {
            SeedKind.FirstUseSentinels => FirstUseSentinelSources(realPath),
            SeedKind.UserNuGetConfig => [Path.Combine(realPath, "NuGet", "NuGet.Config")],
            SeedKind.MigrationsMarker => [Path.Combine(realPath, "Migrations")],
            _ => throw new InvalidOperationException(kind.ToString()),
        };
    }

    // The sentinel arm's listing on its own (a switch arm cannot hold a
    // statement): name-matched at depth 1, without -type f, so a
    // sentinel-named socket or FIFO reaches the type walk instead of
    // being skipped silently by the seed's own -type f filter.
    private static IReadOnlyList<string> FirstUseSentinelSources(string realPath)
    {
        List<string> sources = [];
        sources.AddRange(SandboxBindValidator.FindZeroSeparated(
            [realPath, "-maxdepth", "1", "-name", "*.dotnetFirstUseSentinel", "-print0"]));
        return sources;
    }

    // The seed of one non-warm path (m-7): ONLY the decision-named state
    // the amendment's law is about - never the whole real tree, whose copy
    // would land gigabytes in the run directory every run for state the
    // accepted re-download cost replaces. Deterministic (the find listing
    // order) and cheap (a handful of files plus the one-file Migrations
    // marker tree; the HTTP cache is never copied, decision 0009, #1065).
    private static void Seed(SeedKind kind, string realPath, string throwawayPath)
    {
        switch (kind)
        {
            case SeedKind.FirstUseSentinels:
                {
                    foreach (string marker in SandboxBindValidator.FindZeroSeparated(
                        [realPath, "-maxdepth", "1", "-type", "f", "-name", "*.dotnetFirstUseSentinel", "-print0"]))
                    {
                        CopyRegular(marker, Path.Combine(throwawayPath, Path.GetFileName(marker)));
                    }

                    break;
                }

            case SeedKind.UserNuGetConfig:
                {
                    string config = Path.Combine(realPath, "NuGet", "NuGet.Config");
                    if (File.Exists(config) && IsRegularFile(config))
                    {
                        _ = Directory.CreateDirectory(Path.Combine(throwawayPath, "NuGet"));
                        CopyRegular(config, Path.Combine(throwawayPath, "NuGet", "NuGet.Config"));
                    }

                    break;
                }

            case SeedKind.MigrationsMarker:
                {
                    string migrations = Path.Combine(realPath, "Migrations");
                    if (Directory.Exists(migrations))
                    {
                        CopyTree(migrations, Path.Combine(throwawayPath, "Migrations"));
                    }

                    break;
                }
        }
    }

    // The tree part of a seed (only the Migrations marker tree since
    // #1065: the cold .local path's http-cache half is gone - the cache
    // is never copied, so a cache that appears between the warmth test
    // and the seed stays invisible in the throwaway and NuGet re-fetches;
    // the WARM cache's own cover copies nothing either): real directories
    // are created, REGULAR files copy their bytes, and a file link copies
    // the bytes of its REGULAR target (M-4). Everything else - a directory
    // link (following links cannot be both faithful and terminable; a
    // link cycle would recurse forever), a link to a FIFO, device or
    // socket, a dangling or cyclic link, any special entry - is SKIPPED,
    // never opened; a skipped entry is named nowhere, and a restore that
    // later needs it fails read-only, visibly. The listing and the
    // classification both come from the trusted find (lstat first, so a
    // link is a link), because .NET's attributes cannot tell a FIFO from
    // a regular file and opening the entry to find out is the hang the
    // copy must never risk.
    private static void CopyTree(string source, string destination)
    {
        // find lists entries strictly BELOW the source root, so the
        // destination root is the caller's one to make - parents
        // included, a tree of regular files only never creates it -
        // before the first entry is copied into it.
        _ = Directory.CreateDirectory(destination);
        foreach (string entry in SandboxBindValidator.FindZeroSeparated(
            [source, "-mindepth", "1", "(", "-type", "d", "-o", "-type", "f", ")", "-print0"]))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, entry));
            if (Directory.Exists(entry))
            {
                _ = Directory.CreateDirectory(target);
                continue;
            }

            CopyRegular(entry, target);
        }

        foreach (string link in SandboxBindValidator.FindZeroSeparated([source, "-mindepth", "1", "-type", "l", "-print0"]))
        {
            FileSystemInfo? final = File.ResolveLinkTarget(link, returnFinalTarget: true);
            if (final is not FileInfo file || !file.Exists || !IsRegularFile(file.FullName))
            {
                continue;
            }

            _ = file.CopyTo(Path.Combine(destination, Path.GetRelativePath(source, link)), overwrite: true);
        }
    }

    // One entry the find already classified as a regular file: the copy
    // itself. CopyTo follows a file link to its target and copies the
    // bytes (never the link), which is the state as the CLI reads it.
    private static void CopyRegular(string source, string target) =>
        _ = new FileInfo(source).CopyTo(target, overwrite: true);

    // The only no-open regular-file test (M-4): /usr/bin/find -L answers
    // exactly "this path resolves to a regular file" - a link to a
    // regular file matches, a link to a FIFO, device or socket and every
    // special entry does not - without the gate ever opening the entry.
    private static bool IsRegularFile(string path) =>
        SandboxBindValidator.FindZeroSeparated(["-L", path, "-maxdepth", "0", "-type", "f", "-print0", "-quit"]).Length is not 0;

    // M-3 (#962 review): the throwaway that covers the run's packages
    // root, when one does - a .nuget throwaway whose destination holds the
    // host's Trust.PackagesRoot (the default ~/.nuget/packages layout on a
    // cold or partial host) - and the EFFECTIVE packages root it implies:
    // the same relative tail under the throwaway's source, the only
    // spelling that holds the run's packages (the restore wrote them
    // there; the real root is empty of them by construction). No covering
    // throwaway (a warm .nuget, a packages root outside $HOME, an empty
    // trust answer) answers (null, null): the host's Trust.PackagesRoot
    // is then the run's root, exactly today's behaviour.
    private static (ThrowawayBind? Covering, string? EffectiveRoot) EffectivePackages(IReadOnlyList<ThrowawayBind> binds, string? packagesRoot)
    {
        if (string.IsNullOrEmpty(packagesRoot))
        {
            return (null, null);
        }

        foreach (ThrowawayBind bind in binds)
        {
            if (BuildSandboxPlan.PathEqualsOrUnder(packagesRoot, bind.Destination))
            {
                string relative = Path.GetRelativePath(bind.Destination, packagesRoot);
                return (bind, relative is "." ? bind.Source : Path.Combine(bind.Source, relative));
            }
        }

        return (null, null);
    }

    // One of the three $HOME paths (see _paths).
    private sealed record HomePath(string Relative, string What, Func<string, BuildRequest, bool> Warm, SeedKind Seed);
}
