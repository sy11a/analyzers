using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1064, the must-fix round: the gate's private root (the probe's and the verify's working directory) is accepted only where
/// the whole chain up to `/` is the user's or root's and no other account can write into it, the user's own nuget.config
/// above it answers as it always did, a config of another account refuses, and a private root inside the repository refuses.
/// The rows change XDG_CACHE_HOME and HOME for the process, so they share the serial collection of the other gate-config rows.
/// </summary>
// The temp directory (and so every scratch directory) is below the world-writable /tmp, so a refusal row can only tell its own
// directory apart from /tmp by the NAME the message carries; the accept rows therefore build their directories under the
// user's real cache root, whose chain is the one the gate runs in.
[UnsupportedOSPlatform("windows")]
[Collection(PackageSignatureGateConfigTests.SerialName)]
public sealed class PackageSignatureGateConfigPrivateRootTests : IDisposable
{
    private const UnixFileMode Mode0777 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode Mode0775 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode Mode0755 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly SignedPackageRepo _packages = new();
    private readonly List<string> _cleanup = [];

    public void Dispose()
    {
        foreach (string directory in _cleanup)
        {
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

        _packages.Dispose();
    }

    // A directory of its own below the scratch directory, with exactly this mode (the umask does not decide).
    private string ScratchDirectory(string name, UnixFileMode mode)
    {
        string directory = Path.Combine(_packages.Scratch, name);
        _ = Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, mode);
        return directory;
    }

    // A directory below the user's real cache root: its chain is the chain the gate runs in on this host, so it is the place
    // an ACCEPT row can stand (everything below /tmp is refused for /tmp's own sake).
    private string CacheDirectory(UnixFileMode mode)
    {
        string directory = Path.Combine(ToolDownload.CacheRoot(), "sy11a-tests-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, mode);
        _cleanup.Add(directory);
        return directory;
    }

    // The refusal the resolve ends in, with the environment the row asks for.
    private async Task<string> RefusalAsync(params (string Name, string? Value)[] environment)
    {
        using EnvironmentScope scope = new([.. environment, ("NUGET_PACKAGES", null), ("XDG_RUNTIME_DIR", null)]);
        TrustFailureException failure = await Assert.ThrowsAsync<TrustFailureException>(async () => await TrustRoots.ResolveAsync(_packages.Repo.Root, _packages.Repo.Root, runTempRoot: null, TestContext.Current.CancellationToken));
        return failure.Message;
    }

    private static async Task<int> RunAsync(string file, params string[] arguments)
    {
        ProcessStartInfo start = new(file) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        _ = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return process.ExitCode;
    }

    // A group id of the user other than the primary one (the supplementary groups `id -G` names), or null.
    private static async Task<uint?> ForeignGroupAsync()
    {
        ProcessStartInfo start = new("id", "-G") { RedirectStandardOutput = true, UseShellExecute = false };
        using Process process = Process.Start(start)!;
        string output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        uint primary = UnixIdentity.CurrentUser()?.PrimaryGroupId ?? uint.MaxValue;
        foreach (string token in output.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint gid) && gid != primary)
            {
                return gid;
            }
        }

