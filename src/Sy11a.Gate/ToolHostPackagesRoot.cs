using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// #1425, #1369 S3: the host's packages root, NuGet's fallback folder in
// sy11a-arch's tool sandboxes (and, since #1369 S4-1b, sy11a-test's restore
// sandbox). Since S3 the arch restore downloads into a
// per-run folder (ToolPackages.RunFolder) and reads the host's effective
// packages root (HostPackagesRoot: `dotnet nuget locals global-packages
// --list` outside any repository, so NUGET_PACKAGES and the user and
// machine NuGet.Config both count) as NUGET_FALLBACK_PACKAGES; the load
// child reads both. Both plans bind the root read-only by its real path,
// ALSO under $HOME: a root under a folder the sandbox closes (~/.cache,
// #1473 home tmpfs) would otherwise be invisible to it, and one under a
// cold ~/.nuget throwaway gets its mount point inside the throwaway
// (ToolRestoreHome). The read-only bind keeps the lint's verified
// analyzers in that root (#1425: the lint verifies them, its build loads
// them later) out of reach of the repository code the arch sandboxes run
// over --dev-bind / /, and keeps the packages the load imports from being
// rewritten by the restore before it.
//
// What stays open, the residuals: another repository's lint run whose
// sandboxes reach the root writable (its restore binds a packages root
// outside $HOME, or the one configured writable root under it, writable;
// its build runs over --dev-bind / / too), and a second spelling of the
// same files outside this bind (another mount of the file system). The
// root's content is NuGet's and the lint's; this tool only reads it.
//
// A root that does not exist yet is created here, owner-only, before the
// sandbox (EnsureOwnDirectory): bwrap cannot bind a missing source, and
// skipping the bind would leave the root writable to this sandbox once a
// concurrent lint run created and filled it. The root must be a real
// directory reached without links, and one created here the gate's own,
// with no group or other write bit. A root that is not an absolute, clean
// path, cannot be resolved through its links, does not resolve as its own
// spelling (the caller hands its real path, ToolPackages.ForRun, so a
// link swapped in since is the refusal), is a file system root, is or
// contains $HOME, or is or contains a writable root of the plan (the
// repository, the run directory, the run's packages folder: a read-only
// bind would close it) is refused (BuildSandboxException, SY-SANDBOX): a
// root the gate cannot close is one it cannot vouch for. A root outside
// $HOME is held to the lint's checks of such a root as well (#1369 S3-1):
// inside a writable root of the plan it is refused, and its ownership
// chain and contents must pass the #1426 trust check
// (HostPackagesRootTrust), both in the lint's words.
internal static class ToolHostPackagesRoot
{
    private const string Reference = "(decision 0009, #1369, #1425)";

    private const string Remedy = "point NUGET_PACKAGES or globalPackagesFolder at a folder reached without links";

    private const uint WriteByGroupOrOthers = 0b0_010_010;

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // #1519: how the refusals name the root, after the tool's sandboxes
    // that read it (ToolPackages.Sandboxes; the arch's "the restore and
    // load sandboxes" give its words as before).
    private static string Tag(string sandboxes) => $", which {sandboxes} read as NuGet's fallback folder,";

    private static ReadOnlyRootWording WordingOf(string tag) => new("the host packages root", tag, Kept: "the host's packages", Reference);

    // The root's real path, before any plan (ToolPackages.ForRun): `resolved`
    // is HostPackagesRoot's answer, null when it gave none; `sandboxes`
    // names the tool's sandboxes in the refusals (#1519).
    internal static string RealRoot(string? resolved, string sandboxes = ToolPackages.ArchSandboxes)
    {
        string tag = Tag(sandboxes);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new BuildSandboxException($"the host packages root{tag} cannot be resolved: `dotnet nuget locals global-packages --list`, run outside the repository, named no folder (no dotnet host, a run that failed or timed out, or no global-packages line); {sandboxes} cannot keep the host's packages read-only {Reference}");
        }

