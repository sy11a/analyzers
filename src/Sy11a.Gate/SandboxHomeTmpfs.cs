namespace Sy11a.Gate;

// #1473: the folders under $HOME every sandbox with a home closes with a
// tmpfs of its own, beside /tmp and /run (BuildSandboxArguments). The
// read-only $HOME bind stops writes, not connect(): a Unix socket or a FIFO
// under the read-only $HOME stays reachable through it. Every .NET process
// keeps its diagnostics IPC socket and its debugger FIFOs in its TMPDIR
// (dotnet-diagnostic-<pid>-*-socket, clr-debug-pipe-<pid>-*), and the
// fleet's runs keep TMPDIR under ~/.cache (local-ci, the nightly), where
// the host's own `dotnet build`, the MSBuild nodes and VBCSCompiler listen:
// a profiler attach from sandboxed code into the host compiler would reach
// every later build. ~/.ssh holds the ssh agent's and the control-master
// sockets, ~/.gnupg gpg-agent's. So:
//   - ~/.cache, ~/.ssh and ~/.gnupg get a tmpfs each when they exist, by
//     their real path, AFTER the read-only $HOME bind (a tmpfs before it is
//     covered by it, the #1473 probe) and before every writable bind, so a
//     run directory or a bind back under them gets a fresh mount point
//     inside the sandbox's own tmpfs; each is remounted read-only after the
//     last bind (non-recursive: the binds under it keep their modes). A
//     folder whose real path lies outside $HOME (a link out) or cannot be
//     resolved is the fail-closed BuildSandboxException: a tmpfs there
//     would hide a folder the gate does not own, and a folder it cannot
//     resolve it cannot close.
//   - the run's TMPDIR, when it lies under $HOME and under none of those
//     folders (ClosedTempDirectory), is the run's closed root
//     (Sy11a.Lint.Check.RunTreeClosure): closed by a tmpfs like the /tmp
//     case, so its sockets, FIFOs and every sibling run tree are hidden.
// ClosedMounts is the one list the plan's readers judge "hidden by a tmpfs"
// by (the walked-up build files, the NuGet bind validator, the profile
// workspace, the skipped-import logger, the run-tree closure): a file under
// ~/.cache is bound back when plausible and refused when not, exactly as
// one under /tmp.
// Public since #1485: sy11a-test's small-tier sandbox (no InternalsVisibleTo
// grant of the gate, as ProcessStartRetry) closes the same folders and the
// same TMPDIR through Resolved and ClosedTempDirectory.
public static class SandboxHomeTmpfs
{
    // The folders, relative to $HOME, in the order they are mounted.
    internal static IReadOnlyList<string> Folders { get; } = [".cache", ".ssh", ".gnupg"];

    // /tmp and /run (BuildSandboxArguments.TmpfsMounts, unchanged and
    // first), then each home folder by its spelling under `home` and under
    // the real $HOME and by its own real path, then the closed TMPDIR under
    // $HOME (ClosedTempDirectory) - deduplicated ordinally, first wins. A
    // null, empty or relative `home` adds nothing to the two mounts. A
    // folder that does not exist hides nothing and costs nothing in the
    // list; an unresolvable one keeps its spellings only (the argument
    // builder refuses it before any sandbox starts).
    internal static IReadOnlyList<string> ClosedMounts(string? home)
    {
        List<string> mounts = [.. BuildSandboxArguments.TmpfsMounts];
        if (string.IsNullOrEmpty(home) || !Path.IsPathFullyQualified(home))
        {
            return mounts;
        }

        string spelledHome = Trimmed(home);
        foreach (string candidateHome in HomeSpellings(spelledHome))
        {
            foreach (string folder in Folders)
            {
                string spelled = Path.Combine(candidateHome, folder);
                AddUnique(mounts, spelled);
                if (PathHelper.ResolveFinal(spelled) is { Length: > 0 } real)
                {
                    AddUnique(mounts, Trimmed(real));
                }
            }
        }

        if (ClosedTempDirectory(spelledHome) is { } temp)
        {
            AddUnique(mounts, temp);
        }

        return mounts;
    }

    // #1473 review (PR #1484 minor 2): $HOME by its spelling and by its real
    // path, each normalised without a trailing separator, the spelling
    // first, distinct. A home reached through a linked parent (/home ->
    // /var/home) is spelled one way in RestoreHome.Home and the other way in
    // the closed roots and the home folders, which come resolved; every
    // "at or under $HOME" test of the sandbox (the read-only remounts, the
    // covering-root refusal, the run-tree closure's pins) asks both. A home
    // that cannot be resolved keeps its spelling alone; a null, empty or
    // relative one is no home at all.
    internal static IReadOnlyList<string> HomeSpellings(string? home)
    {
        if (string.IsNullOrEmpty(home) || !Path.IsPathFullyQualified(home))
        {
            return [];
        }

        List<string> spellings = [Trimmed(PathHelper.NormalizeAbsolute(home))];
        if (PathHelper.ResolveFinal(home) is { Length: > 0 } real)
        {
            AddUnique(spellings, Trimmed(real));
        }

        return spellings;
    }