        return null;
    }

    // ---- the private-directory refusals (deleting the mode check fails them) ----

    // The mode check refuses the directory itself: the message names it, so the refusal is not /tmp's.
    [Fact]
    public async Task CacheRootUnderAWorldWritableDirectory_IsRefusedAndTheMessageNamesTheDirectoryAndTheFixAsync()
    {
        string open = ScratchDirectory("open", Mode0777);

        string message = await RefusalAsync(("XDG_CACHE_HOME", open));

        Assert.Contains($"{open} is writable by every account", message, StringComparison.Ordinal);
        Assert.Contains($"chmod o-w {open}", message, StringComparison.Ordinal);
        Assert.Contains("XDG_CACHE_HOME", message, StringComparison.Ordinal);
    }

    // 0775 with a group that is not the user's own private group: the group-write bit is refused, with the g-w fix.
    [Fact]
    public async Task CacheRootUnderAGroupWritableDirectoryOfAForeignGroup_IsRefusedAndTheMessageNamesTheDirectoryAndTheFixAsync()
    {
        string shared = ScratchDirectory("shared", Mode0775);
        uint? foreign = await ForeignGroupAsync();
        if (foreign is { } gid)
        {
            Assert.Equal(0, await RunAsync("chgrp", gid.ToString(CultureInfo.InvariantCulture), shared));
        }
        else
        {
            // A host whose user has one group only: the directory's group is the primary one. That is a foreign group exactly
            // when the primary group is not a private one (the check's own reading); otherwise the shape cannot be built here.
            UnixIdentity.UserIdentity user = UnixIdentity.CurrentUser()!.Value;
            UnixIdentity.GroupIdentity? group = UnixIdentity.GroupById(user.PrimaryGroupId, user.Name);
            Assert.SkipWhen(group is { } own && UnixIdentity.IsPrivateGroup(user, own),
                "the account has no group besides its own private group, so a foreign-group directory cannot be built");
        }

        string message = await RefusalAsync(("XDG_CACHE_HOME", shared));

        Assert.Contains($"{shared} is writable by its group", message, StringComparison.Ordinal);
        Assert.Contains($"chmod g-w {shared}", message, StringComparison.Ordinal);
        Assert.Contains("XDG_CACHE_HOME", message, StringComparison.Ordinal);
    }

    // HOME in the world-writable temp directory: the chain reaches /tmp (1777), which is refused by name.
    [Fact]
    public async Task HomeInsideTheStickyTempDirectory_IsRefusedAndTheMessageNamesTheTempDirectoryAsync()
    {
        Assert.SkipUnless(Directory.Exists("/tmp") && File.GetUnixFileMode("/tmp").HasFlag(UnixFileMode.OtherWrite),
            "/tmp is not world-writable on this host");
        string home = Path.Combine("/tmp", "sy11a-home-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(home);
        _cleanup.Add(home);

        string message = await RefusalAsync(("XDG_CACHE_HOME", null), ("HOME", home));

        Assert.Contains("/tmp is writable by every account", message, StringComparison.Ordinal);
        Assert.Contains("chmod o-w /tmp", message, StringComparison.Ordinal);
    }

    // ---- the user's own private group is accepted ----

    [Fact]
    public async Task CacheRootUnderAGroupWritableDirectoryOfTheUsersOwnPrivateGroup_IsAcceptedAndTheRunProceedsAsync()
    {
        // The shape the check reads: the user's primary group, named like the user, with no member of its own. Making it
        // would need /etc/group, which a test cannot change, so a host without it skips the row.
        UnixIdentity.UserIdentity? user = UnixIdentity.CurrentUser();
        UnixIdentity.GroupIdentity? group = user is { } u ? UnixIdentity.GroupById(u.PrimaryGroupId, u.Name) : null;
        Assert.SkipUnless(user is { } current && group is { } primary && UnixIdentity.IsPrivateGroup(current, primary),
            "the account has no private group (its primary group is not named like the user, or lists members); the shape the check reads cannot be built without changing /etc/group");

        string shared = CacheDirectory(Mode0775);
        // The directory is the user's own and its group is the primary group (a fresh directory is created with it).
        Assert.Equal(UnixIdentity.CurrentUser()!.Value.PrimaryGroupId, UnixStat.TryStatWithGroup(shared)!.Value.Gid);

        TrustRoots roots;
        using (EnvironmentScope scope = new(("XDG_CACHE_HOME", shared), ("NUGET_PACKAGES", null), ("XDG_RUNTIME_DIR", null)))
        {
            roots = await TrustRoots.ResolveAsync(_packages.Repo.Root, _packages.Repo.Root, runTempRoot: null, TestContext.Current.CancellationToken);
        }

        Assert.True(roots.Valid);
        Assert.True(Path.IsPathRooted(roots.PackagesRoot));
    }

    // ---- the user's own nuget.config on the chain ----

    [Fact]
    public async Task OwnNuGetConfigAboveThePrivateRoot_IsAcceptedAndTheProbeAnswersAsWithoutItAsync()
    {
        TrustRoots expected;
        using (EnvironmentScope scope = new(("XDG_CACHE_HOME", null), ("NUGET_PACKAGES", null), ("XDG_RUNTIME_DIR", null)))
        {
            expected = await TrustRoots.ResolveAsync(_packages.Repo.Root, _packages.Repo.Root, runTempRoot: null, TestContext.Current.CancellationToken);
        }

        string cache = CacheDirectory(Mode0755);
        await File.WriteAllTextAsync(Path.Combine(cache, "nuget.config"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration />", TestContext.Current.CancellationToken);
        TrustRoots actual;
        using (EnvironmentScope scope = new(("XDG_CACHE_HOME", cache), ("NUGET_PACKAGES", null), ("XDG_RUNTIME_DIR", null)))
        {
            actual = await TrustRoots.ResolveAsync(_packages.Repo.Root, _packages.Repo.Root, runTempRoot: null, TestContext.Current.CancellationToken);
        }

        Assert.True(actual.Valid);
        Assert.Equal(expected.PackagesRoot, actual.PackagesRoot, StringComparer.Ordinal);
    }

    [Fact]
    public async Task OwnNuGetConfigInAPrivateDirectory_IsAllowedAndAMalformedOneIsRefusedNamingTheFileAsync()
    {
        string parent = ScratchDirectory("own-config", Mode0755);
        string root = Path.Combine(parent, "root");
        _ = Directory.CreateDirectory(root);
        string config = Path.Combine(parent, "nuget.config");

        await File.WriteAllTextAsync(config, "<configuration />", TestContext.Current.CancellationToken);
        GateNuGetConfig.AncestorConfigAnswer allowed = GateNuGetConfig.AncestorConfig(root);

        await File.WriteAllTextAsync(config, "this is not xml <<<", TestContext.Current.CancellationToken);
        GateNuGetConfig.AncestorConfigAnswer broken = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Allowed, allowed.Verdict);
        Assert.Equal(config, allowed.Path, StringComparer.Ordinal);
        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Unreadable, broken.Verdict);
        Assert.Contains(config, broken.Message, StringComparison.Ordinal);
    }

    // The file of another account cannot be made without a chown (root only), so the row takes a file such an account owns
    // (a symlink to it stands as the nuget.config: the check stats through the link), and a root run chowns one of its own.
    [Fact]
    public async Task NuGetConfigOwnedByAnotherAccount_IsRefusedAsAConfigOfAnotherAccountAsync()
    {
        string parent = ScratchDirectory("foreign-config", Mode0755);
        string root = Path.Combine(parent, "root");
        _ = Directory.CreateDirectory(root);
        string config = Path.Combine(parent, "nuget.config");

        if (UnixIdentity.EffectiveUserId() is 0)
        {
            await File.WriteAllTextAsync(config, "<configuration />", TestContext.Current.CancellationToken);
            Assert.Equal(0, await RunAsync("chown", "65534", config));
        }
        else
        {
            string? foreign = ForeignOwnedFile();
            Assert.SkipWhen(foreign is null, "no file owned by a third account was found on this host and the test runner is not root, so a foreign-owned nuget.config cannot be built");
            _ = File.CreateSymbolicLink(config, foreign);
        }

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Equal(config, answer.Path, StringComparer.Ordinal);
        Assert.Contains("belongs to another account", answer.Message, StringComparison.Ordinal);
    }

    // The first file below the system directories that neither the user nor root owns.
    private static string? ForeignOwnedFile()
    {
        uint me = UnixIdentity.EffectiveUserId();
        EnumerationOptions options = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string top in new[] { "/var/spool", "/var/lib", "/var/cache", "/etc", "/usr/share" })
        {
            if (!Directory.Exists(top))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(top, "*", options).Take(3000))
            {
                if (UnixStat.TryStatWithGroup(file) is { } facts && facts.Uid != me && facts.Uid is not 0)
                {
                    return file;
                }
            }
        }

        return null;
    }

    // #1064 (the fail-closed owner check): a directory of the chain that another account owns is refused with the named
    // error, whatever its mode. A chown is root's, and the cache root must stay writable for the gate's user to build the
    // private root in it, so a non-root run takes a directory such an account owns that the user can write to (a sticky or
    // world-writable one); a host with neither skips.
    [Fact]
    public async Task CacheRootOwnedByAnotherAccount_IsRefusedAndTheMessageNamesTheDirectoryAndTheOwnerAsync()
    {
        string foreignCache;
        if (UnixIdentity.EffectiveUserId() is 0)
        {
            foreignCache = ScratchDirectory("foreign-cache", Mode0755);
            Assert.Equal(0, await RunAsync("chown", "65534", foreignCache));
        }
        else
        {
            string? found = ForeignOwnedWritableDirectory();
            Assert.SkipWhen(found is null, "no directory owned by a third account that the user can write to was found on this host and the test runner is not root, so a foreign-owned cache root cannot be built");
            foreignCache = found;
        }

        // The resolve creates the base root (sy11a-lint) in the cache root before the chain check refuses, and only removes its
        // own private root again; in a system directory that base root would stay behind, so the row removes the one it made
        // (never one that was there before) and asserts nothing of it is left.
        string baseRoot = Path.Combine(foreignCache, "sy11a-lint");
        bool existed = Directory.Exists(baseRoot);
        string message;
        try
        {
            message = await RefusalAsync(("XDG_CACHE_HOME", foreignCache));
        }
        finally
        {
            if (!existed && Directory.Exists(baseRoot))
            {
                Directory.Delete(baseRoot, recursive: true);
            }
        }

        Assert.Contains($"{foreignCache} is owned by the account ", message, StringComparison.Ordinal);
        Assert.Contains("not by the gate's user", message, StringComparison.Ordinal);
        Assert.Contains("XDG_CACHE_HOME", message, StringComparison.Ordinal);
        Assert.Equal(existed, Directory.Exists(baseRoot));
    }

    // The first directory below the system directories that neither the user nor root owns and the user can write to.
    private static string? ForeignOwnedWritableDirectory()
    {
        uint me = UnixIdentity.EffectiveUserId();
        EnumerationOptions options = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string top in new[] { "/var/tmp", "/var/spool", "/var/lib", "/var/cache", "/run" })
        {
            if (!Directory.Exists(top))
            {
                continue;
            }

            foreach (string directory in Directory.EnumerateDirectories(top, "*", options).Take(3000))
            {
                if (UnixStat.TryStatWithGroup(directory) is { } facts && facts.Uid != me && facts.Uid is not 0
                    && (facts.Mode & (uint)UnixFileMode.OtherWrite) != 0)
                {
                    return directory;
                }
            }
        }

        return null;
    }

    // ---- the stat read that cannot run (#1064) ----

    // The host-limitation path is reached on a host that is not Linux or whose architecture has no declared layout, and
    // this host is neither, so the row cannot make the read fail. It pins what can be pinned here: on a supported host the
    // limitation is null (the check runs, it is never skipped), and the wording of the two limitations the refusals carry
    // names the check that could not run and the libc stat, so the run's refusal is the named one and not a crash.
    [Fact]
    public void TheLimitationOfTheStatRead_IsNullOnASupportedHostAndNamesTheCheckWhenTheReadCannotRun()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64,
            "the host is not a supported Linux host; the null answer is the supported host's");

        Assert.Null(UnixStat.HostLimitation("the gate's private root check"));
        string missing = UnixStat.MissingExportLimitation("the gate's private root check");
        Assert.Contains("the gate's private root check", missing, StringComparison.Ordinal);
        Assert.Contains("libc stat", missing, StringComparison.Ordinal);
        Assert.Contains("does not export", missing, StringComparison.Ordinal);
    }

    // ---- the one stat interop answers the group (#1064) ----

    // A file the user just made is the user's own, and its group is the user's primary group (a scratch directory is not
    // setgid, so the file takes the primary group).
    [Fact]
    public async Task TheGateStatOfAFileOfTheUser_AnswersTheUsersUidAndPrimaryGroupAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the read is Linux's libc stat");
        UnixIdentity.UserIdentity? user = UnixIdentity.CurrentUser();
        Assert.SkipWhen(user is null, "the account has no passwd entry, so its primary group cannot be read");
        string directory = ScratchDirectory("own-file", Mode0755);
        Assert.SkipWhen(File.GetUnixFileMode(directory).HasFlag(UnixFileMode.SetGroup), "the scratch directory is setgid, so a file takes its group");
        string file = Path.Combine(directory, "own.txt");
        await File.WriteAllTextAsync(file, "own", TestContext.Current.CancellationToken);

        (uint Uid, uint Gid, uint Mode)? facts = UnixStat.TryStatWithGroup(file);

        _ = Assert.NotNull(facts);
        Assert.Equal(UnixIdentity.EffectiveUserId(), facts.Value.Uid);
        Assert.Equal(user.Value.PrimaryGroupId, facts.Value.Gid);
        Assert.True(UnixStat.IsRegular(facts.Value.Mode));
        Assert.Null(UnixStat.TryStatWithGroup(Path.Combine(directory, "missing.txt")));
    }

    // ---- the refusals of the stat read, through the seams (#1064) ----

    // The run with the seams the row asks for, and the refusal it ends in. The seams are static, so they are set back to null
    // when the row ends: a seam left set would leak into every row that runs after it.
    private async Task<string> RefusalWithSeamsAsync(
        Func<string, (uint Uid, uint Gid, uint Mode)?>? statRead,
        Func<string, string?>? hostLimitationRead)
    {
        string cache = ScratchDirectory("seam-cache-" + Guid.NewGuid().ToString("N"), Mode0755);
        GateNuGetConfig.StatRead = statRead;
        GateNuGetConfig.HostLimitationRead = hostLimitationRead;
        try
        {
            return await RefusalAsync(("XDG_CACHE_HOME", cache));
        }
        finally
        {
            GateNuGetConfig.StatRead = null;
            GateNuGetConfig.HostLimitationRead = null;
        }
    }

    // A libc that exports no plain `stat` raises EntryPointNotFoundException, and a host without a libc DllNotFoundException:
    // both are the NAMED missing-export refusal and the run does not proceed. Reverting the two catches
    // (GateNuGetConfig.cs) leaves the generic catch (GateNuGetConfig.cs), whose wording names the exception type
    // and not the missing export, so the row fails; reverting the whole catch block lets the exception out of the check.
    [Fact]
    public async Task TheStatReadWithoutAnExport_IsTheNamedMissingExportRefusalAndTheRunDoesNotProceedAsync()
    {
        int reads = 0;
        string message = await RefusalWithSeamsAsync(_ =>
        {
            reads++;
            throw new EntryPointNotFoundException("stat");
        }, hostLimitationRead: null);

        Assert.True(reads > 0, "the seam was never reached");
        Assert.Contains(UnixStat.MissingExportLimitation("the gate's private root check"), message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheStatReadWithoutALibc_IsTheNamedMissingExportRefusalAndTheRunDoesNotProceedAsync()
    {
        int reads = 0;
        string message = await RefusalWithSeamsAsync(_ =>
        {
            reads++;
            throw new DllNotFoundException("libc");
        }, hostLimitationRead: null);

        Assert.True(reads > 0, "the seam was never reached");
        Assert.Contains(UnixStat.MissingExportLimitation("the gate's private root check"), message, StringComparison.Ordinal);
    }

    // The host that cannot run the read at all is the named host-limitation refusal, and the read itself never runs. Reverting
    // the handling of the host's answer (GateNuGetConfig.cs, the `HostLimitation()` check in ReadFacts) lets the read
    // run: the seam answers null, which is a failed stat, so the refusal that is left is "cannot be read for its mode" (the
    // facts are unknown) and not the host limitation. The row fails on both assertions: the limitation is not in the message
    // and the read ran.
    [Fact]
    public async Task ANoStatHost_IsTheNamedHostLimitationRefusalAndTheReadNeverRunsAsync()
    {
        const string Limitation = "the gate's private root check reads Linux's libc stat, which the sentinel host does not have";
        int reads = 0;
        string message = await RefusalWithSeamsAsync(_ =>
        {
            reads++;
            return null;
        }, check => check.Length > 0 ? Limitation : null);

        Assert.Contains(Limitation, message, StringComparison.Ordinal);
        Assert.Equal(0, reads);
    }

    // Any other failure of the read is the named refusal of its type, never a crash of the gate. Reverting the catch-all
    // (GateNuGetConfig.cs) lets the exception out of the check, so the row fails.
    [Fact]
    public async Task AnyOtherFailureOfTheStatRead_IsTheNamedRefusalOfItsTypeAsync()
    {
        string message = await RefusalWithSeamsAsync(_ => throw new InvalidOperationException("the wording of the exception is not the check's"), hostLimitationRead: null);

        Assert.Contains("the read failed with InvalidOperationException", message, StringComparison.Ordinal);
        Assert.DoesNotContain("the wording of the exception", message, StringComparison.Ordinal);
    }

    // ---- the probe chain walks the resolved roots (#1064) ----

    // A cache root SPELLED outside the home that RESOLVES inside it is a directory of the chain. Reverting the resolve-before-
    // walk (GateNuGetConfig.cs, back to the raw-spelling prefix test) makes the chain empty for both
    // spellings, so both rows fail.
    [Fact]
    public void ACacheRootSpelledOutsideTheHomeThroughALink_IsOnTheChainOfTheHome()
    {
        string home = ScratchDirectory("m1-link-home", Mode0755);
        string real = Path.Combine(home, "real-cache");
        _ = Directory.CreateDirectory(Path.Combine(real, "sy11a-lint"));
        string outside = ScratchDirectory("m1-link-outside", Mode0755);
        string link = Path.Combine(outside, "link");
        _ = Directory.CreateSymbolicLink(link, real);

        AssertOnTheChain(home, link, real);
    }

    [Fact]
    public void ACacheRootSpelledOutsideTheHomeThroughDotDot_IsOnTheChainOfTheHome()
    {
        string home = ScratchDirectory("m1-dots-home", Mode0755);
        string real = Path.Combine(home, "real-cache");
        _ = Directory.CreateDirectory(Path.Combine(real, "sy11a-lint"));
        string outside = ScratchDirectory("m1-dots-outside", Mode0755);
        string spelled = Path.Combine(outside, "..", "m1-dots-home", "real-cache");

        AssertOnTheChain(home, spelled, real);
    }

    private static void AssertOnTheChain(string home, string spelledCache, string real)
    {
        using EnvironmentScope scope = new(("XDG_CACHE_HOME", spelledCache), ("XDG_RUNTIME_DIR", null));
        Assert.False(spelledCache.StartsWith(home, StringComparison.Ordinal), "the spelling must stand outside the home");

        (IReadOnlyList<string> chain, string? refusal) = GateNuGetConfig.ProbeChainUnder(home);

        Assert.Null(refusal);
        Assert.NotEmpty(chain);
        Assert.Contains(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(Path.Combine(real, "sy11a-lint")), StringComparison.Ordinal));
        Assert.Contains(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(real), StringComparison.Ordinal));
        Assert.DoesNotContain(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(home), StringComparison.Ordinal));
    }

    // A home reached THROUGH a link: the chain is walked under the resolved home, so the cache root that stands in the real
    // directory is on the chain. Reverting the home resolve (GateNuGetConfig.cs, the use of `resolvedHome`,
    // back to the spelled home) tests the resolved base root against the link's spelling, so the chain is empty and the row fails.
    [Fact]
    public void AHomeReachedThroughALink_IsResolvedAndTheCacheRootInItIsOnTheChain()
    {
        string realHome = ScratchDirectory("m1-linked-real-home", Mode0755);
        string cache = Path.Combine(realHome, "cache");
        _ = Directory.CreateDirectory(Path.Combine(cache, "sy11a-lint"));
        string outside = ScratchDirectory("m1-linked-outside", Mode0755);
        string linkedHome = Path.Combine(outside, "home-link");
        _ = Directory.CreateSymbolicLink(linkedHome, realHome);

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", cache), ("XDG_RUNTIME_DIR", null));

        (IReadOnlyList<string> chain, string? refusal) = GateNuGetConfig.ProbeChainUnder(linkedHome);

        Assert.Null(refusal);
        Assert.Contains(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(Path.Combine(cache, "sy11a-lint")), StringComparison.Ordinal));
        Assert.Contains(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(cache), StringComparison.Ordinal));
        Assert.DoesNotContain(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(realHome), StringComparison.Ordinal));
    }

    // ---- the unresolvable paths of the chain (#1064): a link cycle cannot be resolved ----

    // A link that points back at itself through a second one: nothing resolves below it.
    private string LinkCycle(string name)
    {
        string directory = ScratchDirectory(name, Mode0755);
        string first = Path.Combine(directory, "first");
        string second = Path.Combine(directory, "second");
        _ = Directory.CreateSymbolicLink(first, second);
        _ = Directory.CreateSymbolicLink(second, first);
        return first;
    }

    // An unresolvable home is the refusal, with an empty chain: the gate does not know where its chain stands. Reverting the
    // null check of the home resolve (GateNuGetConfig.cs) lets the walk go on with no home, so there is no refusal and
    // the row fails.
    [Fact]
    public void AnUnresolvableHome_IsTheRefusalAndTheChainIsEmpty()
    {
        string cache = ScratchDirectory("m2-home-cache", Mode0755);
        string home = LinkCycle("m2-home-cycle");

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", cache), ("XDG_RUNTIME_DIR", null));

        (IReadOnlyList<string> chain, string? refusal) = GateNuGetConfig.ProbeChainUnder(home);

        Assert.NotNull(refusal);
        Assert.Contains("the user's home", refusal, StringComparison.Ordinal);
        Assert.Contains("cannot be resolved", refusal, StringComparison.Ordinal);
        Assert.Empty(chain);
    }

    // An unresolvable cache root is the refusal too: it is the base root the gate needs. Reverting the refusal for a base root
    // that is not optional (GateNuGetConfig.cs, the `return` back to skipping every unresolvable candidate)
    // answers an empty chain with no refusal, so the row fails.
    [Fact]
    public void AnUnresolvableCacheRoot_IsTheRefusalAndTheChainIsEmpty()
    {
        string home = ScratchDirectory("m2-cache-home", Mode0755);
        string cycle = LinkCycle("m2-cache-cycle");

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", cycle), ("XDG_RUNTIME_DIR", null));

        (IReadOnlyList<string> chain, string? refusal) = GateNuGetConfig.ProbeChainUnder(home);

        Assert.NotNull(refusal);
        Assert.Contains("the private base root", refusal, StringComparison.Ordinal);
        Assert.Contains("cannot be resolved", refusal, StringComparison.Ordinal);
        Assert.Empty(chain);
    }

    // An unresolvable RUNTIME root is skipped, not refused: it is only the fallback. The runtime directory exists, and the gate's
    // base root below it is a link cycle. Reverting the skip (GateNuGetConfig.cs, the `continue` back to the
    // refusal for every candidate) refuses the run for a candidate it can do without, so the row fails.
    [Fact]
    public void AnUnresolvableRuntimeRoot_IsSkippedAndTheCacheRootStillStandsOnTheChain()
    {
        string home = ScratchDirectory("m2-runtime-home", Mode0755);
        string cache = Path.Combine(home, "cache");
        _ = Directory.CreateDirectory(Path.Combine(cache, "sy11a-lint"));
        string runtime = ScratchDirectory("m2-runtime-dir", Mode0755);
        string baseRoot = Path.Combine(runtime, "sy11a-lint");
        _ = Directory.CreateSymbolicLink(baseRoot, Path.Combine(runtime, "other"));
        _ = Directory.CreateSymbolicLink(Path.Combine(runtime, "other"), baseRoot);
        Assert.Null(PathHelper.ResolveFinal(baseRoot));

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", cache), ("XDG_RUNTIME_DIR", runtime));

        (IReadOnlyList<string> chain, string? refusal) = GateNuGetConfig.ProbeChainUnder(home);

        Assert.Null(refusal);
        Assert.Contains(chain, directory => string.Equals(directory, PathHelper.ResolveFinal(Path.Combine(cache, "sy11a-lint")), StringComparison.Ordinal));
    }

    // ---- the private root inside the repository ----

    [Fact]
    public async Task CacheRootInsideTheRepository_IsRefusedAsAPrivateRootInTheRepositoryAsync()
    {
        string inside = Path.Combine(_packages.Repo.Root, ".cache");
        _ = Directory.CreateDirectory(inside);

        string message = await RefusalAsync(("XDG_CACHE_HOME", inside));

        Assert.Contains("is inside the repository", message, StringComparison.Ordinal);
        Assert.Contains("XDG_CACHE_HOME", message, StringComparison.Ordinal);
    }

    // ---- the probe takes no run-tree fallback, and the ownership walk goes above the run tree (#1064, delta 7) ----

    private const UnixFileMode Mode0700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // M1: a cache chain that refuses, with no runtime directory, refuses the PROBE. The resolve is given a perfectly good run
    // tree of its own (private, below the sticky /tmp), and the probe must not stand in it: the refusal of the cache chain
    // reaches the probe as it is and the run tree is left empty. Handing the run tree to the probe again
    // (the probe's `CreatePrivateRoot` call in `TrustRoots`, `runTempRoot: null` back to the run's tree) lets the fallback answer, the resolve does not throw, and
    // the row fails.
    [Fact]
    public async Task ARefusedCacheChainWithNoRuntimeDirectory_RefusesTheProbeAndTheRunTreeIsNotUsedAsync()
    {
        string open = ScratchDirectory("m1-probe-open", Mode0777);
        string runTree = ScratchDirectory("m1-probe-run", Mode0700);
        string repository = _packages.Repo.Root;

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", open), ("NUGET_PACKAGES", null), ("XDG_RUNTIME_DIR", null));
        TrustFailureException failure = await Assert.ThrowsAsync<TrustFailureException>(
            async () => await TrustRoots.ResolveAsync(repository, repository, runTree, TestContext.Current.CancellationToken));

        Assert.Contains("the gate could not own a private directory for the dotnet nuget locals probe", failure.Message, StringComparison.Ordinal);
        Assert.Contains($"{open} is writable by every account", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(runTree));
    }

    // m1: a directory ABOVE the run tree that every account can write to is accepted only in the shape of a host's temp
    // directory. The cache chain is refused (a world-writable cache root, no runtime directory), so the private root falls back
    // to the run tree; the run tree itself is private.
    //
    // Sticky, writable by all, owned by the gate's user: accepted, the private root stands in the run tree. Reverting the
    // relaxed rule above the boundary (`GateNuGetConfig`, `stickyAllowed: aboveBoundary` back to false) refuses it.
    [Fact]
    public void AStickyWritableAncestorAboveTheRunTreeOwnedByTheGateUser_IsAcceptedAndThePrivateRootStandsInTheRunTree()
    {
        string open = ScratchDirectory("m1-sticky-open", Mode0777);
        string above = ScratchDirectory("m1-sticky-above", Mode0777 | UnixFileMode.StickyBit);
        string runTree = Path.Combine(above, "run");
        _ = Directory.CreateDirectory(runTree, Mode0700);

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", open), ("XDG_RUNTIME_DIR", null));
        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot("m1-sticky", _packages.Repo.Root, runTree);

        Assert.Null(refusal);
        Assert.NotNull(root);
        Assert.StartsWith(PathHelper.ResolveFinal(runTree) + "/", root, StringComparison.Ordinal);
    }

    // The same ancestor WITHOUT the sticky bit is refused, and the message names it: any account could rename the run tree
    // under the check. Dropping the sticky condition (GateNuGetConfig.cs, accepting any writable ancestor above the
    // boundary) accepts it, and the row fails.
    //
    // CreatePrivateRoot keeps the FIRST refusal (`failure ??= refusal`): a world-writable cache root would be the refusal
    // returned, and the run tree's chain would never be the one named. So the cache candidate is absent here: XDG_CACHE_HOME
    // is unset and HOME is a relative path, the cache root (HOME/.cache) is not rooted and is skipped (PrivateBaseRoots), and
    // no runtime directory is given. The run tree is then the only candidate and its refusal is the answer.
    [Fact]
    public void ANonStickyWritableAncestorAboveTheRunTree_IsRefusedAndNamed()
    {
        string above = ScratchDirectory("m1-plain-above", Mode0777);
        string runTree = Path.Combine(above, "run");
        _ = Directory.CreateDirectory(runTree, Mode0700);

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", null), ("HOME", "relative-home"), ("XDG_RUNTIME_DIR", null));
        (string? root, string? refusal) = GateNuGetConfig.CreatePrivateRoot("m1-plain", _packages.Repo.Root, runTree);

        Assert.Null(root);
        Assert.NotNull(refusal);
        Assert.Contains($"{above} is writable by every account", refusal, StringComparison.Ordinal);
    }

    // A sticky writable ancestor that ANOTHER account owns is refused as well: the sticky bit alone is not the shape, the gate
    // user or root must own it. A chown is root's, so the stat seam answers a foreign owner for that one directory. Dropping
    // the owner check (GateNuGetConfig.cs) accepts it, and the row fails. As in the row above, the cache candidate is
    // absent (XDG_CACHE_HOME unset, HOME relative, so the cache root is skipped) because the first refusal is the one kept:
    // the refusal named is the run tree's chain, at the ancestor above the run tree.
    [Fact]
    public void AStickyWritableAncestorAboveTheRunTreeOwnedByAnotherAccount_IsRefusedAndNamesTheOwner()
    {
        string above = ScratchDirectory("m1-foreign-above", Mode0777 | UnixFileMode.StickyBit);
        string runTree = Path.Combine(above, "run");
        _ = Directory.CreateDirectory(runTree, Mode0700);
        string resolvedAbove = PathHelper.ResolveFinal(above)!;

        using EnvironmentScope scope = new(("XDG_CACHE_HOME", null), ("HOME", "relative-home"), ("XDG_RUNTIME_DIR", null));
        GateNuGetConfig.StatRead = path => string.Equals(path, resolvedAbove, StringComparison.Ordinal)
            ? (65534u, 65534u, (uint)Mode0777 | 0x200u)
            : UnixStat.TryStatWithGroup(path);
        string? refusal;
        try
        {
            (_, refusal) = GateNuGetConfig.CreatePrivateRoot("m1-foreign", _packages.Repo.Root, runTree);
        }
        finally
        {
            GateNuGetConfig.StatRead = null;
        }

        Assert.NotNull(refusal);
        Assert.Contains($"{resolvedAbove} is owned by the account 65534", refusal, StringComparison.Ordinal);
    }

    // ---- a suppressed result beside an analyzer the gate could not judge ----

    // The decision does not honour the suppression (NoVerdict is a refusal), and the rendering is the neutral "not judged"
    // line: the analyzer is not called untrusted. A trusted-signature control shows the suppression is honoured otherwise.
    [Fact]
    public void ASuppressedAllowlistedResultBesideANoVerdictAnalyzer_IsRefusedAndRenderedAsNotJudged()
    {
        using TestRepo repo = new() { Catalog = TestRepo.CatalogOf(("IDE0058", "error")) };
        string file = repo.WriteSource("src/A.cs", "class A { }");
        string meziantou = Path.Combine(repo.PackagesRoot, "meziantou.analyzer", PackageLocation.MeziantouAnalyzerVersion, "analyzers", "dotnet", "roslyn4.7", "cs", "Meziantou.Analyzer.dll");
        string foreign = Path.Combine(repo.PackagesRoot, "other.package", "1.0.0", "analyzers", "dotnet", "cs", "Foreign.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
        File.WriteAllText(foreign, "x");
        string resolved = PathHelper.ResolveFinal(foreign)!;
        PackageSignatureTrust.Cache cache = new(repo.Trust);
        cache.RecordNoVerdict(new PackageSignatureTrust.Candidate("other.package", "1.0.0", resolved, "analyzers/dotnet/cs/Foreign.dll"),
            "the signature verification could not run");
        repo.SignatureTrust = cache;
        _ = repo.AddWith("App", "net10.0", p => p with { Analyzers = [meziantou, foreign] },
            new Diag("IDE0058", "warning", file, 3, 5, Suppressions: [DiagSuppression.Suppressor("MAS0003")]));

        string? message = repo.BuildSuppressRefusal();

        CheckState state = new(repo.Root, repo.Trust, SelfPolicy: false, TrackedFiles.Unavailable, cache);
        Assert.Equal(SuppressorAllowlist.AllowlistResult.NoVerdict,
            SuppressorAllowlist.GetRefusalReason(state, repo.Projects[0], "MAS0003", "IDE0058", out _));
        Assert.False(SuppressorAllowlist.IsAllowed(state, repo.Projects[0], "MAS0003", "IDE0058"));
        Assert.Equal("IDE0058 is suppressed by DiagnosticSuppressor MAS0003; exemption refused: not judged: the signature verification could not run, see SY-TRUST", message);
        Assert.DoesNotContain("untrusted", message, StringComparison.Ordinal);
    }
}
