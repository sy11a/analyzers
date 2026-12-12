namespace Sy11a.Gate;

// The two $HOME guards of the restore sandbox (decision 0009 as amended
// 2026-10-28, #962), moved here from the lint's plan (#1369) so the lint's
// restore and sy11a-arch's restore refuse the same $HOME and the same
// writable roots with the same words: ResolveHome (once
// RestoreHomeBinds.ResolveHome) and RequireNotCoveringHome (once
// BuildSandboxPlan.RequireNotCoveringHome). The lint calls both unchanged.
public static class SandboxHomeGuards
{
    // The real $HOME, from the host environment: GateEnvironment forwards
    // HOME verbatim to the child, so the sandbox's $HOME is this one. The
    // decision allows no restore sandbox without the read-only $HOME bind,
    // so a HOME that is unset or relative, or that does not exist as a
    // directory, fails closed rather than running a restore that could
    // write its $HOME. A HOME that is itself a LINK fails closed too
    // (M-2): Path.GetFullPath is lexical, so the link would pass the
    // checks while the restore writes the target's spelling through the
    // --dev-bind / / - the read-only law would protect the link path only.
    // A link HIGHER up the spelling is judged since #1456
    // (RequireNoRepointableLink below).
    public static string ResolveHome()
    {
        string? raw = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw))
        {
            throw new BuildSandboxException(
                "$HOME is not set or not an absolute path; the restore sandbox cannot make it read-only (decision 0009, #962)");
        }

        string home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        if (!Directory.Exists(home))
        {
            throw new BuildSandboxException(RestoreHome.MissingHomeMessage(home));
        }

        if (string.Equals(Path.GetPathRoot(home), home, StringComparison.Ordinal))
        {
            throw new BuildSandboxException(
                $"$HOME ({home}) is a file system root; the restore sandbox cannot make it read-only without making everything read-only (decision 0009, #1043)");
        }

        DirectoryInfo info = new(home);
        if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new BuildSandboxException(
                $"$HOME ({home}) is a link; the restore sandbox cannot make it read-only (decision 0009, #962)");
        }

        RequireNoRepointableLink(home);
        return home;
    }

    // #1456: a link ABOVE $HOME in its spelling (/home -> var/home on
    // Silverblue). The folders above the real $HOME are mount points in
    // the sandbox (BuildSandboxArguments.HomeAncestorBinds), but a link is
    // no folder: one that lies in a folder the gate's account can write,
    // or own and so make writable, could be repointed by the sandboxed
    // code through --dev-bind / / at another tree, and the next run's
    // $HOME - its NuGet.Config, packages, SDK - would be that tree. A
    // spelling that resolves as itself passes. Otherwise its first link
    // must lie under folders the account cannot write or own (PR #1455's
    // owner and write rule, WritableParentWalk, from / down to the link's
    // folder), and it must be the ONLY link: its target, made absolute,
    // followed by the rest of the spelling is the real path. A second
    // link is refused rather than judged, and a spelling that cannot be
    // resolved is refused: a check that did not run is not a pass.
    // `home` is the fully qualified, normalised spelling ResolveHome made;
    // internal so the rows can judge a spelling without setting HOME.
    internal static void RequireNoRepointableLink(string home)
    {
        List<string> links = [];
        string real = PathHelper.ResolveFinalRecordingLinks(home, links)
            ?? throw new BuildSandboxException(CannotCheckLinkMessage(home, PathHelper.UnresolvableReason));

        if (PathSpelling.ResolvesAsSpelled(home, real))
        {
            return;
        }

        if (links.Count is 0)
        {
            throw new BuildSandboxException(
                CannotCheckLinkMessage(home, $"it resolves to {real} without a link on the way"));
        }

        string link = links[0];
        if (links.Count > 1)
        {
            throw new BuildSandboxException(TwoLinksMessage(home, link, links[1], real));
        }

        string? writable = WritableParentWalk.FirstWritableParent(link, reason => CannotCheckLinkMessage(home, reason));
        if (writable is not null)
        {
            throw new BuildSandboxException(
                $"$HOME ({home}) is spelled through the link {link}, which lies under {writable}, a folder the gate's account can write or make writable; sandboxed code could repoint it and plant another $HOME for the next run; set HOME to its real path {real} (decision 0009, #1456)");
        }

        RequireOneLinkSpelling(home, link, real);
    }

    // The one link's target, made absolute against the link's folder, and
    // the part of the spelling below the link must name the real path: a
    // target that needs a further link on its way to get there is a second
    // link, refused.
    private static void RequireOneLinkSpelling(string home, string link, string real)
    {
        string? target;
        try
        {
            target = new FileInfo(link).LinkTarget;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(CannotCheckLinkMessage(home, $"the link {link} cannot be read: {ex.Message}"), ex);
        }

        if (target is null)
        {
            throw new BuildSandboxException(CannotCheckLinkMessage(home, $"the link {link} is gone or no longer a link"));
        }

        string folder = Path.GetDirectoryName(link) ?? Path.DirectorySeparatorChar.ToString();
        string rest = Path.GetRelativePath(link, home);
        string spelled = Path.GetFullPath(string.Equals(rest, ".", StringComparison.Ordinal) ? target : Path.Join(target, rest), folder);
        if (PathSpelling.ResolvesAsSpelled(spelled, real))
        {
            return;
        }

        throw new BuildSandboxException(
            $"$HOME ({home}) is spelled through the link {link}, whose target {target} with the rest of the spelling ({spelled}) does not name its real path {real}; a further link lies on the way, and each link could be repointed on its own; set HOME to its real path {real} (decision 0009, #1456)");
    }

    private static string CannotCheckLinkMessage(string home, string reason) =>
        $"$HOME ({home}) cannot be checked for a link the sandboxed code could repoint ({reason}); the sandbox cannot vouch that no run moves it (decision 0009, #1456)";

    private static string TwoLinksMessage(string home, string first, string second, string real) =>
        $"$HOME ({home}) is spelled through two links, {first} and then {second}; the gate vouches for one link above $HOME at most, since each could be repointed on its own; set HOME to its real path {real} (decision 0009, #1456)";

    // M-1 (#962): a writable root that EQUALS $HOME or contains it would,
    // bound after the read-only $HOME, cover it and make all of it
    // writable - the plant channel the amendment closes - so the plan fails
    // closed instead, naming the root and $HOME. `sandboxSubject` names the
    // sandbox the refusal speaks for. No home (the probe and the pre-#962
    // callers) and an empty root (failed trust) check nothing.
    public static void RequireNotCoveringHome(string? root, string what, RestoreHome? home, string sandboxSubject)
    {
        ArgumentNullException.ThrowIfNull(what);
        ArgumentNullException.ThrowIfNull(sandboxSubject);
        if (home is null || string.IsNullOrEmpty(root))
        {
            return;
        }

        // One real spelling (#1043): a root that is a symlink to $HOME or
        // to an ancestor, or a $HOME that is itself a link, covers $HOME
        // under its real paths while the spellings differ. A path that
        // cannot be resolved (link cycle, unreadable link) is refused.
        // The check resolves the root's own spelling; the bind keeps the
        // original spelling, whose parent directories lie outside the reach
        // of the build (it can write only inside the bound root).
        string? realRoot = PathHelper.ResolveFinal(root);
        string? realHome = PathHelper.ResolveFinal(home.Home);
        if (realRoot is null || realHome is null)
        {
            // The refusal names the path that did not resolve (#1220).
            string unresolved = realRoot is null ? $"sandbox writable root {root} ({what})" : $"$HOME ({home.Home})";
            throw new BuildSandboxException(
                $"{unresolved} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {sandboxSubject} cannot prove $HOME stays read-only with the writable root {root} ({what}) (decision 0009, #1043)");
        }

        if (!EqualsOrUnder(home.Home, root) && !EqualsOrUnder(realHome, realRoot))
        {
            return;
        }

        throw new BuildSandboxException(
            $"sandbox writable root {root} ({what}) is $HOME ({home.Home}) or contains it; {sandboxSubject} cannot keep $HOME read-only (decision 0009, #962)");
    }

    // The lint plan's PathEqualsOrUnder, for the guard above and the run
    // temp directory's spelling checks (RunTempDirectory, #1388): both
    // sides in one canonical spelling (collapsed, no trailing separator,
    // the root keeps its one separator) and the OS path comparison
    // (ordinal, except on Windows).
    internal static bool EqualsOrUnder(string path, string root) =>
        PathHelper.EqualsOrUnder(Canonical(path), Canonical(root), PathComparison);

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string Canonical(string path)
    {
        string full = Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        return Path.TrimEndingDirectorySeparator(full);
    }
}