    // Whether `path` (normalised) is at or under $HOME by either of its
    // HomeSpellings, ordinal. Public since #1485 review minor 1: sy11a-test's
    // small tier guards the TMPDIR spellings under $HOME as the gate does.
    public static bool AtOrUnderHome(string path, string? home)
    {
        ArgumentNullException.ThrowIfNull(path);
        string normalized = Trimmed(PathHelper.NormalizeAbsolute(path));
        return HomeSpellings(home).Any(spelling => PathHelper.EqualsOrUnder(normalized, spelling, StringComparison.Ordinal));
    }

    // #1473: the refusal of a TMPDIR that resolves to the real $HOME (the
    // tmpfs over the TMPDIR would hide $HOME). Moved here from
    // RunTempDirectory for #1485 review minor 3: sy11a-test's small tier
    // refuses the same TMPDIR with the same words.
    public const string TempDirectoryIsHomeRefusal =
        "TMPDIR equals $HOME; the sandbox closes the gate's TMPDIR with a tmpfs and would hide $HOME; set TMPDIR to a folder under $HOME or /tmp (decision 0009, #1473)";

    // #1473: whether the resolved TMPDIR equals the real path of `home`;
    // false for a null, empty, relative or unresolvable home. Shared by
    // RunTempDirectory and sy11a-test's small tier (#1485 review minor 3).
    public static bool TempDirectoryIsHome(string resolvedTempDirectory, string? home)
    {
        ArgumentNullException.ThrowIfNull(resolvedTempDirectory);
        return !string.IsNullOrEmpty(home)
            && Path.IsPathFullyQualified(home)
            && PathHelper.ResolveFinal(home) is { Length: > 0 } realHome
            && string.Equals(Trimmed(resolvedTempDirectory), Trimmed(realHome), StringComparison.Ordinal);
    }

    // The resolved TMPDIR of this process when it lies strictly under the
    // real $HOME and at or under none of the home folders' real paths (a
    // TMPDIR under ~/.cache is hidden by that folder's tmpfs already);
    // null otherwise - under /tmp, unresolvable, equal to $HOME (refused by
    // RunTempDirectory, #1473) or outside $HOME (refused there, #1422).
    public static string? ClosedTempDirectory(string? home)
    {
        if (string.IsNullOrEmpty(home)
            || !Path.IsPathFullyQualified(home)
            || PathHelper.ResolveFinal(home) is not { Length: > 0 } resolvedHome
            || PathHelper.ResolveFinal(Path.GetTempPath()) is not { Length: > 0 } resolvedTemp)
        {
            return null;
        }

        string realHome = Trimmed(resolvedHome);
        string temp = Trimmed(resolvedTemp);
        if (string.Equals(temp, realHome, StringComparison.Ordinal)
            || !PathHelper.EqualsOrUnder(temp, realHome, StringComparison.Ordinal))
        {
            return null;
        }

        return Folders.Any(folder => PathHelper.EqualsOrUnder(temp, RealOrSpelled(Path.Combine(realHome, folder)), StringComparison.Ordinal))
            ? null
            : temp;
    }

    // The argument builder's list: the real path of each home folder that
    // exists as a directory under `home` (RestoreHome.Home, the real
    // $HOME), in Folders' order; the refusals in the class comment. A
    // folder that is missing, or a file, gets no tmpfs.
    public static IReadOnlyList<string> Resolved(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        string realHome = Trimmed(PathHelper.ResolveFinal(home) ?? home);
        List<string> result = [];
        foreach (string folder in Folders)
        {
            string spelled = Path.Combine(realHome, folder);
            string real = Trimmed(PathHelper.ResolveFinal(spelled)
                ?? throw new BuildSandboxException(
                    $"$HOME/{folder} ({spelled}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the sandbox closes it with a tmpfs and cannot close a folder it cannot resolve (decision 0009, #1473)"));
            if (string.Equals(real, realHome, StringComparison.Ordinal)
                || !PathHelper.EqualsOrUnder(real, realHome, StringComparison.Ordinal))
            {
                throw new BuildSandboxException(
                    $"$HOME/{folder} ({spelled}) resolves to {real}, which is not a folder under $HOME ({realHome}); the sandbox closes it with a tmpfs and does not mount one over a folder outside $HOME; make {spelled} a real folder under $HOME (decision 0009, #1473)");
            }

            if (Directory.Exists(real))
            {
                result.Add(real);
            }
        }

        return result;
    }

    private static string RealOrSpelled(string path) => Trimmed(PathHelper.ResolveFinal(path) ?? path);

    private static string Trimmed(string path)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed.Length is 0 ? "/" : trimmed;
    }

    private static void AddUnique(List<string> list, string path)
    {
        if (list.Contains(path, StringComparer.Ordinal))
        {
            return;
        }

        list.Add(path);
    }
}
