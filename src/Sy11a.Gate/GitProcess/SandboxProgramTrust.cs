using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.GitProcess;

// #961: the ownership check of a program the gate starts by a resolved full
// path, on top of #951's resolution. It began with the program that IS a
// gate boundary, the build sandbox's bwrap, and guards the others by the
// same rules: docker and tar (#979), git (GitExecutable.ResolveTrusted) and
// gh (#1042). The comments below say "sandbox program" for the bwrap case
// they were written for; every rule holds for each guarded program, and only
// the noun in a refusal differs (the Resolve overload with a description).
// #951 resolves such a program to a full path from the trusted PATH
// entries, but "trusted"
// there means absolute, outside the repository and outside the current
// directory — not unwritable by the user. The user can plant
// ~/.local/bin/bwrap — first on PATH on Fedora — and repository code
// running before the sandbox starts (Lint's restore runs with $HOME
// writable; sy11a-test runs repository MSBuild unsandboxed) can plant it
// too: every later gate run would start the fake as its sandbox while
// reporting the build as sandboxed. The mechanical rule that closes it:
// the exec resolves through BOTH chains — the directory of the name the
// callers start and the target's real path — and through every
// intermediate hop's directory when the final component chains through
// symlinks; the resolved candidate is accepted only when both chains
// pass. Walk 1, the candidate's own
// directory chain: every ancestor directory of the candidate's
// directory, up to and including the filesystem root, owned by root
// (uid 0) and carrying no group-write and no other-write bit — the
// candidate's directory is real already (#951's ResolveProgram built it
// from the entry's real directory), so this walk needs no link budget,
// only ownership. Walk 2, the real path: the chain of the links the final
// component follows, followed ONE HOP AT A TIME (#995 item 5), the resolved
// file itself root-owned AND every ancestor directory of that real path
// under the same rule — and for every INTERMEDIATE hop of the chain, every
// ancestor directory of that hop too: the exec resolves the chain one hop
// at a time and traverses those directories, so a root-owned first link
// pointing through a user-writable directory back to a root-owned file is
// refused now. A whole-chain resolution named only the END of the chain,
// and the directories on the way there were never checked. The
// candidate FILE's own ownership is not separately stated: when it is
// not a symlink the real-path file check IS the candidate check; when
// it is one, its swappability is bounded by its directory, which walk
// 1 holds. Resolve still answers the CANDIDATE as the path — the
// callers exec that lexical name — which walk 1 makes safe: a
// root-owned name directory cannot have its entry swapped between
// resolution and exec (#962's window). A plain user-owned plant and a
// user-directory symlink both refuse — ~/.local/bin/bwrap pointing at
// the clean /usr/bin/bwrap fails walk 1 — while a root-chain install
// (/usr/local/bin/bwrap -> /usr/bin/bwrap, /usr/local/bin root-owned)
// passes both walks. An unresolvable link, a vanished file or a spent
// link budget refuses.
// The rules are mechanical on purpose, stricter than "writable by the
// user": a group-writable root-owned directory is refused even when the
// user is in no such group — whether a bit bites must not depend on the
// user's group list — and a gate running as root keeps the same rule:
// the owner and the mode bits are what they are, whatever this run could
// get away with. Hardlinks are out of scope: Linux's
// protected_hardlinks (on by default) already stops an unprivileged user
// hardlinking into a root-owned file. What no lexical or real walk can
// see, no rule here catches either — the same limits
// GitExecutable.SafePath states: a bind mount of the repository is a
// real path with no link to resolve; a case-folded directory (ext4
// casefold, vfat) reads as a different name; Unicode NFC/NFD on macOS.
// None of those hides an owner or a mode bit.
// The FIRST candidate that fails the check refuses the whole resolution:
// there is no second lookup and no scanning on to a later PATH entry. A
// planted bwrap on a trusted PATH entry is itself the attack — quietly
// taking the next entry would hide it while every other consumer of
// that PATH (git through Resolve, every child through SafePath) keeps
// running the plant — so the answer fails closed and visible, and the
// caller reports it under its own sandbox id with this text as the
// message. A program no trusted PATH entry
// holds is NOT a refusal: both members of the resolution are null and
// the callers keep their own not-found reporting and ids (#951's shape,
// unchanged).
// An interop failure of the owner check is a refusal as well, never a
// crash of the gate: the read that failed is named by the type of the
// failure, and the resolution refuses. Only the fatal ones — an
// out-of-memory, a stack overflow, an access violation, a corrupted
// state — keep propagating: there the process itself is not in a state
// where a refusal is an answer.
public static class SandboxProgramTrust
{
    // The seam of the ownership read: a test may replace the libc stat
    // with an answer of its own. It exists so a test can drive the
    // shapes a test user cannot create — a root-owned file, a
    // root-owned world-writable directory — and so the branches of the
    // check are reachable. PRODUCTION NEVER SETS IT: it is null there,
    // always, and the real libc read runs — the seam changes no
    // behaviour of the gate. When it is set, it answers EVERY ownership
    // read — the resolved real file, the directories of the candidate's
    // own name, the directories of its real path — instead of the libc
    // stat: the owner uid and the mode bits of the path, or null when
    // the path cannot be read (the same answer the real read gives).
    // The default is null, and a test pins that. The platform
    // limitation above the walk stands: the seam replaces the read, not
    // the platform's answer, so a test that drives it runs where the
    // check reads — Linux on x64 or arm64.
    // A TEST THAT SETS IT MUST SET IT BACK TO NULL WHEN IT ENDS: the
    // seam is static, and it leaks into every test that runs after it.
    internal static Func<string, (uint Uid, uint Mode)?>? OwnershipRead { get; set; }

