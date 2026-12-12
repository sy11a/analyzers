using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml.Linq;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Lint.Report;

// The NuGet config the gate owns (#1064). NuGet reads every nuget.config in the
// parent directories of its working directory, so a stray file (any user, any
// process) reached the trust checks: a broken one made the gate report
// "signature invalid" on a good package, and a crafted one (trustedSigners,
// signatureValidationMode, package sources) could change the verdict.
//
// The verification answers to a config the gate wrote itself and to the user's
// own config above the working root:
//   - Write puts the gate's own config in the working root. It is minimal and
//     carries no trust decision of its own: no package source (the verify reads
//     a local file), no trusted signer (the gate reads the author identity out of
//     the package's own signature) and the signature validation mode that makes
//     the verify report the signature instead of a signer's name;
//   - AncestorConfig names the config file above a working root that would still
//     reach a command running in it. A config file of the user (or of root) in a
//     directory no other account can write is the user's own config: NuGet reads
//     it as it always did - a restore of a repository under the user's home
//     reads it too - so the gate lets it answer. A config file of another account
//     refuses the run, and a config file of the user that NuGet cannot read is a
//     gate error that names the file.
//
// The `dotnet nuget locals` probe takes no config file of its own, so NuGet walks
// the ancestors of ITS working directory itself. The probe therefore runs in the
// gate's own private root (CreatePrivateRoot): a fresh directory under the user's
// cache root, writable by the gate's user alone, whose whole chain up to the
// file-system root is owned by the gate's user or by root and is writable by no
// other account - so no config file standing there can answer the probe for
// another account. Above the run's own tree (the tree the run's private root
// stands in when the home cannot give one) a directory that another account can
// write to is safe only in the shape of the temp directory of a host: the sticky
// bit, and the gate's user or root as its owner. The ownership is read through
// the libc stat (the gate's one stat read,
// Sy11a.Gate.FileTree.UnixStat), and a host where that read cannot run at all -
// not Linux, an architecture whose struct layout is unknown, a libc that exports
// no plain stat - or a read that fails in any other way refuses the run instead
// of skipping the ownership check. The temp directory is not such a place: it is
// world-writable, so a config file planted there (any user, any process) would
// answer every run on the host. The probe therefore takes no run-tree fallback
// at all; only a command that names its own config (--configfile) may stand
// there.
//
// The private roots are swept as well: a run that was killed leaves its root
// behind (the root of a verify holds the nupkg copies of the package), and a
// root older than a day is removed. The sweep never follows a link.
internal static class GateNuGetConfig
{
    // The file name of the config the gate writes.
    public const string FileName = "nuget.config";

    // The names NuGet accepts for a config file. On a case-sensitive file system
    // every casing is a file of its own, so every one is probed (the same list
    // AncestorBuildFiles.Names carries).
    private static readonly string[] _configNames =
    [
        "nuget.config",
        "NuGet.config",
        "NuGet.Config",
    ];

    // The name of the gate's own root under the user's cache root.
    private const string PrivateRootName = "sy11a-lint";

    // How long a private root of a killed run stays on disk before the sweep
    // removes it (the same age as the affected run's directories).
    private static readonly TimeSpan _staleAfter = TimeSpan.FromHours(24);

    // Writes the gate's own config into `directory` and returns its path; null
    // when the file cannot be written. A verification that cannot answer to a
    // config the gate did not write has no answer at all, so the caller turns
    // the null into the gate's failure.
    public static string? Write(string directory)
    {
        string path = Path.Combine(directory, FileName);
        XElement configuration = new("configuration",
            new XElement("config",
                new XElement("add",
                    new XAttribute("key", "signatureValidationMode"),
                    new XAttribute("value", "accept"))));

        try
        {
            // File.Create (not File.OpenWrite) so a pre-existing file is
            // truncated: a stale config from an earlier run would otherwise still
            // be read.
            using FileStream stream = File.Create(path);
            new XDocument(configuration).Save(stream);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }

        return path;
    }

    // The verdict of the walk for the config files above a working root.
    internal enum AncestorConfigVerdict
    {
        // No config file stands above the root.
        None,

        // The user's own config (or root's): NuGet reads it as it always did.
        Allowed,

        // A config file of another account, or one in a directory another
        // account can write to: the run refuses it.
        Refused,

        // The user's own config, but NuGet cannot read it either: the run
        // refuses it and names the file.
        Unreadable,

        // The real path of the root is unknown: the walk cannot see the files
        // NuGet would read, so the run refuses it.
        Unresolved,
    }

    // The answer of the walk: the verdict and the file it is about (null when
    // the walk found none). The message of a refusal is the one the caller
    // turns into the gate's failure.
    internal readonly record struct AncestorConfigAnswer(AncestorConfigVerdict Verdict, string? Path, string? Message);

