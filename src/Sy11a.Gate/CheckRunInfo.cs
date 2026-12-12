namespace Sy11a.Gate;

public sealed record CheckRunInfo(
    string Mode,
    string? BaseRef,
    string? BaseSha,
    IReadOnlyList<string>? ChangedFiles,
    string? FullReason,
    IReadOnlyList<RunProject>? SelectedProjects,
    double? BuildSeconds,
    IReadOnlyList<RunOtherConfiguration>? OtherConfigurations = null,
    string? Sandbox = null,

    // The warm http-cache's per-run shape (R2', #1033), stamped by the
    // sandbox stage when the $HOME plan decided one: "overlay" (the real
    // cache as the overlay's read-only lower layer) or "fallback" (the
    // EMPTY, unseeded per-run throwaway). Null - no `http-cache:` line at
    // all - when the run prepared no cover: a cold or partial host's
    // covering throwaway of the three, or an unsandboxed run.
    string? HttpCache = null);