    // #951's lookup with #961's ownership check on its answer: no second
    // copy of the PATH rules — ResolveProgram answers the first trusted
    // PATH entry holding the program, and this class only decides whether
    // that answer may run. Never throws: every condition below answers
    // with a member of the resolution.
    public static SandboxProgramResolution Resolve(string programName, string repositoryRoot)
        => Resolve(programName, repositoryRoot, _sandboxProgramWording);

    // #979: the same check for the other programs the gate starts by a
    // resolved full path whose swap would run attacker code with the gate's
    // privileges - docker (sy11a-test's medium and large tiers) and tar
    // (sy11a-catalog's extraction). The rules are the sandbox program's,
    // unchanged; only the noun in the refusal differs, so the message names
    // the program that was refused ("docker", "tar") and not a sandbox.
    public static SandboxProgramResolution Resolve(string programName, string repositoryRoot, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        return Resolve(programName, repositoryRoot, new Wording(description, $"the {description} owner check"));
    }

    // #1219: the sandbox program of a run whose tree is not the checkout (the vacuity run) skips the
    // PATH entries of BOTH roots: the real checkout and the tree the run executes in.
    public static SandboxProgramResolution ResolveSkippingBoth(string programName, string repositoryRoot, string otherRoot)
        => Resolve(programName, repositoryRoot, _sandboxProgramWording, otherRoot);

    private static readonly Wording _sandboxProgramWording = new("sandbox program", "the sandbox-program owner check");

    // The nouns a refusal uses: the program ("sandbox program", "docker
    // executable") and the check ("the sandbox-program owner check").
    private readonly record struct Wording(string Noun, string Check);

    private static SandboxProgramResolution Resolve(string programName, string repositoryRoot, Wording wording, string? otherRoot = null)
    {
        string? candidate = GitExecutable.ResolveProgram(programName, repositoryRoot, otherRoot);
        if (candidate is null)
        {
            // Not found on any trusted PATH entry: not a refusal. The
            // callers keep their own not-found conditions and ids.
            return default;
        }

        string? limitation = UnixStat.HostLimitation(wording.Check);
        if (limitation is not null)
        {
            return Refused($"{candidate}: {limitation}");
        }

        // The final component may be a symlink, so one of the two
        // ownership walks runs on the candidate's REAL path:
        // GitExecutable's own component walk under its one 40-link
        // budget for the whole resolution. The walk follows the chain one
        // hop at a time and names every hop, so the intermediate hops' own
        // directories are checked too (#995 item 5) - a whole-chain
        // resolution named only the end of the chain, and the directories
        // the exec traverses on the way there were never checked. Null is
        // an unresolvable link, a vanished file or a spent budget - refused,
        // not trusted.
        int linksLeft = GitExecutable.LinkLimit;
        string? dotDotRefusal = null;
        GitExecutable.LinkChain? chain = GitExecutable.ResolveLinkChain(candidate, ref linksLeft, ref dotDotRefusal);
        if (chain is null && dotDotRefusal is not null)
        {
            return Refused(dotDotRefusal);
        }

        if (chain is null)
        {
            return Refused(
                $"{candidate}: its final component could not be resolved to a real file within"
                + $" {GitExecutable.LinkLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)} followed links"
                + " (a dangling or looping symlink, or a vanished file)");
        }

        string? violation = OwnershipViolation(candidate, chain.Value, wording);
        return violation is null ? new SandboxProgramResolution(candidate, Refused: null) : Refused(violation);
    }