    // The config files above `directory` and the verdict about them. The working
    // root's own file is not part of the answer: the gate wrote that one. The
    // walk starts at the RESOLVED path: NuGet walks from the real path of the
    // child's working directory (the kernel's getcwd), so a symlinked root
    // would hide a config file in the real ancestors.
    //
    // Every config file of the chain is judged, not only the first one: NuGet
    // reads them all, so a config of another account higher up would answer
    // the command as well. The user's own configs are the answer "allowed" and
    // the walk goes on; the first config of another account (or one the user
    // cannot read) refuses the run.
    //
    // A root that cannot be resolved is a refusal, not "no config file": the
    // walk cannot see the files NuGet would read, so the gate does not know
    // what would answer the command and refuses the run.
    public static AncestorConfigAnswer AncestorConfig(string directory)
    {
        if (Resolve(directory) is not { Length: > 0 } root)
        {
            return new AncestorConfigAnswer(
                Verdict: AncestorConfigVerdict.Unresolved,
                Path: null,
                Message: $"the gate's own working root {directory} cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know what a command in it would read");
        }

        AncestorConfigAnswer answer = new(Verdict: AncestorConfigVerdict.None, Path: null, Message: null);
        DirectoryInfo? current = new DirectoryInfo(root).Parent;
        while (current is not null)
        {
            foreach (string name in _configNames)
            {
                string path = Path.Combine(current.FullName, name);
                if (!File.Exists(path))
                {
                    continue;
                }

                AncestorConfigAnswer found = ConfigVerdict(path, current.FullName);
                if (found.Verdict is not AncestorConfigVerdict.Allowed)
                {
                    return found;
                }

                // The user's own config: NuGet reads it as it always did.
                answer = found;
            }

            current = current.Parent;
        }

        return answer;
    }

    // The verdict about one config file the walk found. The user's own file (or
    // root's) in a directory no other account can write is the user's own
    // config and is allowed: NuGet reads it as it always did. A file of another
    // account, or one in a directory another account can write to, refuses the
    // run - it is not the user's file and it would answer the command. The
    // user's own file that NuGet cannot read refuses the run too: the probe
    // would fail with a message that names nothing.
    //
    // A host where the ownership cannot be read at all refuses the run as
    // well: the gate does not know whose file it is, and a check that did
    // not run is not a pass.
    private static AncestorConfigAnswer ConfigVerdict(string path, string directory)
    {
        if (DirectoryPrivacyRefusal(directory, path) is { } privacyRefusal)
        {
            return new AncestorConfigAnswer(AncestorConfigVerdict.Refused, path, privacyRefusal);
        }

        if (FileIsOwn(path) is { } ownerRefusal)
        {
            return new AncestorConfigAnswer(AncestorConfigVerdict.Refused, path, ownerRefusal);
        }

        if (ReadConfigProblem(path) is { } problem)
        {
            return new AncestorConfigAnswer(Verdict: AncestorConfigVerdict.Unreadable, Path: path, Message: problem);
        }

        return new AncestorConfigAnswer(Verdict: AncestorConfigVerdict.Allowed, Path: path, Message: null);
    }

