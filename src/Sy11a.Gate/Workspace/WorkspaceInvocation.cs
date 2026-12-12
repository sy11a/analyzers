namespace Sy11a.Gate.Workspace;

// The profile-mode option combinations (#293, R-001): --changed and
// --workspace select profile mode together, and inside it none of the plain
// gate's targeting or output options may appear - the target comes from
// gate.json and the reports go to <ws>/reports. The census is the second
// mode of the same family (#1229): --census needs --workspace too, runs
// alone (the census counts the whole repository, --changed gates the
// change) and refuses the plain gate's options the same way --changed
// does. Returns the message of the first broken rule, or null when the
// options are consistent. The caller prints it as a `<tool>: <message>`
// stderr line (sy11a-lint from lint, sy11a-arch from arch) and exits 2.
// Shared by sy11a-lint and sy11a-arch so each tool prints the same line
// for the same mistake, with its own prefix.
public static class WorkspaceInvocation
{
    // The `census` parameter (#1229) is the census mode's flag: the census
    // became a mode of `check` (`check --census --workspace <ws>`), so the
    // mode's rules live here with the --changed ones. This entry is for a
    // tool whose check offers both modes (lint): a lone --workspace names
    // both. A tool whose check offers --changed only (arch) calls
    // ValidateChangedOnly, so its line never names a flag it does not have.
    public static string? Validate(
        bool changed,
        bool census,
        string? workspace,
        bool full,
        bool affected,
        string? baseRef,
        string? output,
        bool selfPolicy,
        string? target)
    {
        return BaseRule(changed, affected, baseRef)
            ?? WorkspaceRules(changed, census, workspace)
            ?? (changed || census
                ? ModeConflicts(census, full, affected, output, selfPolicy, target)
                : WorkspaceWithoutMode(workspace, "--workspace needs --changed or --census"));
    }

    // The same rules for a tool whose check has --changed but neither a
    // census mode nor --self-policy (arch): the rule order is Validate's,
    // and a lone --workspace names --changed alone.
    public static string? ValidateChangedOnly(
        bool changed,
        string? workspace,
        bool full,
        bool affected,
        string? baseRef,
        string? output,
        string? target)
    {
        return BaseRule(changed, affected, baseRef)
            ?? WorkspaceRules(changed, census: false, workspace)
            ?? (changed
                ? ModeConflicts(census: false, full, affected, output, selfPolicy: false, target)
                : WorkspaceWithoutMode(workspace, "--workspace needs --changed"));
    }

    // --base names the base of --affected or of --changed; the rule comes
    // first, before any mode rule.
    private static string? BaseRule(bool changed, bool affected, string? baseRef)
        => baseRef is not null && !affected && !changed ? "--base needs --affected or --changed" : null;

    // Each mode needs the workspace, and the two modes are exclusive:
    // --changed gates the change, the census counts the whole repository
    // of the workspace, so the command line names no target.
    private static string? WorkspaceRules(bool changed, bool census, string? workspace)
    {
        if (changed && string.IsNullOrEmpty(workspace))
        {
            return "--changed needs --workspace";
        }

        if (census && string.IsNullOrEmpty(workspace))
        {
            return "--census needs --workspace";
        }

        return changed && census ? "--census cannot be combined with --changed" : null;
    }

    // Outside both modes a workspace selects nothing: the message names the
    // modes the calling tool offers.
    private static string? WorkspaceWithoutMode(string? workspace, string message)
        => string.IsNullOrEmpty(workspace) ? null : message;

    // Inside a mode the plain gate's targeting and output options are
    // refused (#293, R-001): the target comes from gate.json and the
    // reports go to <ws>/reports. The message names the mode that is
    // refused, so --changed's lines keep their words and the census's
    // lines say --census. The rules live in their own method (SYA0101):
    // one method per decision, the mode's rules and the mode's flag.
    private static string? ModeConflicts(bool census, bool full, bool affected, string? output, bool selfPolicy, string? target)
    {
        string mode = census ? "--census" : "--changed";

        if (full)
        {
            return $"{mode} cannot be combined with --full";
        }

        if (affected)
        {
            return $"{mode} cannot be combined with --affected";
        }

        if (output is not null)
        {
            return $"{mode} cannot be combined with --output";
        }

        if (selfPolicy)
        {
            return $"{mode} cannot be combined with --self-policy";
        }

        if (target is null)
        {
            return null;
        }

        return $"{mode} cannot be combined with a target; the target comes from gate.json";
    }
}