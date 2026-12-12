namespace Sy11a.Gate.GitProcess;

// Where git is (R-005): the full path of the executable, resolved from the
// PATH entries only. A bare `git` is never started: on Windows the search
// of a bare name includes the current directory — the checked-out
// repository under check — so a planted `git.exe` there would run as the
// repository's own git. The same rules filter the PATH a gate's child
// runs with (#921, SafePath below): a program git looks up there by
// name cannot be one committed in the checkout either. The same rules
// answer for every program a gate starts (#951, ResolveProgram below):
// bwrap, tar, docker — a start of any of them by bare name would search
// the gate's own PATH, whose empty, relative or in-repository entries
// run a program committed in the checkout, and for bwrap that program
// would BE the sandbox.
public static class GitExecutable
{
    // The full path of git, or null when no PATH entry holds it. The null
    // is an answer of the runner, not a crash of the tool.
    //
    // Resolved on each call, not cached: the answer depends on the
    // repository root a caller passes, and a run may ask for several
    // roots. A caller passes the directory a probe starts from — before
    // the real root is known — and NormalizeRoot walks from it to the
    // nearest ancestor holding `.git`: that root, not the start
    // directory, is the one whose PATH entries are skipped. A cache
    // keyed by (PATH, current directory, root) would buy little over a
    // few file-system calls per path component of each PATH entry
    // next to the process start each answer serves, and each call
    // being stateless, concurrent callers are safe without one.
    //
    // Internal (#1219): the PATH rules without the ownership check are no
    // start site's answer; a caller outside this assembly takes
    // ResolveTrusted, and the test projects reach this through
    // InternalsVisibleTo.
    internal static string? Resolve(string? repositoryRoot = null)
    {
        // Never throws: an unreadable path is no git found — callers fail closed on null.
        try
        {
            return FindOnPath(ExecutableName, NormalizeRoot(repositoryRoot));
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // #1042: git as every START site needs it - the lookup of Resolve with the
    // ownership check of SandboxProgramTrust on its answer (the root-owned,
    // unwritable chain docker, tar and bwrap pass), so a git planted in a
    // user-writable directory of a trusted PATH entry (~/.local/bin) is
    // refused instead of run with the gate's privileges. Resolve alone is
    // the PATH rules without the owner check: no site that starts git calls
    // it. The refusal text names the path and the condition; both members
    // null is "found on no trusted PATH entry", the callers' own not-found
    // report.
    public static SandboxProgramResolution ResolveTrusted(string? repositoryRoot = null)
        => SandboxProgramTrust.Resolve("git", repositoryRoot ?? string.Empty, "git executable");

    // #951: the full path of any program a gate starts by name, resolved
    // by Resolve's own rules — there is no second copy of them: the first
    // trusted PATH entry (SafeDirectoryOn) that holds `programName`
    // (`.exe` on Windows), or null when none does. The working directory
    // of such a start sits inside the code under check, so a bare name
    // searched the gate's own PATH — an empty entry (`:/usr/bin`), a
    // relative one, or one inside the checkout (`<checkout>/bin` from
    // the checkout's direnv) runs a committed `bwrap`, `tar` or `docker`
    // instead of the real one, and a fake bwrap would BE the sandbox
    // (dotnet never goes through here: DotnetHost resolves it from the
    // running host, not the PATH).
    // The name must be a bare file name: anything holding a directory
    // separator is rejected (ArgumentException) — a path is not looked
    // up, a caller that already has one starts it directly. Like
    // Resolve, the lookup itself never throws: an unreadable path is no
    // program found. Internal (#1219), as Resolve is: the start sites go
    // through SandboxProgramTrust.Resolve, which adds the ownership check.
    // `otherRoot` is a second root whose PATH entries are skipped as well (#1219): the vacuity run's
    // sandbox program skips the real checkout AND the base tree it runs in.
    internal static string? ResolveProgram(string programName, string? repositoryRoot = null, string? otherRoot = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(programName);
        if (programName.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || programName.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("the program name must be a bare file name, not a path", nameof(programName));
        }

        try
        {
            return FindOnPath(ExecutableNameOf(programName), WithOtherRoot(NormalizeRoot(repositoryRoot), NormalizeRoot(otherRoot)));
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // The root pair with a second root's two spellings riding along; with no second root the
    // first root is returned as it is, and with no first root the second one stands alone.
    private static RepositoryRoot? WithOtherRoot(RepositoryRoot? root, RepositoryRoot? other)
    {
        if (other is not { } second)
        {
            return root;
        }

        return root is { } first
            ? first with { OtherLexical = second.Lexical, OtherReal = second.Real }
            : second;
    }

    // The PATH a child of the gate runs with (#921): the process's own
    // PATH with every entry dropped that could run a program of the code
    // under review. Git resolves some programs by NAME on its PATH — a
    // credential helper or a pager named without a path in a config, and
    // any key that joins them later — and the #893 review reproduced a
    // `true` committed in the checkout running when the PATH a child
    // inherited held `:/usr/bin` or `<checkout>/bin:/usr/bin`. The rules
    // are Resolve's own, one copy of them (SafeDirectoryOn, shared with
    // FindOnPath): an entry is dropped when it is empty (the current
    // directory by PATH convention), not fully qualified (relative to
    // where the run started — the same hole), at or below the current
    // directory or the repository root — each lexically and after
    // resolving links — or a directory whose links cannot be resolved.
    // One more rule guards the joining itself: an entry is dropped when
    // its real directory or its lexical full path holds the PATH
    // separator — a quote on Windows, whose PATH parsing treats one
    // specially — for joined back with that separator it would split
    // into entries never checked: /tmp/a:<repo>/bin, a real directory
    // anyone can make, passes as one directory outside the repository
    // and splits into /tmp/a and <repo>/bin.
    // A kept entry is the REAL directory the checks ran on, not the
    // entry as spelled: the child's lookup is done by the kernel, which
    // resolves `..` AFTER following symlinks, not lexically as
    // Path.GetFullPath does — an entry `<x>/outside/link/../bin`, where
    // link points into the repository, passes the checks lexically
    // (`<x>/outside/bin`) yet the child searches `<repo>/..../bin`. The
    // real directory is what was checked, so the child's lookup searches
    // exactly that. Two entries that resolve to the same real directory
    // may both be kept — a duplicate searches nothing new; no dedupe.
    // The kept entries keep their order and PATH's own separator. A
    // process PATH that is unset or empty, or whose every entry is
    // dropped, is not answered as the empty string: the answer is a
    // fixed trusted fallback — /usr/bin then /bin, the system
    // directory on Windows — filtered by these same rules, so a
    // fallback entry the rules drop (a repository at /usr, say) is not
    // kept. The fallback exists because the child must not run with
    // PATH unset or empty: an empty PATH is one empty entry — the
    // current directory, the checkout. An unset PATH is harmless only
    // for a GIT child, whose unset PATH git replaces with its own
    // setup_path list (<exec-path>:/usr/bin:/bin); a NON-git child —
    // the arch gate's jscpd and node, and an sh -c under them — falls
    // to the shell's built-in default instead, and upstream bash's
    // ends in `.`: the checkout again. Only an answer that is empty
    // even after the fallback is the empty string, and the caller then
    // answers with a sentinel PATH that searches nothing — removed
    // outright on Windows: the last resort, taken when no trusted
    // entry is left to give. What the lexical/real comparison cannot
    // see, no rule here catches: a bind mount of the repository — a
    // real path with no link to resolve; a case-folded directory
    // (ext4 casefold, vfat), which the Ordinal comparison reads as a
    // different name; Unicode NFC/NFD on macOS; and on Windows the
    // \\?\ and \\localhost\C$ spellings, 8.3 short names and subst
    // drives. Each needs an odd spelling in the operator's own PATH;
    // none is repository content.
    public static string SafePath(string? repositoryRoot = null)
    {
        // Never throws: like Resolve, a path that cannot be read is no
        // entry kept — the empty string, which alone sends the caller
        // to its last resort, the sentinel PATH on non-Windows and the
        // removal on Windows: the fallback, too, can lose every entry.
        try
        {
            return FilteredPath(NormalizeRoot(repositoryRoot));
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return string.Empty;
        }
    }

    // The first trusted PATH entry holding the executable, built by
    // CandidateOn on the entries the rules keep. One method for every
    // name a gate starts (#951): git through Resolve, any other program
    // through ResolveProgram.
    private static string? FindOnPath(string executableName, RepositoryRoot? root)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        CurrentDirectory current = CurrentDirectories();

        foreach (string entry in path.Split(Path.PathSeparator))
        {
            string? candidate = CandidateOn(entry, executableName, root, current);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    // The PATH a child runs with: the process's own PATH filtered by
    // the rules, and — when that filters to empty — a fixed trusted
    // fallback, filtered by the same one copy of them.
    private static string FilteredPath(RepositoryRoot? root)
    {
        // The process's own PATH: a PATH a caller pre-set on the start
        // info is not read here.
        string? path = Environment.GetEnvironmentVariable("PATH");
        string filtered = string.IsNullOrEmpty(path)
            ? string.Empty
            : FilteredPath(root, path.Split(Path.PathSeparator));

        // Nothing left of the process PATH — it unset or empty, or
        // every entry of it dropped — is not handed back as the empty
        // string: the trusted fallback below answers instead.
        return filtered.Length is 0 ? FilteredPath(root, TrustedPathEntries()) : filtered;
    }

    // One copy of the rules, for both lists the method above filters:
    // the entries of the process PATH and the trusted fallback.
    private static string FilteredPath(RepositoryRoot? root, string[] entries)
    {
        CurrentDirectory current = CurrentDirectories();

        List<string> kept = [];
        foreach (string entry in entries)
        {
            string? real = SafeDirectoryOn(entry, root, current);
            if (real is not null)
            {
                kept.Add(real);
            }
        }

        return string.Join(Path.PathSeparator, kept);
    }

    // The fixed trusted entries a process PATH that filtered to empty
    // falls back to (#921): /usr/bin then /bin on Unix, the system
    // directory on Windows. Fixed, not read from the host: what a child
    // falls to when its PATH is gone must be the same trusted list on
    // every host, and each entry is still held to the rules above — an
    // entry they drop (a repository at /usr, say) is not kept.
    private static string[] TrustedPathEntries()
        => OperatingSystem.IsWindows() ? [Environment.SystemDirectory] : ["/usr/bin", "/bin"];

    // The current directory in both spellings, resolved once for the
    // whole walk: getcwd returns the spelling the process was started
    // from, which may be a linked one. Unresolvable falls back to the
    // lexical spelling, the one testable at all.
    private static CurrentDirectory CurrentDirectories()
    {
        string lexical = Path.TrimEndingDirectorySeparator(Directory.GetCurrentDirectory());
        int linksLeft = LinkLimit;
        return new CurrentDirectory(lexical, ResolveRealDirectory(lexical, ref linksLeft) ?? lexical);
    }

    // The real directory of one PATH entry that is safe to search, or
    // null when the entry is skipped: empty (the current directory by
    // PATH convention), not fully qualified (relative to where the run
    // started — the same hole), the current directory itself, a
    // directory below it, or — when a repository root is given — the
    // root or a directory below it. Each of those tests is then repeated
    // on the entry's real directory. Both spellings are also dropped
    // when either cannot be one entry of a joined PATH — it holds the
    // PATH separator itself, or a quote on Windows. One method, shared
    // by FindOnPath and SafePath (#921): the rules of the one are the
    // rules of the other, with no second copy to drift. A quoted
    // Windows entry ("C:\Program Files\x") is dropped as not fully
    // qualified: that fails closed, and costs only availability.
    private static string? SafeDirectoryOn(string entry, RepositoryRoot? root, CurrentDirectory current)
    {
        if (entry.Length is 0 || !Path.IsPathFullyQualified(entry))
        {
            return null;
        }

        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry));
        if (IsCurrentDirectoryOrRootOrBelow(directory, root, current.Lexical, current.Real))
        {
            return null;
        }

        // The same test on the entry's real directory: a direnv may put
        // $PWD/bin on PATH in $PWD's linked spelling —
        // /home/u/link-to-repo/bin — and getcwd and the repository root
        // are no more guaranteed to be real paths than the entry is — a
        // caller passes ~/repos/x for /data/repos/x — so the test above
        // compares spellings that need not meet. An entry whose links
        // cannot be resolved is skipped, not trusted.
        int linksLeft = LinkLimit;
        string? realDirectory = ResolveRealDirectory(directory, ref linksLeft);
        if (realDirectory is null
            || IsCurrentDirectoryOrRootOrBelow(realDirectory, root, current.Lexical, current.Real))
        {
            return null;
        }

        // The separator cannot ride back into a PATH inside a kept
        // directory: SafePath joins the kept entries with
        // Path.PathSeparator, and a real directory can hold that very
        // character — /tmp/a:<repo>/bin, which anyone can make, passes
        // every check above as one directory outside the repository,
        // then splits into /tmp/a and <repo>/bin, the second a
        // directory never checked. The lexical full path is held to the
        // same rule, and on Windows a quote is rejected too: the
        // parsing of a PATH there treats quotes specially, so one in a
        // directory could move where an entry ends. The lexical half of
        // the test can fire only on Windows — the quote — for an entry
        // from Split(PathSeparator) never holds the separator itself.
        if (CannotBeOnePathEntry(realDirectory) || CannotBeOnePathEntry(directory))
        {
            return null;
        }

        return realDirectory;
    }

    // One PATH entry to a candidate full path: the entry's real
    // directory — the one whose checks passed — with the executable in
    // it. The existence check is the lookup's alone; SafePath keeps an
    // entry that holds no git, a child may still find its own program
    // there.
    private static string? CandidateOn(string entry, string executableName, RepositoryRoot? root, CurrentDirectory current)
    {
        string? realDirectory = SafeDirectoryOn(entry, root, current);
        if (realDirectory is null)
        {
            return null;
        }

        // Built from the real directory: the path whose checks passed is
        // the path that runs.
        string candidate = Path.Combine(realDirectory, executableName);
        return File.Exists(candidate) ? candidate : null;
    }

    // The directory with the symlinks in it resolved, component by
    // component: each component that is a link (LinkTarget not null) is
    // replaced by its final target, resolved against the real path of the
    // components above it. Null when a link target has a `..` after a named
    // segment, the IO calls throw, the link
    // budget is spent, or a link's target cannot be resolved: the
    // caller skips such an entry. linksLeft is one
    // budget for the whole resolution, not one per recursion: passed by
    // reference, so the links followed up the parent chain and into
    // every link target are all charged to the same counter — one spent
    // before each ResolveLinkTarget, the resolution giving up at zero.
    // A per-chain budget would let a crafted symlink tree spend it once
    // per branch — combinatorial work — and a link chain that never
    // ends is a stack overflow, which no catch turns back into an
    // answer.
    // Internal because #961's SandboxProgramTrust resolves the final
    // component of a sandbox program through this same walk — a file
    // path walks like a directory one, and the one-budget rule above is
    // the rule its callers get too.
    internal static string? ResolveRealDirectory(string directory, ref int linksLeft)
    {
        LinkChain? chain = ResolveLinkChain(directory, ref linksLeft);
        return chain?.RealPath;
    }

    // The chain of the links one path's final component follows, one hop at
    // a time, and the real path the chain ends at (#995 item 5). The chain
    // holds every hop's target in order — the first hop first — each target
    // resolved the way ResolveRealDirectory resolves a path, so a caller
    // that must check the directories the exec traverses sees every one of
    // them: the INTERMEDIATE hops' own directories are among them. A
    // whole-chain resolution (the old returnFinalTarget: true, which
    // resolved the chain inside the C library and named only its end) never
    // named them, and an unnamed directory is an unchecked one: the exec
    // resolves the chain one hop at a time, so it traverses those
    // directories, and a user-writable one among them lets the user swap
    // the program between the resolution and the exec.
    // The directories the chain's paths run through are resolved the same
    // way, and the chain names every link it followed on the way, the
    // directory links among them (Links): a directory link is read from
    // its lexical containing directory, which the resolved path no longer
    // names, so the caller checks that directory too (#995 item 5, the
    // directory links).
    // One hop per budget unit: the counter is spent before each hop, so a
    // chain of links spends the budget as the kernel's own limit counts it,
    // and a chain that never ends (a loop) gives up with the budget spent —
    // the caller refuses it, as it refused it before.
    // Null when the chain cannot be resolved: an unresolvable link, a link
    // target with a `..` after a named segment, a
    // vanished file or a spent budget.
    internal static LinkChain? ResolveLinkChain(string path, ref int linksLeft)
    {
        string? refusal = null;
        return ResolveLinkChain(path, ref linksLeft, ref refusal);
    }

    // As above; `refusal` is set (first one wins) to the message naming the link
    // and its target when the chain was refused for a `..` segment after a named
    // one in a link target (the kernel applies that `..` AFTER following a
    // directory link, so the lexical collapse would check the wrong directory).
    // A leading `..` is fine: the link's own directory is already resolved.
    internal static LinkChain? ResolveLinkChain(string path, ref int linksLeft, ref string? refusal)
    {
        try
        {
            string? parent = Path.GetDirectoryName(path);
            if (parent is null)
            {
                return new LinkChain([], path, []);
            }

            List<string> links = [];
            string? realParent = ResolveDirectory(parent, ref linksLeft, links, ref refusal);
            if (realParent is null)
            {
                return null;
            }

            string current = Path.Combine(realParent, Path.GetFileName(path));
            return FollowChain(current, ref linksLeft, links, ref refusal);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // A directory resolved as ResolveRealDirectory resolves it, with every
    // link the resolution followed added to `links`: the links of the
    // directory's own chain and those of the directories it ran through.
    // Null as ResolveRealDirectory is null (it includes a link target with a
    // `..` after a named segment).
    private static string? ResolveDirectory(string directory, ref int linksLeft, List<string> links, ref string? refusal)
    {
        LinkChain? chain = ResolveLinkChain(directory, ref linksLeft, ref refusal);
        if (chain is null)
        {
            return null;
        }

        links.AddRange(chain.Value.Links);
        return chain.Value.RealPath;
    }

    // The walk of the chain itself, one hop at a time, from the path the
    // final component names: the hop's own path with its directory chain
    // resolved, the hop added to the chain, and the walk continued from it.
    // The budget is spent before each hop, so a chain that never ends (a
    // loop) gives up with the budget spent — the caller refuses it, as it
    // refused it before. Every link the walk follows is added to `links`,
    // after the links of the directories that were resolved on the way.
    // Null when the chain cannot be resolved: an unresolvable link, a link
    // target with a `..` after a named segment, a
    // vanished file or a spent budget.
    private static LinkChain? FollowChain(string current, ref int linksLeft, List<string> links, ref string? refusal)
    {
        List<string> hops = [];
        while (true)
        {
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            string? linkTarget = info.LinkTarget;
            if (linkTarget is null)
            {
                return new LinkChain(hops, current, links);
            }

            if (linksLeft is 0)
            {
                return null;
            }

            linksLeft--;
            links.Add(current);
            if (HasInnerParentSegment(linkTarget))
            {
                refusal ??= $"{current}: the link target '{linkTarget}' has a '..' that follows a named segment,"
                    + " which the kernel resolves after following that segment if it is a link";
                return null;
            }

            // The one read of the link is the one tested above: the hop is
            // built from it, not from a second read.
            string hopPath = Path.GetFullPath(
                Path.IsPathFullyQualified(linkTarget)
                    ? linkTarget
                    : Path.Join(Path.GetDirectoryName(current), linkTarget));
            string? hop = ResolveHop(hopPath, ref linksLeft, links, ref refusal);
            if (hop is null || !(File.Exists(hop) || Directory.Exists(hop)))
            {
                // The hop's target cannot be resolved, or it is gone: the
                // chain does not end at a real file, and the caller
                // refuses it as one.
                return null;
            }

            hops.Add(hop);
            current = hop;
        }
    }

    // A `..` segment that follows a named segment (`d/..`): a leading run of `..`
    // is resolved from the link's own, already resolved, directory.
    private static bool HasInnerParentSegment(string? linkTarget)
    {
        bool named = false;
        foreach (string segment in (linkTarget ?? string.Empty).Split('/'))
        {
            if (segment is "" or ".")
            {
                continue;
            }

            if (segment is "..")
            {
                if (named)
                {
                    return true;
                }
            }
            else
            {
                named = true;
            }
        }

        return false;
    }

    // The hop's own path with its directory chain resolved: the path the exec
    // continues with, after the kernel resolved the directories of the link
    // that named it; the links those directories followed are added to
    // `links`. Null when those directories cannot be resolved.
    private static string? ResolveHop(string hop, ref int linksLeft, List<string> links, ref string? refusal)
    {
        string? parent = Path.GetDirectoryName(hop);
        if (parent is null)
        {
            return hop;
        }

        string? realParent = ResolveDirectory(parent, ref linksLeft, links, ref refusal);
        return realParent is null ? null : Path.Combine(realParent, Path.GetFileName(hop));
    }

    // The chain of the links one path's final component follows and the real
    // path the chain ends at: the hops in order (the first hop first) and the
    // path the exec ends up with, and every link the resolution followed, by
    // the lexical path the link lives at: the links of the directories the
    // paths ran through first, then the chain's own, each in the order it
    // was followed. The ancestors of a link are the directories the kernel
    // reads it from.
    internal readonly record struct LinkChain(IReadOnlyList<string> Hops, string RealPath, IReadOnlyList<string> Links);

    // The link budget a resolution starts with: 40, the kernel's own
    // limit on the links one path resolution follows (Linux refuses the
    // 41st with ELOOP). One budget for the whole resolution, not one
    // per chain: every recursion of the resolution draws from the same
    // counter, so a crafted symlink tree cannot turn it into
    // combinatorial work. Internal because #961's SandboxProgramTrust
    // starts its own walk of a sandbox program's final component from
    // the same constant — there is one budget size, not one per caller.
    internal const int LinkLimit = 40;

    // `git.exe` on Windows and nothing else: `git.cmd` is not accepted, it
    // would run through cmd.exe, an interpreter the gate does not hand its
    // arguments to.
    private static string ExecutableName => ExecutableNameOf("git");

    // The file name a lookup searches for: the name as given, `.exe`
    // appended on Windows. One spelling for every program (#951): git's
    // own and every name ResolveProgram takes.
    private static string ExecutableNameOf(string programName)
        => OperatingSystem.IsWindows() ? programName + ".exe" : programName;

    // The repository root whose PATH entries are skipped, in both
    // spellings: the lexical root and the real root. Both are kept
    // because the root can be spelled either way — a caller passes
    // ~/repos/x for /data/repos/x, and ~/repos/x's lexical ancestors
    // are not /data/repos/x's real ones — so an entry is skipped when
    // it sits at or below either spelling.
    private readonly record struct RepositoryRoot(string Lexical, string Real, string? OtherLexical = null, string? OtherReal = null);

    // The current directory in the two spellings an entry is checked
    // against: the lexical one getcwd returned and its real one.
    private readonly record struct CurrentDirectory(string Lexical, string Real);

    // The repository root pair, found from the directory a caller gave —
    // the directory a probe starts from, before the real root is known.
    // A relative directory resolves against the current directory, the
    // same directory the entry check below starts from. The real root —
    // the nearest `.git` up the real path — is found first and the
    // lexical root derived from it (LexicalRoot), never found by walking
    // the lexical spelling: that walk can land on a far ancestor. A
    // given path whose links cannot be resolved is walked as it is
    // spelled: the lexical root is then the only root there is.
    private static RepositoryRoot? NormalizeRoot(string? repositoryRoot)
    {
        if (string.IsNullOrEmpty(repositoryRoot))
        {
            return null;
        }

        string given = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryRoot));
        int linksLeft = LinkLimit;
        string real = ResolveRealDirectory(given, ref linksLeft) ?? given;
        string realRoot = NearestGitAncestor(real);
        return new RepositoryRoot(LexicalRoot(given, real, realRoot), realRoot);
    }

    // The lexical spelling of the root NearestGitAncestor found on the
    // real path: the real walk stripped so many trailing components to
    // reach the real root, and the lexical root is the lexical path
    // with the same components stripped — but only while each stripped
    // component bears the same name on both spellings. At the first
    // mismatch the spellings have parted ways — the link does not bear
    // its target's name, as ~/link-to-sub for /data/repo/sub — and the
    // real root alone fills the lexical slot: walking the lexical
    // spelling instead could climb past the link to a far ancestor — a
    // dotfiles ~/.git — and skip every ~/... entry.
    private static string LexicalRoot(string given, string real, string realRoot)
    {
        string lexical = given;
        string walked = real;
        while (!string.Equals(walked, realRoot, PathComparison))
        {
            string? parent = Path.GetDirectoryName(walked);
            string? lexicalParent = Path.GetDirectoryName(lexical);
            if (parent is null
                || lexicalParent is null
                || !string.Equals(Path.GetFileName(lexical), Path.GetFileName(walked), PathComparison))
            {
                return realRoot;
            }

            lexical = lexicalParent;
            walked = parent;
        }

        return lexical;
    }

    // The NEAREST ancestor of the start directory — the start directory
    // itself included — that holds a `.git` entry, a directory or a file
    // (a file covers worktrees and submodules). A run started inside a
    // submodule therefore takes the submodule as the root, so PATH
    // entries under the superproject but outside the submodule are
    // kept — git's own discovery stops at the submodule too — while the
    // current-directory check still drops entries at or below the cwd.
    // The nearest, not the outermost: a dotfiles repository in the home
    // directory would otherwise make every ~/... PATH entry skipped. No
    // `.git` up the chain: the start directory is the answer. Git is
    // not run for this — a planted one would answer.
    private static string NearestGitAncestor(string start)
    {
        string directory = start;
        while (true)
        {
            string gitEntry = Path.Combine(directory, ".git");
            if (Directory.Exists(gitEntry) || File.Exists(gitEntry))
            {
                return directory;
            }

            string? parent = Path.GetDirectoryName(directory);
            if (parent is null)
            {
                return start;
            }

            directory = parent;
        }
    }

    // True when the directory is the current directory or the repository
    // root — each in its lexical and its real spelling — or lies below
    // any of the four: a PATH entry such as <repo>/bin, added to the
    // environment by a direnv of the checkout, would otherwise run a git
    // committed in the very repository under check. Every spelling
    // arrives with its trailing separator trimmed, so an entry written
    // with one and the same entry without it are one answer.
    private static bool IsCurrentDirectoryOrRootOrBelow(
        string directory,
        RepositoryRoot? root,
        string currentDirectory,
        string realCurrentDirectory)
    {
        if (IsRootOrBelow(directory, currentDirectory)
            || IsRootOrBelow(directory, realCurrentDirectory))
        {
            return true;
        }

        return root is { } repositoryRoot
            && (IsRootOrBelow(directory, repositoryRoot.Lexical)
                || IsRootOrBelow(directory, repositoryRoot.Real)
                || (repositoryRoot.OtherLexical is { } otherLexical && IsRootOrBelow(directory, otherLexical))
                || (repositoryRoot.OtherReal is { } otherReal && IsRootOrBelow(directory, otherReal)));
    }

    // The same test the current directory gets, run for the repository
    // root as well: a direnv of the checkout may put <repo>/bin on PATH
    // even when the gate runs from elsewhere, so an entry at or below the
    // root is skipped wherever the run started. A root that is itself a
    // drive or filesystem root (`/`, `C:\`) already ends in the separator
    // and is the prefix as it is: appended to, it would read `//` and
    // skip nothing below it.
    private static bool IsRootOrBelow(string directory, string root)
    {
        string below = root.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? root
            : root + Path.DirectorySeparatorChar;
        return string.Equals(directory, root, PathComparison)
            || directory.StartsWith(below, PathComparison);
    }

    // True when the directory cannot serve as one entry of a joined
    // PATH: it holds the separator SafePath joins the kept entries with
    // — a character a real directory can contain, /tmp/a:<repo>/bin —
    // or, on Windows, a double quote, which the parsing of a PATH there
    // treats specially.
    private static bool CannotBeOnePathEntry(string directory)
    {
        return directory.Contains(Path.PathSeparator, StringComparison.Ordinal)
            || (OperatingSystem.IsWindows() && directory.Contains('"', StringComparison.Ordinal));
    }

    // Windows and macOS file systems do not carry case; other Unix ones
    // do. Ignoring case only ever skips more entries.
    private static StringComparison PathComparison
    {
        get
        {
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            {
                return StringComparison.OrdinalIgnoreCase;
            }

            return StringComparison.Ordinal;
        }
    }
}