    // What is wrong with the user's own config file, or null when NuGet can
    // read it: the file must be a well-formed XML document whose root element
    // is the `configuration` element NuGet expects. The refusal names the
    // file, so the operator knows which one to fix.
    private static string? ReadConfigProblem(string path)
    {
        try
        {
            XDocument document = XDocument.Load(path);
            if (document.Root is { } root
                && string.Equals(root.Name.LocalName, "configuration", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return $"the nuget.config at {path} is the user's own config but is not a NuGet config (its root element is not 'configuration'); fix it or remove it (NuGet reads it too)";
        }
        catch (System.Xml.XmlException)
        {
            return $"the nuget.config at {path} is the user's own config but is not well-formed XML; fix it or remove it (NuGet reads it too)";
        }
        catch (IOException)
        {
            return $"the nuget.config at {path} is the user's own config but cannot be read; fix it or remove it (NuGet reads it too)";
        }
        catch (UnauthorizedAccessException)
        {
            return $"the nuget.config at {path} is the user's own config but cannot be read; fix it or remove it (NuGet reads it too)";
        }
    }

    // The refusal of the directory's privacy, or null when no other
    // account can write into it: the mode says so, and the group-write
    // bit is accepted only for the user's own private group (the
    // umask-002 convention). The owner of the file is the second line of
    // defence - a directory no other account can write holds only the
    // files of the gate's user and of root.
    //
    // A host where the read cannot run at all is a refusal of its own: the
    // gate does not know who owns the directory, and a check that did not
    // run is not a pass.
    private static string? DirectoryPrivacyRefusal(string directory, string configPath)
    {
        DirectoryFacts facts = ReadFacts(directory);
        if (facts.Limitation is { } limitation)
        {
            return limitation;
        }

        if (facts.Mode is not { } mode)
        {
            return $"the nuget.config at {configPath} stands in {directory}, whose mode cannot be read; the gate does not know who can write into it, so it is not the user's own config";
        }

        if (mode.HasFlag(UnixFileMode.OtherWrite))
        {
            return $"the nuget.config at {configPath} stands in {directory}, which another account can write to; it is not the user's own config and it would answer the command";
        }

        if (!mode.HasFlag(UnixFileMode.GroupWrite))
        {
            return null;
        }

        return facts.Gid is { } gid && IsPrivateGroup(gid)
            ? null
            : $"the nuget.config at {configPath} stands in {directory}, which another account can write to; it is not the user's own config and it would answer the command";
    }

    // The refusal of the file's owner, or null when the file is the gate's
    // user's own (or root's). A host where the read cannot run at all is a
    // refusal of its own: the gate does not know whose file it is, and a
    // check that did not run is not a pass. So is a file the read cannot
    // answer (a vanished path, an unreadable one): an unknown owner is not
    // an own file.
    private static string? FileIsOwn(string path)
    {
        DirectoryFacts facts = ReadFacts(path);
        if (facts.Limitation is { } limitation)
        {
            return limitation;
        }

        if (facts.Uid is not { } uid)
        {
            return $"the nuget.config at {path} could not be read for its owner; the gate does not know whose config it is, so it refuses to read it";
        }

        if (uid == UnixIdentity.EffectiveUserId() || uid is 0)
        {
            return null;
        }

        return $"the nuget.config at {path} belongs to another account; it would answer the command, and the gate refuses to read a config that is not the user's own";
    }

    // The gate's own private root for a NuGet command: a fresh directory under
    // the user's cache root ($XDG_CACHE_HOME/sy11a-lint, else
    // ~/.cache/sy11a-lint), writable by the gate's user alone. The answer is
    // the resolved root, or the refusal that names the directory at fault and
    // the fix.
    //
    // The returned path is the RESOLVED path: NuGet walks from the real path of
    // the child's working directory, so a symlinked root would hide a config file
    // in the real ancestors.
    //
    // A home that is missing or read-only leaves the cache root unusable; the
    // user's own private runtime directory ($XDG_RUNTIME_DIR, 0700 by the XDG
    // specification) is the fallback then, and a host without one has no place
    // the gate owns - the refusal says so.
    //
    // A cold home - one whose own chain holds a directory another account can
    // write to - falls back to the run's own private tree, and the gate never
    // falls back to a shared directory. Only a command that names its own
    // config (--configfile) may take that fallback: the run's tree stands in
    // the world-writable temp directory, and a command that walks the
    // ancestors of its working directory (the `dotnet nuget locals` probe) is
    // answered by whatever config file stands there.
    //
    // That precondition is in the API and not only in this prose: the third
    // parameter is named runTempRootOfACommandThatNamesItsOwnConfig, so a
    // caller that hands the run tree over says IN THE CALL that its command
    // names its own config, and a caller whose command does not (the probe)
    // passes nothing. The name is the assertion.
    public static (string? Root, string? Refusal) CreatePrivateRoot(string purpose, string repositoryRoot, string? runTempRootOfACommandThatNamesItsOwnConfig = null)
    {
        string? failure = null;
        foreach (PrivateBaseRoot candidate in PrivateBaseRoots())
        {
            string baseRoot = candidate.Root;
            string root = Path.Combine(baseRoot, purpose + "-" + Guid.NewGuid().ToString("N"));

            if (!TryCreateBase(baseRoot, root, out string? createRefusal))
            {
                // The base could not be created: the next candidate (the
                // user's private runtime directory) takes its place, and the
                // run's own tree is the last of them.
                failure ??= createRefusal;
                continue;
            }

            if (!ResolvePrivateRoot(root, out string? resolved, out string? resolveRefusal))
            {
                TryDeleteDirectory(root);
                failure ??= resolveRefusal;
                continue;
            }

            if (IsInsideRepository(resolved, repositoryRoot, out string? repositoryRefusal))
            {
                // The root stands inside the repository under check: the probe
                // and the verify would run in untrusted content (a repository
                // global.json selects the SDK of the probe, a repository
                // nuget.config would answer it).
                TryDeleteDirectory(root);
                return (null, repositoryRefusal);
            }

            if (ChainRefusal(resolved) is { } chainRefusal)
            {
                // The chain of the home's own root is not private (the cold
                // home under the world-writable temp directory): the next
                // candidate takes its place, and the run's own private tree is
                // the last of them.
                TryDeleteDirectory(root);
                failure ??= chainRefusal;
                continue;
            }

            PruneStale(baseRoot, DateTimeOffset.UtcNow);
            return (resolved, null);
        }

        if (runTempRootOfACommandThatNamesItsOwnConfig is not null)
        {
            (string? root, string? refusal) = CreateRunPrivateRoot(purpose, repositoryRoot, runTempRootOfACommandThatNamesItsOwnConfig);
            if (root is not null)
            {
                return (root, null);
            }

            failure ??= refusal;
        }

        return (null, failure ?? "no private directory could be created: the home directory is missing or read-only and the host has no private runtime directory; point XDG_CACHE_HOME at a private directory the gate's user owns");
    }

    // Whether the base root of the private root and the private root itself
    // can be created: the base root is the directory the private roots stand
    // under (the cache root's own directory, the runtime directory's), and the
    // private root is the fresh directory of this run in it. False when
    // either cannot be created - a home that is missing or read-only - and the
    // refusal names the base root and the fix.
    private static bool TryCreateBase(string baseRoot, string root, out string? why)
    {
        if (!TryCreatePrivateDirectory(baseRoot) || !TryCreatePrivateDirectory(root))
        {
            why = $"{baseRoot} could not be created (the home directory is missing or read-only); point XDG_CACHE_HOME at a private directory the gate's user owns";
            return false;
        }

        why = null;
        return true;
    }

    // The real path of the private root, or null when it cannot be resolved
    // (a link cycle, a chain of more than 40 links, or access denied on a
    // link): NuGet walks from the real path of the child's working directory,
    // so a root that cannot be resolved is a root the gate does not know where
    // it stands. The refusal names the root and the fix.
    private static bool ResolvePrivateRoot(string root, [NotNullWhen(true)] out string? resolved, out string? why)
    {
        if (Resolve(root) is not { Length: > 0 } answer)
        {
            resolved = null;
            why = $"{root} cannot be resolved ({PathHelper.UnresolvableReason}); point XDG_CACHE_HOME at a private directory the gate's user owns";
            return false;
        }

        resolved = answer;
        why = null;
        return true;
    }

    // Whether the private root stands inside the repository under check: the
    // probe and the verify would run in untrusted content (a repository
    // global.json selects the SDK of the probe, a repository nuget.config
    // would answer it). The refusal names the root and the repository.
    private static bool IsInsideRepository(string resolved, string repositoryRoot, out string? why)
    {
        if (!TrustRoots.IsUnderRepository(resolved, repositoryRoot))
        {
            why = null;
            return false;
        }

        why = $"the private root {resolved} is inside the repository at {repositoryRoot}; point XDG_CACHE_HOME at a directory outside the repository";
        return true;
    }

    // The gate's private root under the run's own private tree (the run's temp
    // root): the fallback for a home that cannot give one. The run's tree is
    // the gate's own - the run creates it and deletes it with itself - but the
    // chain of the private root does not stop there: a directory above it (the
    // temp directory's) can rename the run's tree under the check, so the walk
    // goes on up to the file-system root, and a directory above the tree that
    // another account can write to is safe only in the shape of the temp
    // directory of a host (the sticky bit, and the gate's user or root as its
    // owner).
    //
    // Only a command that names its own config (--configfile) may stand here: a
    // command that walks the ancestors of its working directory is answered by
    // whatever config file stands above it, and the run's tree stands in the
    // world-writable temp directory.
    private static (string? Root, string? Refusal) CreateRunPrivateRoot(string purpose, string repositoryRoot, string runTempRoot)
    {
        string root = Path.Combine(runTempRoot, purpose + "-" + Guid.NewGuid().ToString("N"));
        if (!TryCreatePrivateDirectory(root))
        {
            return (null, $"the run's own private tree {runTempRoot} cannot hold the private root {root}");
        }

        if (Resolve(root) is not { Length: > 0 } resolved)
        {
            TryDeleteDirectory(root);
            return (null, $"the private root {root} cannot be resolved ({PathHelper.UnresolvableReason})");
        }

        if (TrustRoots.IsUnderRepository(resolved, repositoryRoot))
        {
            TryDeleteDirectory(root);
            return (null, $"the private root {resolved} is inside the repository at {repositoryRoot}");
        }

        if (Resolve(runTempRoot) is not { Length: > 0 } resolvedRunRoot)
        {
            TryDeleteDirectory(root);
            return (null, $"the run's own private tree {runTempRoot} cannot be resolved ({PathHelper.UnresolvableReason})");
        }

        if (ChainRefusal(resolved, resolvedRunRoot) is { } refusal)
        {
            TryDeleteDirectory(root);
            return (null, refusal);
        }

        return (resolved, null);
    }

    // The base roots of the private root, in the order they are tried: the
    // user's cache root ($XDG_CACHE_HOME, else ~/.cache) and the user's own
    // private runtime directory ($XDG_RUNTIME_DIR, 0700 by the XDG
    // specification) - the fallback for a home that is missing or read-only.
    // A candidate that is not rooted is skipped: there is no place there.
    //
    // The runtime candidate is the optional one: it is only the fallback, and
    // the gate does without it when the host has none (a container or an ssh
    // session whose $XDG_RUNTIME_DIR points at a missing /run/user/<uid>).
    private static IReadOnlyList<PrivateBaseRoot> PrivateBaseRoots()
    {
        List<PrivateBaseRoot> roots = [];

        // #1094 (the #972 review's minor 1): the cache root's computation
        // fails closed under a home that is not an absolute path
        // (ToolDownload.CacheRoot throws its typed refusal). This method's
        // own contract is that a candidate that is not rooted is SKIPPED -
        // there is no place there - so the refusal is answered here as the
        // cache candidate's absence: the candidate it would have contributed
        // is simply not there, and the runtime candidate (or the run's own
        // tree) takes its place. The cache root keeps failing closed for
        // the callers that need a path under it (the arch tool, the test
        // tool, the mirror): only this candidate list skips it.
        string cacheRoot;
        try
        {
            cacheRoot = ToolDownload.CacheRoot();
        }
        catch (ToolCacheRootException)
        {
            cacheRoot = string.Empty;
        }

        if (cacheRoot.Length > 0 && Path.IsPathFullyQualified(cacheRoot))
        {
            roots.Add(new PrivateBaseRoot(Path.Combine(cacheRoot, PrivateRootName), Optional: false));
        }

        string? runtimeRoot = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtimeRoot))
        {
            return roots;
        }

        if (!Path.IsPathFullyQualified(runtimeRoot) || !Directory.Exists(runtimeRoot))
        {
            return roots;
        }

        roots.Add(new PrivateBaseRoot(Path.Combine(runtimeRoot, PrivateRootName), Optional: true));
        return roots;
    }