        RequireCleanAbsolute(resolved, sandboxes, tag);
        return ReadOnlyRootChecks.ResolveReal(resolved, WordingOf(tag), sandboxes).Real;
    }

    // The real path to bind read-only: `configured` is the root's real
    // path (ToolPackages.HostRoot), `home` the plan's real $HOME, `writable`
    // its writable roots, `sandboxes` the tool's sandboxes as the refusals
    // name them (ToolPackages.Sandboxes, #1519).
    internal static string[] ReadOnlyPaths(string configured, string home, IReadOnlyList<string> writable, string sandboxSubject, string sandboxes = ToolPackages.ArchSandboxes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configured);
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ArgumentNullException.ThrowIfNull(writable);
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxSubject);
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxes);
        string tag = Tag(sandboxes);
        RequireCleanAbsolute(configured, sandboxSubject, tag);
        PathSpelling.RequireResolvesAsOwnSpelling(configured, $"the host packages root{tag}", $"{sandboxSubject} binds it read-only and NuGet reads it by that path", Remedy);
        (_, string real) = ReadOnlyRootChecks.ResolveReal(configured, WordingOf(tag), sandboxSubject);
        RequireNotCoveringHome(real, home, sandboxSubject, tag);
        bool insideWritable = ReadOnlyRootChecks.InsideWritable(
            real,
            writable,
            root => $"the host packages root {real}{tag} is or contains {root}, a root {sandboxSubject} binds writable; a read-only bind would close it, and without one the sandbox could rewrite the host's packages; point NUGET_PACKAGES or globalPackagesFolder at a folder of its own {Reference}");
        bool outsideHome = !SandboxHomeTmpfs.HomeSpellings(home).Any(spelling => SandboxHomeGuards.EqualsOrUnder(real, spelling));
        if (outsideHome && insideWritable)
        {
            throw InsideWritableRefusal(real, writable);
        }

        EnsureOwnDirectory(real, sandboxSubject, outsideHome, tag);
        return [real];
    }

    // #1369 S3-1, #1389: a root outside $HOME inside a writable root of the
    // plan (the repository, the run directory) is the lint's refusal
    // (RestoreHomeBinds.RequireNotThroughAWritableRootOfThePlan), in its
    // words (HostPackagesRootTrust.ThroughAWritableRoot): repository code
    // could seed what the load imports from it. Under $HOME the lint takes
    // such a root (no writable bind of its own covers it), and so does this.
    private static BuildSandboxException InsideWritableRefusal(string real, IReadOnlyList<string> writable)
    {
        // The root InsideWritable found the real path under, read as it
        // reads it: its real path, else its normalized spelling.
        string? inside = writable.FirstOrDefault(root =>
        {
            string normalized = PathHelper.NormalizeAbsolute(root);
            return SandboxHomeGuards.EqualsOrUnder(real, PathHelper.ResolveFinal(normalized) is { Length: > 0 } resolved ? resolved : normalized);
        });
        return HostPackagesRootTrust.ThroughAWritableRoot(real, $"resolves to {real}", "a writable root of the plan", inside ?? string.Join(", ", writable));
    }

    // A relative value would resolve against the gate's working directory,
    // and a spelling with `.`/`..` segments or a `\` is not one the lint
    // takes as a root (PathHelper.HasUntrustedSpelling).
    private static void RequireCleanAbsolute(string root, string sandboxSubject, string tag)
    {
        if (Path.IsPathFullyQualified(root) && !PathHelper.HasUntrustedSpelling(root))
        {
            return;
        }

        throw new BuildSandboxException($"the host packages root {root}{tag} is not an absolute, clean path; {sandboxSubject} cannot tell which folder to keep read-only; {Remedy} {Reference}");
    }

    // A root that is $HOME or contains it would bind over the read-only
    // $HOME and its throwaways (the read-only binds mount last), closing
    // what the restore must write there. Compared with $HOME by its
    // spelling and by its real path (SandboxHomeTmpfs.HomeSpellings).
    private static void RequireNotCoveringHome(string real, string home, string sandboxSubject, string tag)
    {
        if (!SandboxHomeTmpfs.HomeSpellings(home).Any(spelling => SandboxHomeGuards.EqualsOrUnder(spelling, real)))
        {
            return;
        }

        throw new BuildSandboxException($"the host packages root {real}{tag} is $HOME ({home}) or contains it; {sandboxSubject} cannot bind it read-only without closing $HOME's throwaways {Reference}");
    }

    // The root the plan binds, as a directory of the gate's own account: a
    // missing one is created owner-only (its missing parents too, as
    // NuGet's first restore would create them), so the lint run that would
    // otherwise create it while this sandbox runs finds it already closed
    // here; then, created or found, it must resolve as its own spelling
    // (nothing swapped a link in while it was made) and be a real
    // directory, and one this call created must be owned by this account
    // with no group or other write bit (no other account made it first).
    // Anything else is a refusal.
    //
    // #1369 S3-1, #1426: a root outside $HOME, created or found, is then
    // held to the lint's trust check of such a root (HostPackagesRootTrust:
    // the ownership rule over the root and its whole chain, and over an
    // existing root's contents), in the lint's words; a root that fails is
    // this plan's BuildSandboxException (SY-SANDBOX, exit 2), where the
    // lint's is SY-TRUST. Otherwise another account could make, replace or
    // seed a group- or other-writable root (NUGET_PACKAGES=/srv/nuget) with
    // a package the load executes. A root under $HOME keeps today's
    // checks: the lint runs this one only outside $HOME, too.
    private static void EnsureOwnDirectory(string real, string sandboxSubject, bool outsideHome, string tag)
    {
        bool created = CreateWhenMissing(real, sandboxSubject, tag);
        PathSpelling.RequireResolvesAsOwnSpelling(real, $"the host packages root{tag}", $"{sandboxSubject} binds it read-only by that path", Remedy);
        if (OwnershipRefusal(real, created) is { } refusal)
        {
            throw new BuildSandboxException($"the host packages root {real}{tag} {refusal}; {sandboxSubject} binds it read-only only when it is a directory of the gate's own account {Reference}");
        }

        if (!outsideHome || HostPackagesRootTrust.Refusal(real, walkContents: !created) is not { } trust)
        {
            return;
        }

        throw trust.Failure is null
            ? new BuildSandboxException(trust.Message)
            : new BuildSandboxException(trust.Message, trust.Failure);
    }

    // Creates a missing root owner-only and says whether it did. Off Linux
    // there is no tool sandbox to bind it in (decision 0009): a caller
    // that reaches this anyway gets the refusal naming the root.
    private static bool CreateWhenMissing(string real, string sandboxSubject, string tag)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new BuildSandboxException($"the host packages root {real}{tag} belongs to the Linux tool sandbox, which this platform does not support {Reference}");
        }

        try
        {
            if (Directory.Exists(real) || File.Exists(real) || new FileInfo(real).LinkTarget is not null)
            {
                return false;
            }

            _ = Directory.CreateDirectory(real, OwnerOnly);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException($"the host packages root {real}{tag} is missing and cannot be created: {ex.Message}; {sandboxSubject} cannot keep the host's packages read-only {Reference}", ex);
        }
    }

    private static string? OwnershipRefusal(string path, bool created)
    {
        if (UnixStat.TryLStatOwnerAndMode(path) is not { } facts)
        {
            return "cannot be read (lstat failed)";
        }

        if (!UnixStat.IsDirectory(facts.Mode))
        {
            return "is not a real directory";
        }

        if (!created)
        {
            return null;
        }

        if (facts.Uid != RootUserAdvisory.EffectiveUserId())
        {
            return "is not owned by the account the gate runs as";
        }

        return (facts.Mode & WriteByGroupOrOthers) is 0 ? null : "is writable by its group or by others";
    }
}
