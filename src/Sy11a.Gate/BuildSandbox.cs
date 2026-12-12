namespace Sy11a.Gate;

// The gate's build sandbox (decision 0009): the build under check runs inside
// a bubblewrap that exposes the host's file system via --dev-bind / / and
// then re-binds the trusted roots read-only and the run paths writable. The
// trusted packages root, NetCoreRoot, the tool's own directory and the policy
// files (globalconfigs, banned lists) MUST NOT be writable to the build; the
// repository, the run directory with the SARIF and the logger record MUST stay
// writable even when they lie under /tmp (the sandbox mounts a tmpfs there).
// The value carries the resolved full path of bwrap (#951): the sandbox
// decision resolves it ONCE, before any repository code runs, and the probe,
// the restore and the build all start that one path — a later lookup could
// return a different program (the restore runs repository code that can plant
// a bwrap in what it can write outside the repository; its $HOME is read-only
// since the 2026-10-28 amendment, #962, but the resolve-once rule does not
// depend on that). Trusted here means outside the repository and the current
// directory; since #961 the one resolution also passes SandboxProgramTrust's
// ownership check (the program and every directory of both its chains
// root-owned, no group/world-write bit), so a plant in a user-writable PATH
// directory across runs is refused instead of becoming this path.
//
// RestoreHome (null for the probe and the pre-#962 callers) is the restore
// sandbox's own addition (#962): the read-only real $HOME and the throwaway
// binds that cover its three non-warm paths. Since #1023 the BUILD sandbox
// carries the run's home too, reduced to the read-only bind: no throwaway
// binds of the three paths, no writable home roots - the measured build
// needs nothing under $HOME writable, and every writable stage this
// builder mounts off the value must stay a no-op for the build - with ONE
// exception since #1070: the warm http-cache's per-run private view (the
// overlay of the real cache, or the empty fallback throwaway), which the
// build mounts too, because its dotnet invocation does an implicit restore
// and NuGet's vulnerability-index refresh writes the cache. The shape is
// the restore's own decision, made once per run (RestoreHomeBinds), so the
// two sandboxes mount one cover and never disagree on it. See
// RestoreHome for the order the mounts follow; a null value adds no bind
// (neither the read-only $HOME nor, #1456, the folders above it),
// so the probe's argument list is exactly what it was before #962 -
// except ReadOnlyThrowawayBinds (M-3, #962): when the restore's .nuget
// throwaway covered the run's packages root, the build's sandbox mounts
// that one throwaway at its real $HOME/.nuget path READ-ONLY (the build
// loads its analyzers from the packages the restore wrote into it; the
// real root is empty of them by construction). It stays null in the warm
// case and for every pre-M-3 caller, so those argument lists are
// unchanged. The plan that fills ReadOnlyThrowawayBinds also adds the
// throwaway root (<TempRoot>/restore-home) to the build's read-only
// paths, as an identity bind: the echo mounts the throwaway at its $HOME
// spelling only, and the SOURCE spelling - the same inodes - stays
// writable through --dev-bind / / unless the root closes it too (#962,
// the final review round; see RestoreHome.ThrowawayRoot).
//
// ClosedRoots and PinnedRoots (#1417, null for the probe and every caller
// that names no run tree; the arch tool's plans close only a TMPDIR under
// $HOME (#1473) and pin their own: ToolSandboxPlan.PackagesPins, #1413): the run's temp root, when
// no closed tmpfs covers it (/tmp and /run, #1465; ~/.cache, ~/.ssh and
// ~/.gnupg, #1473) - a TMPDIR such as /var/tmp, and since #1473 the
// resolved TMPDIR under $HOME as a whole (the read-only $HOME left its
// sockets and FIFOs reachable; the arch tool's plans close it too,
// ToolSandboxPlan.ClosedRoots) - is closed with a tmpfs of its own
// before any bind (BuildSandboxArguments; a root under $HOME after the
// read-only $HOME bind and remounted read-only after the last bind), so the sandboxed code sees only
// the paths the plan binds from it - no hard link out of a gate file, no
// rename of the root, the shape a TMPDIR under /tmp always had. The pins
// (SandboxRootPin) are the identities of those roots and of a packages root
// outside the read-only $HOME, compared before every sandbox starts and
// after it ends (BuildProcess), so a tree planted after a directory above a
// root was moved is refused before it is read or bound.
//
// OwnNetwork (#1437, #1438 part b): no sandbox shares the host's network
// namespace. Abstract unix sockets live in the network namespace and no
// tmpfs closes them, so a shared one lets sandboxed code reach the host's
// X server (peer-uid auth, XTEST: it can type into a terminal and start a
// process outside the sandbox that outlives it), the session manager's
// ICE socket and the rest. A null OwnNetwork - the default, and what every
// sandbox but a restore carries: the build (`dotnet build --no-restore`),
// the graph read (SandboxedGraphRead runs under the restore's plan with
// OwnNetwork set back to null, #1438), the arch workspace load, the
// availability probe, any hand-built value - is `--unshare-net`: no
// network at all (BuildSandboxArguments). Only a restore plan sets it
// (BuildSandboxPlan.ForRestore, ToolRestoreSandbox.Plan, and the probes
// that mirror the restore's shape): the restore fetches from NuGet, so it
// runs in pasta's namespace (RestoreNetwork: setpriv, unshare and pasta in front of
// bwrap, a user-mode network stack, the gate's resolv.conf naming pasta's
// DNS forwarder), where the host's abstract sockets and loopback listeners
// are not reachable. The fact is explicit, never inferred from another
// member (a RestoreHome is carried by the build too), so a value that does
// not say it has a network of its own gets none - fail closed; "the host's
// network" cannot be expressed at all.
//
// GateStores (#1506, a final review's MAJOR; null for every plan
// that binds no gate tool folder): the real paths of the stores whose
// `<store>/sy11a.*` folders the plan binds read-only (the running tool's
// own store, and the packages root a writable root of the restore
// reaches; in the arch tool plans since #1508, the tool directory's
// store and the host packages root, ToolSandboxPlan.Sandbox). The
// read-only binds stop writes inside those folders, but
// rename(2) of an ANCESTOR of a mount point is allowed, so code that can
// write a folder above one could move the store away and plant another
// at its spelling for the next gate run. BuildSandboxArguments mounts the
// store and each folder above it on itself (GateStoreAncestorBinds), as
// it does the folders above $HOME (#1456).
//
// OverlayPaths (#1536, null for every plan that mounts none): entries of
// ReadOnlyPaths the read-only stage mounts not as a plain --ro-bind but
// as an identity tmpfs overlay (`--overlay-src <path> --tmp-overlay
// <path>`, bwrap 0.11.0+): the REAL path becomes the overlay's read-only
// lower layer, and the sandbox's writes into the path go to an upper
// layer that dies with the sandbox. The real path is never written and
// nothing a later sandbox or a later run executes can change - the
// invariant a plain read-only bind holds for the host holds for the
// overlay too - while the step inside THIS sandbox may write its own
// throwaway view of the path. sy11a-test's build step needs it (#1536):
// the solution it builds contains the tool's own project, whose bin
// output IS the running tool's directory, and MSBuild's copy targets
// write the freshly built assemblies of the project and its references
// into that directory - a read-only bind fails the build there (MSB3021)
// and the writes must not reach the real tool either. The entries stay
// in ReadOnlyPaths, so every guard (the /run check, the closed-home bind
// guards, the working-directory check) judges them exactly as before;
// only the mount the read-only stage emits for them changes. An entry
// not listed in ReadOnlyPaths mounts nothing: the plans fill both lists
// from the one path they resolved.
public sealed record BuildSandbox(
    IReadOnlyList<string> ReadOnlyPaths,
    IReadOnlyList<string> WritablePaths,
    string BubblewrapPath,
    RestoreHome? RestoreHome = null,
    IReadOnlyList<ThrowawayBind>? ReadOnlyThrowawayBinds = null,
    IReadOnlyList<string>? ClosedRoots = null,
    IReadOnlyList<SandboxRootPin>? PinnedRoots = null,
    RestoreNetwork? OwnNetwork = null,
    IReadOnlyList<string>? GateStores = null,
    IReadOnlyList<string>? OverlayPaths = null);