    // One base root of the private root: the directory the gate's private
    // roots stand under, and whether the gate can do without it. The cache
    // root is the one the gate needs; the runtime directory is only its
    // fallback, so it is the optional one.
    private readonly record struct PrivateBaseRoot(string Root, bool Optional);

    // The directories of the gate's own probe chain below the user's home:
    // the private base root (the gate's private roots stand under it) and
    // the directories above it, up to the home. A nuget.config planted in
    // one of them answers the dotnet nuget locals probe of the next run:
    // the probe's working root is a fresh directory under the base root
    // and NuGet walks the ancestors of that root itself. A writable home
    // root at (or over) one of them would hand the restore write access
    // to that chain, so the restore sandbox refuses it
    // (RestoreHomeBinds.RequireNotOverTheProbeChain).
    //
    // The chain is the REAL chain: the home and every base root that stands
    // on it are resolved first (the links followed, the `..` collapsed - the
    // gate's own resolver, PathHelper.ResolveFinal), and the walk goes up from
    // the resolved base root, under the resolved home. A base root
    // spelled outside the home that stands inside it (a link, a `..`) is a
    // directory of the chain and is refused as one; a comparison on the
    // spellings would not see it, and the empty chain it answered with
    // skipped the check.
    //
    // A path that cannot be resolved (a link cycle, a chain of more than
    // 40 links, or access denied on a link) is a refusal, not an empty
    // chain: the gate does not know where its own chain stands, and a
    // check that did not run is not a pass - the optional candidate
    // excepted (the runtime directory, skipped below).
    public static (IReadOnlyList<string> Chain, string? Refusal) ProbeChainUnder(string home)
    {
        if (Resolve(home) is not { Length: > 0 } resolvedHome)
        {
            return ([], $"the user's home {home} cannot be resolved ({PathHelper.UnresolvableReason})");
        }

        List<string> chain = [];
        foreach (PrivateBaseRoot candidate in PrivateBaseRoots())
        {
            if (Resolve(candidate.Root) is not { Length: > 0 } resolvedBase)
            {
                if (candidate.Optional)
                {
                    // The runtime directory is a candidate the gate may do
                    // without; the home and the cache root are not (#1064).
                    continue;
                }

                return ([], $"the private base root {candidate.Root} cannot be resolved ({PathHelper.UnresolvableReason})");
            }

            string? current = resolvedBase;
            while (current is not null && IsUnderHome(current, resolvedHome))
            {
                if (!chain.Exists(directory => string.Equals(directory, current, TrustRoots.PathComparison)))
                {
                    chain.Add(current);
                }

                current = ParentOf(current);
            }
        }

        return (chain, null);
    }

