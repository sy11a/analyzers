namespace Sy11a.Gate;

// One bind of RestoreHome.ThrowawayBinds (decision 0009 as amended
// 2026-10-28, #962): Source is the per-run throwaway directory under the
// run directory - seeded by copy of whatever real state the path holds,
// and deleted with the run, so nothing the restore writes survives it -
// and Destination is the real $HOME path the throwaway covers
// ($HOME/.dotnet, $HOME/.nuget, $HOME/.local/share/NuGet - and, since
// #1033's R2', the WARM .local path's http-cache child on the FALLBACK
// shape: an EMPTY, unseeded throwaway there, because bwrap predates
// 0.11.0 or the overlay mount failed its setup probe; the overlay shape
// rides RestoreHome.HttpCacheOverlay instead, and nothing is copied in
// either). Source and
// destination differ (every other bind of the sandbox is an identity
// bind): bwrap mounts the throwaway's bytes at the $HOME path, where the
// gate created the empty mount point in the real $HOME beforehand,
// because bwrap cannot create a mount point inside the read-only $HOME
// bind.
public sealed record ThrowawayBind(
    string Source,
    string Destination);