    // Whether the ownership check can run at all is checked once before the
    // walk (UnixStat.HostLimitation): it reads the libc stat, which exists
    // only on Linux and whose layout the gate declares only for two
    // architectures. Anything else is refused with the limitation named,
    // never answered by a check that never ran.

    // The violated condition, if any, on BOTH chains the exec resolves
    // through. Walk 1 first, the candidate's own directory chain: every
    // ancestor of the name the callers start, up to and including the
    // filesystem root — that directory is real already (#951's
    // ResolveProgram built it from the entry's real directory), so this
    // walk states ownership only, no link budget of its own. Then walk
    // 2, the real path: the resolved file itself and EVERY ancestor
    // directory of it — the weakest directory owns the answer, so every
    // level is checked, not just the one holding the file. Then the
    // INTERMEDIATE hops' own directories (#995 item 5): the chain of the
    // links the final component follows, one hop at a time, and every hop's
    // ancestor directory — the directories the exec traverses on its way
    // from the candidate's own name to the real file. A whole-chain
    // resolution named only the end of that chain, so a user-writable
    // directory among the hops was never checked, and the user could swap
    // the program between the resolution and the exec. Then the
    // DIRECTORY links the resolution followed on the way (#995 item 5):
    // the kernel reads each from its containing directory, which the
    // resolved paths above no longer name, so every followed link's own
    // ancestors are checked as well. Null when every
    // level of every walk passed. The two P/Invoke failures a
    // host without a plain `stat` export raises are the limitation
    // stated above the walk: they refuse the whole resolution, not one
    // path of it. Any other failure of the read refuses it as well (the
    // catch below): the check never lets an exception reach the
    // callers.
    private static string? OwnershipViolation(string candidate, GitExecutable.LinkChain chain, Wording wording)
    {
        try
        {
            return FirstAncestorViolation(candidate, Chain.NameDirectory, wording)
                ?? PathViolation(chain.RealPath, Chain.RealFile, wording)
                ?? FirstAncestorViolation(chain.RealPath, Chain.RealDirectory, wording)
                ?? HopViolation(chain.Hops, wording)
                ?? HopViolation(chain.Links, wording);
        }
        catch (DllNotFoundException)
        {
            return $"{candidate}: {NoPlainStatExport(wording)}";
        }
        catch (EntryPointNotFoundException)
        {
            return $"{candidate}: {NoPlainStatExport(wording)}";
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            // Any other failure of the ownership read is a refusal too,
            // not a crash of the gate: the check fails closed, and the
            // callers see a member of the resolution, never an
            // exception. The refusal names the candidate and the failure
            // by its type — never by the message of the exception, whose
            // wording is not this check's own. The fatal ones (an
            // out-of-memory, a stack overflow, an access violation, a
            // corrupted state) keep propagating, and that set belongs to
            // the gate's one stat read (UnixStat.IsRefusableInteropFailure).
            return $"{candidate}: the owner of the {wording.Noun} could not be read"
                + $" (the stat call failed with {ex.GetType().Name})";
        }
    }

    // The intermediate hops' own directories: every hop of the chain, and
    // every ancestor directory of the hop — the directories the exec
    // traverses to reach the program. The last hop is the real path itself,
    // whose own chain the walk above already checked; these are the ones a
    // whole-chain resolution never named. The same walk runs over the links
    // the resolution followed (the directory links among them): each path's
    // ancestors are the directories the kernel reads that link from. Null
    // when every path's chain passed.
    private static string? HopViolation(IReadOnlyList<string> paths, Wording wording)
    {
        foreach (string hop in paths)
        {
            string? violation = FirstAncestorViolation(hop, Chain.HopDirectory, wording);
            if (violation is not null)
            {
                return violation;
            }
        }

        return null;
    }

    // The first violated condition among ONE path's ancestor
    // directories: both chains share this one walk — the candidate's
    // own name directories (walk 1) and the real path's directories
    // (walk 2) climb the same component-by-component ladder, up to and
    // including the filesystem root; only the chain, and with it the
    // refusal wording, differs. Null when every ancestor passed.
    private static string? FirstAncestorViolation(string path, Chain chain, Wording wording)
    {
        for (string? directory = Path.GetDirectoryName(path); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            string? violation = PathViolation(directory, chain, wording);
            if (violation is not null)
            {
                return violation;
            }
        }

        return null;
    }

