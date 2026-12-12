namespace Sy11a.Gate;

// Decision 0009 as amended 2026-10-28 (#962): the restore sandbox's $HOME
// plan, prepared before the restore's bubblewrap starts. The real $HOME
// (Home) is bound READ-ONLY in the restore sandbox, always - warm and cold
// alike: until the amendment it stayed writable, so repository code in the
// restore could persist anywhere in it (shell rc files, ~/.config, the
// NuGet configuration, ~/.local/bin, whose planted bwrap or git every
// later gate run would start - #961's cross-run plant), and a writable
// real .dotnet (a user-installed SDK and the global tools, a PATH entry),
// a writable real .nuget (the location-trusted analyzer packages and the
// user NuGet.Config) or a writable real .local/share/NuGet (the HTTP cache
// later restores consume) would be that same plant, so none of them is
// ever made writable either.
//
// What a restore may write goes to per-run THROWAWAY directories under the
// run directory (ThrowawayBinds), deleted with the run: nothing a restore
// writes survives it. Only the three paths the amendment names may get a
// throwaway: $HOME/.dotnet (the CLI's first-time-use state), $HOME/.nuget
// (the user NuGet.Config and the packages) and $HOME/.local/share/NuGet
// (the HTTP cache and the migrations marker); a path whose state is warm -
// Sy11a.Lint.Check.RestoreHomeBinds tests warmth per path before the
// sandbox starts - gets NO bind and stays the read-only real thing.
//
// The ORDER the two parts mount in (BuildSandboxArguments.Build) is
// load-bearing, in both directions (the folders ABOVE Home are mounted on
// themselves earlier still, right after the --dev-bind / / seed and
// before every tmpfs - #1456, HomeAncestorBinds - so none of them can be
// renamed away and another Home planted for the next run):
//   - Home is bound read-only BEFORE the writable binds: a writable root
//     under $HOME (a repository checked out under $HOME, a build working
//     directory there) keeps its writable bind only as a mount nested
//     INSIDE the read-only $HOME - bound after the writable stage, this
//     bind would cover those mounts and turn them read-only. The reverse
//     geometry never gets that far: a writable root that EQUALS $HOME or
//     contains it is refused at plan time (BuildSandboxPlan, M-1), because
//     its later --bind would cover the read-only $HOME itself.
//   - The throwaway binds mount after the writable stage and before the
//     read-only stage: each nests inside the read-only $HOME (writable at
//     its own path, read-only everywhere else under $HOME), and a
//     read-only root under a throwaway path (an SDK under ~/.dotnet)
//     still shows the real, read-only directory inside the throwaway.
//     The read-only stage therefore binds $HOME itself only ONCE - the
//     early bind above: the plan keeps Home in its read-only list (the
//     skipped-import check counts it as a covered root), and the
//     argument builder skips that entry, because a second --ro-bind at
//     the same path would stack over the throwaway mounts and hide them.
//
// PackagesThrowaway/EffectivePackagesRoot (M-3, #962): when one of
// ThrowawayBinds covers the run's packages root (the default
// ~/.nuget/packages layout on a cold or partial host), the throwaway is
// the run's EFFECTIVE packages root - the restore wrote the packages into
// it and the real root is empty of them by construction - so the
// post-restore closure check, the build sandbox (which binds the
// throwaway at its $HOME path read-only, BuildSandboxPlan.For) and the
// report-time reads all follow EffectivePackagesRoot, the throwaway's
// spelling of the root. Both stay null when no throwaway covers the root
// (a warm .nuget, a packages root outside $HOME): the host's
// Trust.PackagesRoot is then the run's root, exactly today's behaviour.
//
// WritableHomeRoots (#962/#1033): the ONE CONFIGURED working-cache root
// that may lie under $HOME outside the three throwaway paths - the run's
// packages root (whatever NUGET_PACKAGES or the settings resolved to,
// Trust.PackagesRoot) - carries a REAL writable bind at its own path in
// the restore plan. TMPDIR is NOT a candidate (R1, #1033's rulings
// round): a writable TMPDIR under $HOME would hold the gate's own run
// tree, which sandboxed repository code could reshape by rename - a
// forged tree at the same path would turn the analyzers off; the warm
// http-cache is private to the run now (R2': an overlay of the real cache,
// or on an older bwrap an empty throwaway), never a real writable bind.
// Every
// candidacy is refusal-guarded at plan time, fail closed (SY-SANDBOX,
// the reason named): a root that equals or contains one of the three
// throwaway paths, the restore's throwaway root, the run's temp root,
// the repository or any read-only path of the plan, or that is, contains
// or lies under one of the executed-state deny-list directories
// (~/.local/bin, ~/.local/share/systemd, ~/.config, ~/.ssh), never
// mounts. The 2026-10-18 amendment's rule ("only the packages folder,
// the repository, the build's working directory and the run directory
// are writable" in the restore) meant exactly this root:
// a configured packages root is working cache the restore populates -
// repopulated and hash-checked per the closure rules, not executed
// home state - so #962's read-only $HOME must not make it read-only
// (the local-ci failure, #1033). It is NOT a throwaway: what the
// restore writes there is the run's own packages folder, read back
// through the host spelling by the post-restore closure check and the
// build's read-only bind, so redirecting it under the run directory
// would break that chain. A root already covered - by one of the
// three throwaway paths (the default ~/.nuget keeps the throwaway
// machinery untouched), by a writable root of the plan, or by a wider
// kept root - gets no bind of its own. Empty (or null on a hand-built
// value) when nothing qualifies.
//
// HttpCacheThrowaway / HttpCacheOverlay (#1033, ruling (b) of PR #1037 as
// amended by R2'): when .local/share/NuGet is WARM - no throwaway of the
// three covers it - the http-cache directory alone
// ($HOME/.local/share/NuGet/http-cache) gets a per-run private view at its
// own path: the vulnerability-data refresh still has a writable place,
// while nothing it writes outlives the run - a real writable bind would
// persist unhashed content the operator's own later restores read. The
// shape the run got sits on exactly one of the two fields:
//   - HttpCacheOverlay (R2', the primary shape: bwrap >= 0.11.0, detected
//     once per run off `bwrap --version`, and the overlay mount probed
//     successfully at setup): the REAL cache is a bwrap OVERLAY -
//     `--overlay-src <realCache> --tmp-overlay <realCache>` - the
//     read-only lower layer, with the restore's writes going to an
//     invisible tmpfs upper layer that dies with the sandbox. Nothing is
//     copied, nothing persists, links resolve inside the sandbox. Source
//     and Destination both name the real cache: it is not a throwaway,
//     the pair only carries the one path the overlay is stacked on.
//   - HttpCacheThrowaway (the fallback: bwrap older than 0.11.0, or the
//     overlay mount failing its setup probe): an EMPTY, unseeded per-run
//     throwaway at the same path, mounted through the throwaway
//     machinery - NuGet re-downloads into it, and NOTHING is copied from
//     the real cache (the R2 seed copy is gone).
// The parent's other content (the migrations marker) stays on the real
// read-only tree, and a non-warm host's own throwaway covers http-cache
// writable inside it, so neither field is set there. Both null on a
// non-warm host and on hand-built values.
//
// The cover is mounted by the RESTORE sandbox: the restore's own refresh
// writes the cache, and under the restore's read-only $HOME that write is
// refused (EROFS), the restore exits 1 and the gate retries it. The shape
// is decided ONCE per run (RestoreHomeBinds) and the restore mounts that
// one decision, so the two can never disagree on it; the restore never
// picks a shape of its own, and the rule is not written twice.
//
// The BUILD mounts NO cover since N13 item 6 (decision 0009's #1043
// follow-up): the build's NuGet writes its http-cache into the run's own
// directory, which the build's invocation names through
// NUGET_HTTP_CACHE_PATH, so the build needs no writable place under its
// read-only $HOME and the real cache stays visible read-only. The build's
// reduced home therefore carries neither field (BuildSandboxPlan).
//
// ThrowawayRoot (#962, the Opus final round): the one directory every
// throwaway source lives under (<TempRoot>/restore-home, created by
// RestoreHomeBinds.Prepare; null when no throwaway exists to close - a
// fully warm run since R2' only when the warm http-cache took the
// OVERLAY: the fallback's EMPTY http-cache throwaway IS a throwaway
// source under the root and counts, while the overlay leaves nothing
// under it to close and does not count). The BUILD
// plan binds it read-only, as an identity bind
// (source and destination the same path), whenever the .nuget throwaway
// covers the run's packages root: the build's read-only echo of that
// throwaway sits at its $HOME/.nuget spelling only, while through
// --dev-bind / / the SOURCE spelling stays reachable at its own path -
// the same inodes - so a repository target running before Csc could
// otherwise swap the policy analyzer DLLs through the source and restore
// them after the build, past the post-restore closure check. Binding the
// whole root (not the .nuget source alone) closes every throwaway
// spelling at once: the .dotnet and .local/share/NuGet sources are
// equally the restore's output, and a link the restore planted inside
// the .nuget tree whose target is one of those spellings would reopen
// the same swap through a sibling. The restore sandbox keeps its
// writable binds - the restore is the step that populates the
// throwaways; only the build's view closes.
public sealed record RestoreHome(
    string Home,
    IReadOnlyList<ThrowawayBind> ThrowawayBinds,
    ThrowawayBind? PackagesThrowaway = null,
    string? EffectivePackagesRoot = null,
    string? ThrowawayRoot = null,
    IReadOnlyList<string>? WritableHomeRoots = null,
    ThrowawayBind? HttpCacheThrowaway = null,
    ThrowawayBind? HttpCacheOverlay = null)
{
    // The ONE message shape for a real $HOME that does not exist (n-8,
    // #962 review): the plan (RestoreHomeBinds.ResolveHome) and the last
    // line before bwrap (BuildSandboxArguments.RestoreHomeBind) both fail
    // closed with this text, so the two layers can never disagree on the
    // wording.
    public static string MissingHomeMessage(string home) =>
        $"$HOME ({home}) does not exist; the restore sandbox cannot make it read-only (decision 0009, #962)";
}