    // D-8 (#1220, the PR #1074 delta-3 review): the probe chain above is the
    // part of it under the home, which the restore's writable HOME roots
    // are judged against. A writable root OUTSIDE the home (the restore's
    // packages root when NUGET_PACKAGES points outside $HOME) has the same
    // channel when the gate's cache root lies outside the home too
    // (XDG_CACHE_HOME elsewhere): a root at or above a private base root
    // contains the probe's working roots and every ancestor NuGet walks, so
    // the restore could plant a nuget.config there that answers the next
    // run's probe. The answer is the refusal's reason, or null when the
    // root contains no base root. The comparison is on the real paths; a
    // candidate or a needed base root that cannot be resolved is a
    // refusal, the optional runtime base root is skipped (the chain's own
    // rule above).
    public static string? WritableRootOverProbeBase(string candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (Resolve(candidate) is not { Length: > 0 } realCandidate)
        {
            return $"cannot be resolved ({PathHelper.UnresolvableReason}), so the gate cannot prove it holds none of its own probe chain";
        }

        foreach (PrivateBaseRoot baseRoot in PrivateBaseRoots())
        {
            if (Resolve(baseRoot.Root) is not { Length: > 0 } realBase)
            {
                if (baseRoot.Optional)
                {
                    continue;
                }

                return $"cannot be checked against the gate's own probe chain: the private base root {baseRoot.Root} cannot be resolved ({PathHelper.UnresolvableReason})";
            }

            if (PathHelper.EqualsOrUnder(realBase, realCandidate, TrustRoots.PathComparison))
            {
                return $"is or contains {baseRoot.Root}, a private base root of the gate's own probe chain";
            }
        }

        return null;
    }

    // Whether the resolved path lies strictly under the resolved home: the
    // home's own path is not under it. Both sides are the resolved
    // spellings, so the comparison is on the real paths and never on the
    // spellings.
    private static bool IsUnderHome(string path, string resolvedHome)
    {
        string prefix = resolvedHome.EndsWith('/', StringComparison.Ordinal)
            ? resolvedHome
            : resolvedHome + '/';

        return path.StartsWith(prefix, TrustRoots.PathComparison);
    }