    // glibc older than 2.33 exports no plain `stat` (the symbol was an
    // inline wrapper around __xstat before 2.33), and a libc-less host
    // exports nothing: both refuse the whole resolution - and so does a
    // host whose libc exports the plain `stat` but no other stat variant
    // (the gate's own read falls back to the kernel's newfstatat, #995
    // item 4, and a host without that one has no read at all).
    private static string NoPlainStatExport(Wording wording)
    {
        return $"{wording.Check} needs libc's stat, which this host does not export"
            + " (glibc older than 2.33 exports no plain `stat`, and this host exports no other stat variant)";
    }

    // Which level of which walk a PathViolation message describes: a
    // directory of the candidate's own name (walk 1), the resolved real
    // file (walk 2's file), a directory of the real path (walk 2), or a
    // directory of an intermediate hop of the chain (walk 2's hops) — the
    // messages are worded per chain so a refusal says which one
    // failed.
    private enum Chain
    {
        NameDirectory,
        RealFile,
        RealDirectory,
        HopDirectory,
    }

    // The violated condition on ONE path — the real file itself, a
    // directory of its real path, or a directory of the candidate's own
    // name. The message names the path and the exact violated condition:
    // the actual uid for a wrong owner, the writable side for a stray
    // write bit, and an unreadable stat (a vanished path, or one the
    // process may not read) — a refusal too, fail closed. Never throws:
    // the stat call's failures are its null.
    private static string? PathViolation(string path, Chain chain, Wording wording)
    {
        (uint Uid, uint Mode)? owner = TryStat(path);
        if (owner is null)
        {
            string statSubject = chain switch
            {
                Chain.RealFile => $"the {wording.Noun}",
                Chain.NameDirectory => $"this directory of the {wording.Noun}'s name",
                Chain.HopDirectory => $"this directory of the {wording.Noun}'s link chain",
                _ => $"this directory of the {wording.Noun}",
            };
            return $"{path}: the owner of {statSubject} could not be read (stat failed)";
        }

        if (owner.Value.Uid is not 0)
        {
            string uid = owner.Value.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string conditionSubject = chain switch
            {
                Chain.RealFile => $"the {wording.Noun}",
                Chain.NameDirectory => $"a directory of the {wording.Noun}'s name",
                Chain.HopDirectory => $"a directory of the {wording.Noun}'s link chain",
                _ => $"a directory of the {wording.Noun}",
            };
            return $"{path}: {conditionSubject} is owned by uid {uid}, not root (uid 0)";
        }

        // The mode test blocks exactly the two write bits nobody grants
        // the user: S_IWGRP (0020 octal) and S_IWOTH (0002 octal) — the
        // mask 0b0_010_010 is those two bits, 022 octal. A set-user-id or
        // sticky bit, or any read/execute bit, is none of this check's
        // business.
        if ((owner.Value.Mode & WriteByGroupOrOthers) is 0)
        {
            return null;
        }

        string writableSubject = chain switch
        {
            Chain.RealFile => $"the {wording.Noun}",
            Chain.NameDirectory => $"a directory of the {wording.Noun}'s name",
            Chain.HopDirectory => $"a directory of the {wording.Noun}'s link chain",
            _ => $"a directory of the {wording.Noun}",
        };
        return $"{path}: {writableSubject} is writable by group or others";
    }

    // S_IWGRP | S_IWOTH: 0020 octal | 0002 octal = 0b0_010_010.
    private const uint WriteByGroupOrOthers = 0b0_010_010;

    // The owner uid and the mode bits of one path — through the seam
    // above, when a test set it, and through the gate's one libc stat
    // read (UnixStat) otherwise: the interop, the struct layouts and
    // the architecture handling live there, shared with #884's
    // link-safe results read. Null when the stat call itself failed (a
    // vanished path, an unreadable one): the caller refuses on null.
    private static (uint Uid, uint Mode)? TryStat(string path)
    {
        // The seam answers the read when a test set it, and then the
        // libc stat below does not run at all: the seam replaces the
        // read, not the rules around it.
        Func<string, (uint Uid, uint Mode)?>? read = OwnershipRead;
        if (read is not null)
        {
            return read(path);
        }

        return UnixStat.TryStat(path);
    }

    // The refused resolution: the path is null — exactly one member is
    // non-null — and the message names the candidate path and the
    // violated condition.
    private static SandboxProgramResolution Refused(string message) => new(Path: null, Refused: message);
}