    // The parent of a resolved path: the resolved paths carry '/' as their
    // separator (the gate's own resolver's spelling), so the parent is the
    // part before the last separator - null at the file-system root.
    private static string? ParentOf(string path)
    {
        int separator = path.LastIndexOf('/', StringComparison.Ordinal);
        return separator <= 0 ? null : path[..separator];
    }

    // The directory, once the gate is done with it. A directory that cannot be
    // removed is left behind, never fatal.
    //
    // The seam above when a test set it, and then the delete does not run at
    // all: the seam replaces the delete, not the rules around it.
    private static void TryDeleteDirectory(string directory)
    {
        Action<string>? delete = DeleteDirectory;
        if (delete is not null)
        {
            delete(directory);
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // The refusal of the chain of the private root, or null when every
    // directory of it is safe. The walk starts at the root itself and ends at
    // the file-system root: every directory of the chain is checked, not only
    // the ones below the user's home - a directory of the chain that another
    // account owns can be renamed under the check, which is the old
    // time-of-check-to-time-of-use hole. The walk of a private root under the
    // run's own tree goes on above that tree as well (the boundary): the
    // directories above it (the temp directory's) can rename the tree under the
    // check too, so they are judged by the relaxed rule of the ancestors - a
    // directory another account can write to is safe there only when it
    // carries the sticky bit and the gate's user or root owns it.
    private static string? ChainRefusal(string resolved, string? boundary = null)
    {
        DirectoryInfo? current = new(resolved);
        bool aboveBoundary = false;
        while (current is not null)
        {
            string? refusal = DirectoryRefusal(current.FullName, stickyAllowed: aboveBoundary);
            if (refusal is not null)
            {
                return refusal;
            }

            if (boundary is not null && PathHelper.PathsEqual(current.FullName, boundary))
            {
                aboveBoundary = true;
            }

            current = current.Parent;
        }

        return null;
    }

    // The refusal of one directory of the chain, or null when the directory is
    // safe: the gate's user or root owns it, and no other account can write
    // into it. The group-write bit is accepted only for the user's own private
    // group (the umask-002 convention of Debian and Ubuntu), and every refusal
    // names the directory and the fix.
    //
    // A host where the ownership cannot be read at all refuses the run: the
    // gate does not know who owns the directory, and a check that did not run
    // is not a pass.
    //
    // stickyAllowed is the relaxed rule of a directory above the run's own
    // tree: there a directory that another account can write to is safe in the
    // shape of the temp directory of a host - the sticky bit, and the gate's
    // user or root as its owner - and every other directory follows the rule
    // above.
    private static string? DirectoryRefusal(string path, bool stickyAllowed)
    {
        DirectoryFacts facts = ReadFacts(path);
        if (facts.Limitation is { } limitation)
        {
            return limitation;
        }

        if (facts.Mode is not { } mode)
        {
            return $"{path} cannot be read for its mode; the gate does not know who can write into it; point XDG_CACHE_HOME at a private directory";
        }

        if (facts.Uid is not { } uid)
        {
            return $"{path} cannot be read for its owner; the gate does not know who could replace it under the check; point XDG_CACHE_HOME at a private directory the gate's user owns";
        }

        if (uid != UnixIdentity.EffectiveUserId() && uid is not 0)
        {
            return $"{path} is owned by the account {uid.ToString(CultureInfo.InvariantCulture)}, not by the gate's user ({UnixIdentity.EffectiveUserId().ToString(CultureInfo.InvariantCulture)}) nor by root; another account could replace the directory under the check; point XDG_CACHE_HOME at a private directory the gate's user owns";
        }

        if (mode.HasFlag(UnixFileMode.OtherWrite))
        {
            return stickyAllowed && IsSticky(mode)
                ? null
                : Refusal(path, "is writable by every account", "o-w");
        }

        return ModeRefusal(path, mode, facts, stickyAllowed);
    }

    // The refusal of the mode of the directory: the other-write bit is never
    // allowed, and the group-write bit only for the user's own private group
    // (the umask-002 convention of Debian and Ubuntu). Above the run's own tree
    // the group-write bit is allowed as well when the directory carries the
    // sticky bit and the gate's user or root owns it. Null when the mode is
    // safe.
    private static string? ModeRefusal(string path, UnixFileMode mode, DirectoryFacts facts, bool stickyAllowed)
    {
        if (!mode.HasFlag(UnixFileMode.GroupWrite))
        {
            return null;
        }

        if (stickyAllowed && IsSticky(mode))
        {
            return null;
        }

        return IsPrivateGroupDirectory(facts)
            ? null
            : Refusal(path, "is writable by its group, and its group is not the gate user's own private group", "g-w");
    }

    // Whether the directory's mode carries the sticky bit: the bit the
    // kernel's S_ISVTX is, in the mode the read brought.
    private static bool IsSticky(UnixFileMode mode) => ((uint)mode & StickyBit) != 0;

    // The refusal of one directory of the chain: it names the directory, what
    // is wrong with it and the fix - the chmod that takes the write bit away
    // and the cache root the user can point the gate at instead.
    private static string Refusal(string path, string what, string chmod)
        => $"{path} {what}; run 'chmod {chmod} {path}' or point XDG_CACHE_HOME at a private directory";

    // Whether the group of a gid is the gate's user's own private group: the
    // umask-002 convention of Debian and Ubuntu (pam_umask usergroups) - the
    // user's own group, the group may write, and nobody else is in it.
    private static bool IsPrivateGroup(uint gid)
    {
        if (UnixIdentity.CurrentUser() is not { } user)
        {
            return false;
        }

        return UnixIdentity.GroupById(gid, user.Name) is { } group && UnixIdentity.IsPrivateGroup(user, group);
    }

    // Whether the group of the directory is the gate's user's own private
    // group. A directory whose group the gate cannot read is not one: the
    // gate does not know who may write into it.
    private static bool IsPrivateGroupDirectory(DirectoryFacts facts)
    {
        if (facts.Gid is not { } gid)
        {
            return false;
        }

        return IsPrivateGroup(gid);
    }

    // What the gate knows about one path: its mode, its owner and its
    // group, and the limitation that stopped the read (null when the read
    // ran). The read is the libc stat - the gate's one stat read
    // (Sy11a.Gate.FileTree.UnixStat) - and it answers all three at
    // once.
    //
    // Where the read cannot run at all (a host that is not Linux, an
    // architecture whose struct layout is unknown, a libc that exports no
    // plain stat) or fails (any other failure of the read, named by its
    // type), the limitation is the answer, and the callers refuse it: a
    // check that did not run is not a pass. Where the stat call itself
    // failed (a vanished path, an unreadable one) the facts are unknown,
    // and an unknown owner is not an own owner.
    private readonly record struct DirectoryFacts(UnixFileMode? Mode, uint? Uid, uint? Gid, string? Limitation);

    // The check the stat read belongs to: the wording of a limitation names
    // the check that could not run, so the operator knows what to look at.
    private const string StatCheck = "the gate's private root check";

    // The sticky bit of a directory's mode (the kernel's S_ISVTX, 01000
    // octal): the bit that says a directory another account can write to
    // gives a file away only to the account that owns it. The value is the
    // BCL's own UnixFileMode.StickyBit (512 = 0x200), carried here as the
    // number because the raw mode the libc read returns is a plain uint.
    private const uint StickyBit = 0x200;

    // The seam of the stat read: a test may replace the gate's one libc stat
    // read with an answer of its own, so a row can drive the refusal a test
    // host cannot produce - a libc that exports no plain `stat` (the read
    // raises EntryPointNotFoundException) and a host without a libc at all
    // (DllNotFoundException). PRODUCTION NEVER SETS IT: it is null there,
    // always, and the real read runs - the seam changes no behaviour of the
    // gate. The tests of the refusals (#1064) set it, and set it back to
    // null when they end: the seam is static, and it leaks into every test
    // that runs after it.
    internal static Func<string, (uint Uid, uint Gid, uint Mode)?>? StatRead { get; set; }

    // The seam of the host's answer whether the read can run at all (a host
    // that is not Linux, an architecture whose struct layout is unknown):
    // the same shape, for the limitation such a host carries. The tests of
    // the refusals (#1064) set it, and set it back to null when they end.
    internal static Func<string, string?>? HostLimitationRead { get; set; }

    // The seam of the create of a directory: a test may replace the gate's own
    // create with an answer of its own, so a row can reach the arm that
    // refuses a home that cannot hold the private root (a home that is
    // missing or read-only) without such a home. PRODUCTION NEVER SETS IT: it
    // is null there, always, and the real create runs - the seam changes no
    // behaviour of the gate. The tests of the refusals set it, and set it back
    // to null when they end: the seam is static, and it leaks into every test
    // that runs after it.
    internal static Func<string, bool>? CreateDirectory { get; set; }

    // The seam of the resolve of a path: a test may replace the gate's own
    // resolver with an answer of its own, so a row can reach the arm that
    // refuses a private root that cannot be resolved (a link cycle, a chain
    // of more than 40 links, or access denied on a link) without building
    // one. PRODUCTION NEVER SETS IT: it is null there, always, and the real
    // resolver runs - the seam changes no behaviour of the gate. The tests of
    // the refusals set it, and set it back to null when they end.
    internal static Func<string, string?>? ResolvePath { get; set; }

    // The seam of the delete of a private root: a test may replace the gate's
    // own delete with an answer of its own, so a row can see the refusal of a
    // private root the gate made without the file system. PRODUCTION NEVER
    // SETS IT: it is null there, always, and the real delete runs - the seam
    // changes no behaviour of the gate. The tests of the refusals set it, and
    // set it back to null when they end.
    internal static Action<string>? DeleteDirectory { get; set; }

    private static DirectoryFacts ReadFacts(string path)
    {
        if (HostLimitation() is { } limitation)
        {
            return new DirectoryFacts(Mode: null, Uid: null, Gid: null, Limitation: limitation);
        }

        try
        {
            if (Stat(path) is { } read)
            {
                // The read's own mask keeps the permission bits and the sticky
                // bit (0x3FF) and drops the kind bits and the set-user and
                // set-group bits: the sticky bit is what tells a temp
                // directory of a host from a directory another account took
                // over.
                return new DirectoryFacts(Mode: (UnixFileMode)(read.Mode & 0x3FF), Uid: read.Uid, Gid: read.Gid, Limitation: null);
            }
        }
        catch (DllNotFoundException)
        {
            // A host without a libc at all: the read cannot run, and the run
            // refuses with the limitation named - never an exception out of
            // the check.
            return new DirectoryFacts(Mode: null, Uid: null, Gid: null, Limitation: UnixStat.MissingExportLimitation(StatCheck));
        }
        catch (EntryPointNotFoundException)
        {
            // glibc older than 2.33 exports no plain `stat`: the read cannot
            // run, and the run refuses with the limitation named.
            return new DirectoryFacts(Mode: null, Uid: null, Gid: null, Limitation: UnixStat.MissingExportLimitation(StatCheck));
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            // Any other failure of the read is a refusal too, not a crash
            // of the gate: the check fails closed, the callers see a
            // limitation and never an exception, and the failure is named
            // by its type - never by the message of the exception, whose
            // wording is not this check's own.
            return new DirectoryFacts(Mode: null, Uid: null, Gid: null, Limitation: UnixStat.InteropFailureLimitation(StatCheck, ex));
        }

        // The stat call itself failed: the path is gone, or the process may
        // not read it. The facts are unknown, and the callers refuse.
        return new DirectoryFacts(Mode: null, Uid: null, Gid: null, Limitation: null);
    }

    // The host's answer whether the read can run at all: the seam above
    // when a test set it, and then the gate's own host check does not run
    // at all - the seam replaces the read, not the rules around it.
    private static string? HostLimitation()
    {
        Func<string, string?>? read = HostLimitationRead;
        return read is not null ? read(StatCheck) : UnixStat.HostLimitation(StatCheck);
    }

    // The owner uid, the group gid and the mode bits of one path: the seam
    // above when a test set it, and then the gate's one libc stat read
    // (Sy11a.Gate.FileTree.UnixStat) does not run at all. The interop, the
    // struct layouts and the architecture handling live there.
    private static (uint Uid, uint Gid, uint Mode)? Stat(string path)
    {
        Func<string, (uint Uid, uint Gid, uint Mode)?>? read = StatRead;
        return read is not null ? read(path) : UnixStat.TryStatWithGroup(path);
    }

    // The real path of a path: the seam above when a test set it, and then the
    // gate's own resolver (PathHelper.ResolveFinal, which follows the links
    // and collapses the `..`) does not run at all. The seam replaces the
    // resolve, not the rules around it: a null answer is a path that cannot
    // be resolved, and every caller of the resolver refuses it as one.
    private static string? Resolve(string path)
    {
        Func<string, string?>? resolve = ResolvePath;
        return resolve is not null ? resolve(path) : PathHelper.ResolveFinal(path);
    }

    // The directory, created with the gate's user alone as its owner: read, write
    // and search for the user, nothing for group and others. False when the
    // directory cannot be created or its mode cannot be set.
    //
    // The seam above when a test set it, and then the create does not run at
    // all: the seam replaces the create, not the rules around it, and a false
    // answer is a directory that cannot be created.
    private static bool TryCreatePrivateDirectory(string directory)
    {
        Func<string, bool>? create = CreateDirectory;
        if (create is not null)
        {
            return create(directory);
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                _ = Directory.CreateDirectory(directory);
                return true;
            }

            _ = Directory.CreateDirectory(directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    // The sweep of the base root: a run that was killed leaves its private root
    // behind, and the root of a verify holds the nupkg copies of the package.
    // A directory older than a day is removed. The sweep is a best effort (a
    // directory it cannot read is left to a later run) and it never follows a
    // link: the delete of a link's target belongs to the owner of the link.
    private static void PruneStale(string baseRoot, DateTimeOffset now)
    {
        DateTime threshold = now.UtcDateTime - _staleAfter;

        string[] directories;
        try
        {
            directories = [.. Directory.EnumerateDirectories(baseRoot)];
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (string directory in directories)
        {
            TryPruneDirectory(directory, threshold);
        }
    }

    // One directory of the base root, removed when it is a private root of a
    // killed run (its name carries the run's guid) and it is older than the
    // threshold. Every read of it stays inside the try that guards the delete:
    // a directory whose state the file system will not tell is left to a later
    // run, not an exception out of the sweep.
    private static void TryPruneDirectory(string directory, DateTime threshold)
    {
        try
        {
            if (!IsPrivateRootName(Path.GetFileName(directory)))
            {
                return;
            }

            if (Directory.GetLastWriteTimeUtc(directory) >= threshold)
            {
                return;
            }

            if (IsSymlink(directory))
            {
                return;
            }

            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Whether the name is one of the gate's own private roots: the purpose and
    // the run's guid (the canonical 32-hex-character format).
    private static bool IsPrivateRootName(string name)
    {
        int separator = name.LastIndexOf('-', StringComparison.Ordinal);
        return separator > 0 && Guid.TryParseExact(name[(separator + 1)..], "N", out _);
    }

    private static bool IsSymlink(string path)
    {
        try
        {
            FileSystemInfo info = new DirectoryInfo(path);
            return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }
}
