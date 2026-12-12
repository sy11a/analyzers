using System.Net.Sockets;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The restore sandbox's $HOME plan (decision 0009 as amended 2026-10-28, #962): the real $HOME is bound read-only in the
/// restore sandbox, always, and a path whose state is absent or partial gets a per-run throwaway bind under the run
/// directory, seeded by copy of whatever real state the path holds; a warm path gets no bind at all - except the warm
/// HTTP cache, which since R2' (#1033) gets a per-run private view with NO copy in either shape: the OVERLAY of the real
/// cache (the read-only lower layer, the restore's writes going to an invisible tmpfs upper layer) when the resolved bwrap
/// carries --overlay-src (>= 0.11.0) and the mount passes its setup probe, else an EMPTY, unseeded throwaway at the same
/// path. The tests point the process HOME at a fixture home they build, so the plan runs against a known state - the
/// environment is process-wide, so the class runs alone. Every failure of the preparation is the BuildSandboxException the
/// sandbox stage maps to SY-SANDBOX, exit 2: never a writable real directory and never a dropped read-only $HOME bind.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed partial class RestoreHomeBindsTests : IDisposable
{
    public const string SerialName = "Restore home binds (process environment)";

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class RestoreHomeSerial;

    // The #1415 throwaway-spelling wording (shared with RestoreHomeRecheckTests).
    internal const string ThrowawayRootWhat = "the restore's throwaway root";

    internal const string ThrowawayRootUse = "the restore sandbox never binds the throwaway root itself, but it binds every throwaway under it writable by a spelling through it in every sandbox of the plan";

    internal const string ThrowawaySourceUse = "the restore sandbox binds the throwaway writable by that spelling in every sandbox of the plan";

    internal const string PlanTimeRemedy = "at plan time a link lies on the run's temp root as the caller spelled it, or was planted under it while the plan was made; set TMPDIR to a directory the restore sandbox closes, under /tmp or the read-only $HOME, reached without links (#1415)";

    internal const string RecheckRemedy = "the gate's own run tree holds no link, so one there was planted; set TMPDIR to a directory the restore sandbox closes, under /tmp or the read-only $HOME (#1415)";

    // The three paths of the amendment, relative to $HOME.
    private const string Dotnet = ".dotnet";

    private const string Nuget = ".nuget";

    private const string HttpCache = ".local/share/NuGet";

    // The name the CLI gives its first-use marker file; any one of them says the first-use writes are done.
    private const string Sentinel = "10.0.106.dotnetFirstUseSentinel";

    private readonly string _root;

    private readonly string _home;

    private readonly string _runDirectory;

    private readonly string _packages;

    private readonly string _repository;

    public RestoreHomeBindsTests()
    {
        _root = ShortRoot();
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _runDirectory = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        _packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        _repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
    }

    public void Dispose()
    {
        RestoreMode(_home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    // The warm state of a path, per the lab of 2026-10-28: the CLI's first-use marker, the user NuGet.Config together with
    // the packages folder, and the HTTP cache.
    private void WarmDotnet() => WriteFile(Path.Combine(_home, Dotnet, Sentinel), "sentinel");

    private void WarmNuget() => WriteFile(Path.Combine(_home, Nuget, "NuGet", "NuGet.Config"), "<configuration />");

    private void WarmHttpCache() => _ = Directory.CreateDirectory(Path.Combine(_home, HttpCache, "http-cache"));

    private void WarmAll()
    {
        WarmDotnet();
        WarmNuget();
        WarmHttpCache();
    }

    [Fact]
    public void AWarmHome_BindsNothing()
    {
        RequireLinux();
        WarmAll();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal(_home, home.Home);
        Assert.Empty(home.ThrowawayBinds);
    }

    [Fact]
    public void AMissingDotnetState_BindsOnlyTheDotnetThrowaway()
    {
        RequireLinux();
        WarmNuget();
        WarmHttpCache();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal([Dotnet], RelativePaths(home));
    }

    [Fact]
    public void AMissingUserNuGetConfig_BindsOnlyTheNuGetThrowaway()
    {
        RequireLinux();
        WarmDotnet();
        WarmHttpCache();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal([Nuget], RelativePaths(home));
    }

    // The partial state of the amendment: the user NuGet.Config is there, the packages folder is not, so the path is not warm.
    [Fact]
    public void AMissingPackagesFolder_BindsOnlyTheNuGetThrowaway()
    {
        RequireLinux();
        WarmDotnet();
        WarmHttpCache();
        WarmNuget();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        Assert.Equal([Nuget], RelativePaths(home));
    }

    [Fact]
    public void AMissingHttpCache_BindsOnlyTheHttpCacheThrowaway()
    {
        RequireLinux();
        WarmDotnet();
        WarmNuget();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal([HttpCache], RelativePaths(home));
    }

    [Fact]
    public void AColdHome_BindsAllThreeThrowawaysInTheDecisionsOrder()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal([Dotnet, Nuget, HttpCache], RelativePaths(home));
    }

    // Every throwaway's source lives under the run directory, and its destination is the real $HOME path it covers.
    [Fact]
    public void EveryThrowawayLivesUnderTheRunDirectoryAndCoversTheRealHomePath()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        foreach (ThrowawayBind bind in home.ThrowawayBinds)
        {
            Assert.StartsWith(_runDirectory + Path.DirectorySeparatorChar, bind.Source, StringComparison.Ordinal);
            Assert.StartsWith(_home + Path.DirectorySeparatorChar, bind.Destination, StringComparison.Ordinal);
            Assert.True(Directory.Exists(bind.Source), "the throwaway directory was not created: " + bind.Source);
        }
    }

    // Freshness (#962, the Opus final round): the throwaway tree is created once per run and dies with it. A tree that
    // already sits under the run's temp root is refused, fail closed, naming the path - the seed's regular-file copy
    // would follow the links such a tree could hold, and the seed's own find classifies the tree it walks, not one
    // that was swapped underneath it. The tree is never seeded over and never deleted as a "reset".
    [Fact]
    public void AThrowawayRootThatAlreadyExists_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string throwawayRoot = Directory.CreateDirectory(Path.Combine(_runDirectory, "restore-home")).FullName;
        File.WriteAllText(Path.Combine(throwawayRoot, "planted.txt"), "planted");
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(throwawayRoot, exception.Message, StringComparison.Ordinal);
        Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
        Assert.Equal("planted", File.ReadAllText(Path.Combine(throwawayRoot, "planted.txt")));
        Assert.False(Directory.Exists(Path.Combine(_home, Dotnet)), "the refused plan created a mount point in the real $HOME.");
    }

    // The same refusal for the SECOND Prepare of one run: the first one made the tree, and the second one must not
    // seed over it.
    [Fact]
    public void ASecondPrepareOverTheSameTempRoot_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));
        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);
        string throwawayRoot = Path.Combine(_runDirectory, "restore-home");
        Assert.NotNull(home.ThrowawayRoot);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(throwawayRoot, exception.Message, StringComparison.Ordinal);
        Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
    }

    // The sharpest form of the same rule: a socket named like a first-use sentinel is not decision-named state
    // either - the seed copies the REGULAR sentinel files only - and the warmth test counts every entry of the path
    // that is not a directory, so the path looks warm, gets no throwaway and is never seeded. The run goes on.
    [Fact]
    public void ASocketNamedLikeAFirstUseSentinel_DoesNotRefuseTheRun()
    {
        RequireLinux();
        string state = Directory.CreateDirectory(Path.Combine(_home, Dotnet)).FullName;
        using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(state, "10.0.113.dotnetFirstUseSentinel")));
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal(2, home.ThrowawayBinds.Count);
    }

    // The seed: the copied real state, a file's bytes.
    [Fact]
    public void TheSeedOfAPartialNuGetHome_HoldsTheCopiedConfigBytes()
    {
        RequireLinux();
        WarmDotnet();
        WarmHttpCache();
        WarmNuget();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        ThrowawayBind bind = Assert.Single(home.ThrowawayBinds);
        Assert.Equal("<configuration />", File.ReadAllText(Path.Combine(bind.Source, "NuGet", "NuGet.Config")));
    }

    // The seed (m-7, #962 review): it holds ONLY the decision-named state - the user NuGet.Config - and never a whole
    // tree. The rest of the real .nuget is not copied: the copy does not walk the tree at all, so a directory link is
    // never followed (following links cannot be both faithful and terminable) and the copy terminates.
    [Fact]
    public void TheSeedHoldsOnlyTheDecisionNamedStateAndTheCopyTerminates()
    {
        RequireLinux();
        WarmDotnet();
        WarmHttpCache();
        WarmNuget();
        string target = Directory.CreateDirectory(Path.Combine(_root, "link-target")).FullName;
        WriteFile(Path.Combine(target, "inside.txt"), "inside");
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, Nuget, "packages"), target);
        WriteFile(Path.Combine(_home, Nuget, "stray.txt"), "stray");
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        ThrowawayBind bind = NuGetThrowaway(home);
        Assert.Equal("<configuration />", File.ReadAllText(Path.Combine(bind.Source, "NuGet", "NuGet.Config")));
        Assert.Equal(["NuGet"], SeededEntries(bind));
        Assert.False(Directory.Exists(Path.Combine(bind.Source, "packages")), "the seed followed the directory link.");
        Assert.DoesNotContain(
            Directory.GetFileSystemEntries(bind.Source, "*", SearchOption.AllDirectories),
            entry => entry.EndsWith("inside.txt", StringComparison.Ordinal) || entry.EndsWith("stray.txt", StringComparison.Ordinal));
    }

    // M-4 (#962 review): the seed opens REGULAR files only. A link to a FIFO is skipped, never opened: opening it
    // would block the gate on the host peer, and the entry is not decision-named state either.
    [Fact]
    public void ALinkToAFifoInTheSeed_IsSkippedUnopened()
    {
        RequireLinux();
        string pipe = Path.Combine(_root, "pipe");
        MakeFifo(pipe);
        LinkTheUserNuGetConfig(pipe);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        ThrowawayBind bind = NuGetThrowaway(home);
        Assert.Empty(Directory.GetFileSystemEntries(bind.Source));
    }

    // The same for a link to a device: copying it would fill the run directory's disk, so it is skipped unopened.
    [Fact]
    public void ALinkToADeviceInTheSeed_IsSkippedUnopened()
    {
        RequireLinux();
        LinkTheUserNuGetConfig("/dev/zero");
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        ThrowawayBind bind = NuGetThrowaway(home);
        Assert.Empty(Directory.GetFileSystemEntries(bind.Source));
    }

    // M-4: a link through to a REGULAR target is copied as the bytes it points at - the state as the CLI reads it -
    // and never as the link itself.
    [Fact]
    public void ALinkToARegularFileInTheSeed_CopiesTheBytesOfItsTarget()
    {
        RequireLinux();
        string target = Path.Combine(_root, "config-target");
        File.WriteAllText(target, "<configuration />");
        LinkTheUserNuGetConfig(target);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        ThrowawayBind bind = NuGetThrowaway(home);
        Assert.Equal("<configuration />", File.ReadAllText(Path.Combine(bind.Source, "NuGet", "NuGet.Config")));
    }

    // The seed of a cold path holds nothing: there was no real state to copy.
    [Fact]
    public void TheSeedOfAColdHome_HoldsNothing()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal(3, home.ThrowawayBinds.Count);
        foreach (ThrowawayBind bind in home.ThrowawayBinds)
        {
            Assert.Empty(Directory.GetFileSystemEntries(bind.Source));
        }
    }

    // The mount point of a path the real $HOME lacks is created EMPTY: bwrap cannot create it inside the read-only $HOME
    // bind, and an empty directory executes nothing and reaches no PATH by itself.
    [Fact]
    public void TheMountPointOfAColdPath_IsCreatedEmptyInTheRealHome()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        foreach (ThrowawayBind bind in home.ThrowawayBinds)
        {
            Assert.True(Directory.Exists(bind.Destination), "the mount point was not created: " + bind.Destination);
            Assert.Empty(Directory.GetFileSystemEntries(bind.Destination));
        }
    }

    [Fact]
    public void AnUnsetHome_FailsClosed()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", null));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains("$HOME is not set", exception.Message, StringComparison.Ordinal);
        Assert.Contains("#962", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARelativeHome_FailsClosed()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", Path.Combine("relative", "home")));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains("not an absolute path", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingHome_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string missing = Path.Combine(_root, "no-such-home");
        using EnvironmentScope scope = new(("HOME", missing));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
        Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
    }

    // A link on a component below $HOME would land the throwaway mount outside $HOME, over state the gate never chose.
    [Fact]
    public void ALinkBelowTheHome_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "link-target")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, Dotnet), target);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(Path.Combine(_home, Dotnet), exception.Message, StringComparison.Ordinal);
        Assert.Contains("link", exception.Message, StringComparison.Ordinal);
    }

    // A socket in a DECISION-NAMED seed source - the Migrations tree of the $HOME path, which the seed copies - is
    // carried into the writable layer the restore sees, so the run refuses it, fail closed, with the source named.
    [Fact]
    public void AUnixSocketInADecisionNamedSeedSource_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string migrations = Directory.CreateDirectory(Path.Combine(_home, ".local", "share", "NuGet", "Migrations")).FullName;
        using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(migrations, "peer.sock")));
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(migrations, exception.Message, StringComparison.Ordinal);
        Assert.Contains("Unix socket", exception.Message, StringComparison.Ordinal);
    }

    // A FIFO is a host channel like a socket, and copying one would block the gate on the host peer. In a
    // decision-named seed source it is refused the same way.
    [Fact]
    public void AFifoInADecisionNamedSeedSource_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string migrations = Directory.CreateDirectory(Path.Combine(_home, ".local", "share", "NuGet", "Migrations")).FullName;
        MakeFifo(Path.Combine(migrations, "pipe"));
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(migrations, exception.Message, StringComparison.Ordinal);
        Assert.Contains("FIFO", exception.Message, StringComparison.Ordinal);
    }

    // The narrowed type walk (#962, the Opus final round): the walk scans the DECISION-NAMED seed sources - the
    // entries the seed may copy - and not the whole real tree. A socket in the $HOME path's own tree, where the
    // seed copies nothing, no longer refuses the run: the seed never reads it, so it never lands in the writable
    // layer the restore sees.
    [Fact]
    public void AUnixSocketOutsideTheDecisionNamedSeedSources_DoesNotRefuseTheRun()
    {
        RequireLinux();
        string state = Directory.CreateDirectory(Path.Combine(_home, Dotnet)).FullName;
        using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(state, "peer.sock")));
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Equal(3, home.ThrowawayBinds.Count);
    }

    // The same for a FIFO, in the big real packages tree the seed never reads: the run goes on.
    [Fact]
    public void AFifoOutsideTheDecisionNamedSeedSources_DoesNotRefuseTheRun()
    {
        RequireLinux();
        string packages = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages")).FullName;
        MakeFifo(Path.Combine(packages, "pipe"));
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

        Assert.Equal(3, home.ThrowawayBinds.Count);
    }

    // A mount point that cannot be created fails closed: the gate never falls back to a writable real directory.
    [Fact]
    public void AMountPointThatCannotBeCreated_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        RestoreMode(_home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(Path.Combine(_home, Dotnet), exception.Message, StringComparison.Ordinal);
        Assert.Contains("cannot be created or seeded", exception.Message, StringComparison.Ordinal);
    }

    // A seed source that cannot be read fails closed, the same way. Since m-7 the seed opens only the decision-named
    // files, so the file that cannot be read is the user NuGet.Config - the one file the seed copies.
    [Fact]
    public void ASeedSourceThatCannotBeRead_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string config = Path.Combine(_home, Nuget, "NuGet", "NuGet.Config");
        WriteFile(config, "<configuration />");
        RestoreMode(config, UnixFileMode.None);
        try
        {
            using EnvironmentScope scope = new(("HOME", _home));

            BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
                () => RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory));

            Assert.Contains(Path.Combine(_home, Nuget), exception.Message, StringComparison.Ordinal);
            Assert.Contains(config, exception.Message, StringComparison.Ordinal);
            Assert.Contains("cannot be created or seeded", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            RestoreMode(config, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // A state the seed does NOT name is not opened at all: an unreadable file beside the decision-named state is
    // neither copied nor an error - the seed never looks at it.
    [Fact]
    public void ASeedSourceThatIsNotDecisionNamed_IsNeitherCopiedNorAnError()
    {
        RequireLinux();
        WarmNuget();
        string unreadable = Path.Combine(_home, Nuget, "state.txt");
        File.WriteAllText(unreadable, "state");
        RestoreMode(unreadable, UnixFileMode.None);
        try
        {
            using EnvironmentScope scope = new(("HOME", _home));

            RestoreHome home = RestoreHomeBinds.Prepare(Request(packagesRoot: Path.Combine(_root, "no-packages")), _runDirectory);

            ThrowawayBind bind = NuGetThrowaway(home);
            Assert.Equal(["NuGet"], SeededEntries(bind));
        }
        finally
        {
            RestoreMode(unreadable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // m-5 (#962 review): the warmth test reads the host's real state and can fail with the file system's own
    // exceptions. That is the plan's BuildSandboxException (SY-SANDBOX, the path named), never a raw crash out of the
    // stage.
    [Fact]
    public void AnUnreadableStateDirectory_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string state = Directory.CreateDirectory(Path.Combine(_home, Dotnet)).FullName;
        RestoreMode(state, UnixFileMode.UserExecute);
        try
        {
            using EnvironmentScope scope = new(("HOME", _home));

            BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
                () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

            Assert.Contains(state, exception.Message, StringComparison.Ordinal);
            Assert.Contains("cannot be tested for warmth", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            RestoreMode(state, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // M-2 (#962 review): a $HOME that is itself a LINK fails closed. The read-only law would protect the link path
    // only, while the restore writes the target's spelling through the --dev-bind / /.
    [Fact]
    public void ALinkedHome_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "home-target")).FullName;
        string link = Path.Combine(_root, "home-link");
        _ = Directory.CreateSymbolicLink(link, target);
        using EnvironmentScope scope = new(("HOME", link));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(link, exception.Message, StringComparison.Ordinal);
        Assert.Contains("is a link", exception.Message, StringComparison.Ordinal);
    }

    // #1043: a HOME that is a file system root cannot be made read-only without making the whole tree read-only.
    [Fact]
    public void AHomeThatIsTheFileSystemRoot_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", "/"));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains("is a file system root", exception.Message, StringComparison.Ordinal);
    }

    // M-2: a WARM path that is a link fails closed too: a ro-bind does not follow symlinks, so a warm ~/.dotnet that
    // is a link would pass its presence test and leave every restore write landing on the link's target.
    [Fact]
    public void AWarmPathThatIsALink_FailsClosedAndNamesThePath()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "dotnet-target")).FullName;
        WriteFile(Path.Combine(target, Sentinel), "sentinel");
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, Dotnet), target);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(), _runDirectory));

        Assert.Contains(Path.Combine(_home, Dotnet), exception.Message, StringComparison.Ordinal);
        Assert.Contains("link", exception.Message, StringComparison.Ordinal);
    }

    // ---- #1033, R1-R3: the guards of the configured writable home root (the packages root, the one candidate) ----

    // The happy path, the local-ci shape: a policy feed's packages directory under $HOME, outside every refused and skipped
    // shape, gets exactly one writable root, at its own path.
    [Fact]
    public void AConfiguredPackagesRootUnderTheHome_GetsExactlyOneWritableRootAtItsOwnPath()
    {
        RequireLinux();
        string feed = Path.Combine(_home, "ci", "feed-packages");
        _ = Directory.CreateDirectory(feed);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(feed), _runDirectory);

        Assert.Equal([feed], home.WritableHomeRoots);
    }

    // A missing mount point is created EMPTY in the real $HOME (bwrap cannot create it inside the read-only bind).
    [Fact]
    public void AMissingConfiguredPackagesRoot_IsCreatedEmptyAndKeptWritable()
    {
        RequireLinux();
        string feed = Path.Combine(_home, "ci", "not-yet", "packages");
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(feed), _runDirectory);

        Assert.Equal([feed], home.WritableHomeRoots);
        Assert.Empty(Directory.GetFileSystemEntries(feed));
    }

    // The common configured root outside the home keeps today's behaviour: no writable home root, no refusal.
    [Fact]
    public void APackagesRootOutsideTheHome_GetsNoWritableHomeRoot()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // A root equal to $HOME is not a writable home root (the read-only $HOME bind stays whole): skipped, never bound.
    [Fact]
    public void APackagesRootEqualToTheHome_GetsNoWritableHomeRoot()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(_home), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // The skips: a root covered by the throwaway machinery gets no bind of its own and is not refused.
    [Theory]
    [InlineData(".nuget/packages")]
    [InlineData(".dotnet/packages")]
    [InlineData(".local/share/NuGet/packages")]
    public void APackagesRootUnderAThrowawayPath_GetsNoWritableHomeRoot(string relative)
    {
        RequireLinux();
        string packages = Path.Combine(_home, relative);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packages), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // #1072, the default layout: the packages root is the DEFAULT ~/.nuget/packages and the restored tool directory lives
    // inside it, so a read-only path of the plan lies under the candidate. The layout is the real one: a machine that has
    // installed packages holds the user NuGet.Config NuGet writes on first use beside the root, so ~/.nuget is WARM and
    // binds read-only whole - a COLD ~/.nuget throwaway would shadow the tool path and m-6's soundness check refuses
    // that shape (a different, pre-existing law). The candidate is strictly under the .nuget path, gets no writable bind
    // of its own and covers nothing - it is skipped BEFORE the read-only-path refusal (#1072), so the run is clean: no
    // writable home root, no refusal, and no throwaway over the warm .nuget.
    [Fact]
    public void ADefaultPackagesRootHoldingARestoredToolDirectory_IsSkippedAndNotRefused()
    {
        RequireLinux();
        string packages = Path.Combine(_home, ".nuget", "packages");
        string tool = Directory.CreateDirectory(Path.Combine(packages, "sy11a.tool", "1.0.0", "tools")).FullName;
        WarmNuget();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome? home = null;
        Exception? refusal = Record.Exception(() => home = RestoreHomeBinds.Prepare(Request(packages, netCoreRoot: tool), _runDirectory));

        Assert.Null(refusal);
        Assert.NotNull(home);
        Assert.Empty(home.WritableHomeRoots ?? []);
        Assert.Equal([Dotnet, HttpCache], RelativePaths(home));
    }

    [Fact]
    public void APackagesRootUnderTheRepository_GetsNoWritableHomeRoot()
    {
        RequireLinux();
        string repository = Directory.CreateDirectory(Path.Combine(_home, "work", "repo")).FullName;
        string packages = Path.Combine(repository, "packages");
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packages, repository), _runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    [Fact]
    public void APackagesRootUnderThePlansRunDirectory_GetsNoWritableHomeRoot()
    {
        RequireLinux();
        string runDirectory = Directory.CreateDirectory(Path.Combine(_home, "work", "build")).FullName;
        string packages = Path.Combine(runDirectory, "packages");
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packages), _runDirectory, runDirectory);

        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // R1's headline: TMPDIR is never a writable home root, whatever its state - a writable TMPDIR under $HOME would hold the
    // gate's own run tree.
    [Theory]
    [InlineData("missing")]
    [InlineData("existing")]
    [InlineData("holding-the-packages-root")]
    public void ATmpdirUnderTheHome_IsNeverAWritableHomeRoot(string state)
    {
        RequireLinux();
        string tmpdir = Path.Combine(_home, "tmp");
        string packages = _packages;
        if (state is not "missing")
        {
            _ = Directory.CreateDirectory(tmpdir);
        }

        if (state is "holding-the-packages-root")
        {
            packages = Directory.CreateDirectory(Path.Combine(tmpdir, "packages")).FullName;
        }

        using EnvironmentScope scope = new(("HOME", _home), ("TMPDIR", tmpdir));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(packages), _runDirectory);

        string[] roots = [.. home.WritableHomeRoots ?? []];
        Assert.DoesNotContain(tmpdir, roots, StringComparer.Ordinal);
        Assert.Equal(state is "holding-the-packages-root" ? [packages] : [], roots);
        Assert.Equal(state is not "missing", Directory.Exists(tmpdir));
    }

    // R3: a root equal to or containing one of the three throwaway paths would make that real tree writable.
    [Theory]
    [InlineData(".nuget", ".nuget")]
    [InlineData(".dotnet", ".dotnet")]
    [InlineData(".local/share/NuGet", ".local/share/NuGet")]
    [InlineData(".local/share", ".local/share/NuGet")]
    [InlineData(".local", ".local/share/NuGet")]
    public void APackagesRootOverAThrowawayPath_IsRefusedAndNamesBothPaths(string relative, string throwaway)
    {
        RequireLinux();
        string candidate = Path.Combine(_home, relative);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("is or contains the throwaway path " + Path.Combine(_home, throwaway), exception.Message, StringComparison.Ordinal);
    }

    // #1064: the gate's own probe chain - the private base root the nuget locals probe runs under and the cache root above
    // it. A writable root at (or over) one of them would let the restore plant a nuget.config that answers the next probe,
    // so the root is refused, and the message names the root and the chain directory. With XDG_CACHE_HOME unset the cache
    // root is ~/.cache, so the chain is ~/.cache/sy11a-lint and ~/.cache.
    [Theory]
    [InlineData(".cache")]
    [InlineData(".cache/sy11a-lint")]
    public void APackagesRootEqualToOrContainingTheProbeChain_IsRefusedAndNamesBothRoots(string relative)
    {
        RequireLinux();
        string candidate = Path.Combine(_home, relative);
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("is or contains " + Path.Combine(_home, ".cache", "sy11a-lint") + ", a directory of the gate's own probe chain", exception.Message, StringComparison.Ordinal);
    }

    // #1064, the other side of the refusal above: a packages root that is a SIBLING of the probe chain (~/.cache/pkgs stands
    // beside ~/.cache/sy11a-lint, under the cache root but neither on the chain nor over it) covers nothing of the chain, so
    // the run proceeds and the root is a writable home root of the plan. The refusal must not over-reach to the whole cache root.
    [Fact]
    public void APackagesRootBesideTheProbeChain_IsAcceptedAndTheRunProceeds()
    {
        RequireLinux();
        string sibling = Directory.CreateDirectory(Path.Combine(_home, ".cache", "pkgs")).FullName;
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(sibling), _runDirectory);

        Assert.Equal([sibling], [.. home.WritableHomeRoots ?? []]);
    }

    // #1064: the chain follows XDG_CACHE_HOME, as written (the cache root is taken as the environment spells it; only the
    // comparison resolves links). With the cache root at ~/private-cache the chain is ~/private-cache/sy11a-lint and
    // ~/private-cache, so a root over ~/private-cache is refused naming the chain directory, while the default ~/.cache is
    // no longer on the chain and a root over it is accepted.
    [Fact]
    public void ThePackagesRootOverTheCacheRootXdgCacheHomeNames_IsRefusedAndTheDefaultCacheRootIsNoLongerOnTheChain()
    {
        RequireLinux();
        string privateCache = Directory.CreateDirectory(Path.Combine(_home, "private-cache")).FullName;
        string defaultCache = Directory.CreateDirectory(Path.Combine(_home, ".cache")).FullName;
        using EnvironmentScope scope = new(("HOME", _home), ("XDG_CACHE_HOME", privateCache), ("XDG_RUNTIME_DIR", null));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(privateCache), _runDirectory));
        // The throwaway tree is created once per run directory, so the accepted call has a run directory of its own.
        string secondRun = Directory.CreateDirectory(Path.Combine(_root, "run-2")).FullName;
        RestoreHome home = RestoreHomeBinds.Prepare(Request(defaultCache), secondRun);

        Assert.Contains("is or contains " + Path.Combine(privateCache, "sy11a-lint") + ", a directory of the gate's own probe chain", exception.Message, StringComparison.Ordinal);
        Assert.Equal([defaultCache], [.. home.WritableHomeRoots ?? []]);
    }

    // R3's deny-list: a root equal to or under an executed-state directory. (A root CONTAINING one is only reachable through
    // ~/.local, which the throwaway refusal above names first - ~/.config and ~/.ssh are children of $HOME itself.)
    [Theory]
    [InlineData(".local/bin", ".local/bin")]
    [InlineData(".local/bin/tools", ".local/bin")]
    [InlineData(".local/share/systemd", ".local/share/systemd")]
    [InlineData(".local/share/systemd/user", ".local/share/systemd")]
    [InlineData(".config", ".config")]
    [InlineData(".config/nuget-cache", ".config")]
    [InlineData(".ssh", ".ssh")]
    [InlineData(".ssh/packages", ".ssh")]
    public void APackagesRootOnTheExecutedStateDenyList_IsRefusedAndNamesBothPaths(string relative, string denied)
    {
        RequireLinux();
        string candidate = Path.Combine(_home, relative);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("the executed-state directory " + Path.Combine(_home, denied), exception.Message, StringComparison.Ordinal);
    }

    // R1: a root containing the run's temp root. Finding 3 (delta review 2) moved this refusal FIRST, ahead of the
    // throwaway-state refusal whose root hangs under the temp root - so the message names the gate's own run tree, not
    // the throwaway root that would have shadowed it.
    [Fact]
    public void APackagesRootContainingTheTempRoot_IsRefusedAndNamesTheTempRoot()
    {
        RequireLinux();
        string wide = Directory.CreateDirectory(Path.Combine(_home, "tmp")).FullName;
        string tempRoot = Directory.CreateDirectory(Path.Combine(wide, "sy11a-lint-run")).FullName;
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(wide), tempRoot));

        Assert.Contains(wide, exception.Message, StringComparison.Ordinal);
        Assert.Contains("is or contains the run's temp root " + tempRoot, exception.Message, StringComparison.Ordinal);
        Assert.Contains("the gate's own run tree", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("#1379", exception.Message, StringComparison.Ordinal);
    }

    // #1379: Prepare refuses the placement with the message that starts with `expected`, before the throwaway tree exists
    // under the temp root it was handed.
    private void AssertPlacementRefused(BuildRequest request, string tempRoot, string expected)
    {
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => RestoreHomeBinds.Prepare(request, tempRoot));

        Assert.StartsWith(expected, exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(tempRoot, "restore-home")), "the throwaway tree was created under a refused temp root");
    }

    // #1379: a packages root OUTSIDE $HOME is bound writable by the restore plan as it stands, so one that contains the run's
    // temp root is refused before the throwaway tree is created under it.
    [Fact]
    public void APackagesRootOutsideTheHomeContainingTheTempRoot_IsRefusedBeforeTheThrowawayTreeExists()
    {
        RequireLinux();
        string tempRoot = Directory.CreateDirectory(Path.Combine(_packages, "sy11a-lint-run")).FullName;

        AssertPlacementRefused(Request(), tempRoot, $"the run's temp root {tempRoot} is or lies under the packages root {_packages}, a root the restore or build sandbox may bind writable;");
    }

    [Fact]
    public void ARepositoryContainingTheTempRoot_IsRefused()
    {
        RequireLinux();
        string tempRoot = Directory.CreateDirectory(Path.Combine(_repository, "tmp", "sy11a-lint-run")).FullName;

        AssertPlacementRefused(Request(), tempRoot, $"the run's temp root {tempRoot} is or lies under the repository {_repository},");
    }

    // The graph read hands Prepare a directory under the run's own temp root, so the run's temp root (Trust.RunTempRoot) is
    // checked first, on its own: under the repository it is refused even when the temp root argument lies outside.
    [Fact]
    public void ARunTempRootUnderTheRepository_IsRefusedWhenTheTempRootArgumentLiesOutside()
    {
        RequireLinux();
        string runTempRoot = Directory.CreateDirectory(Path.Combine(_repository, "tmp", "sy11a-lint-run")).FullName;
        BuildRequest request = RequestWithRunTempRoot(_packages, runTempRoot);

        AssertPlacementRefused(request, _runDirectory, $"the run's temp root {runTempRoot} is or lies under the repository {_repository},");
    }

    // #1379 probe: the older guard of the configured writable home roots (RequireNotOverTheRunTempRoot) compared spelled
    // paths. $HOME is spelled through a link above it, the temp root by its real path: the configured packages root under
    // $HOME is link-free below $HOME and its spelling is not over the temp root's, yet it resolves over it. A writable bind
    // there would expose the gate's own run tree, so it must be refused all the same. Since #1456 this $HOME is refused
    // before the #1379 guard is reached: its link lies in the account's own fixture root, so sandboxed code could repoint it.
    // No link above a $HOME that the #1456 rules accept can be planted without root (the one such link a row can use,
    // /proc/self/root, is a second link), so the row pins the refusal that now comes first.
    [Fact]
    public void APackagesRootUnderTheHomeThatResolvesOverTheTempRoot_IsRefusedAsARepointableHomeLink()
    {
        RequireLinux();
        string tempRoot = Directory.CreateDirectory(Path.Combine(_root, "real", "home", "tmp", "sy11a-lint-run")).FullName;
        string spelledHome = Path.Combine(Directory.CreateSymbolicLink(Path.Combine(_root, "alias"), Path.Combine(_root, "real")).FullName, "home");
        using EnvironmentScope scope = new(("HOME", spelledHome));

        RestoreHome? home = null;
        Exception? refusal = Record.Exception(() => home = RestoreHomeBinds.Prepare(Request(Path.Combine(spelledHome, "tmp")), tempRoot));

        if (refusal is null)
        {
            Assert.Fail("not refused; the writable home roots: " + string.Join(", ", home?.WritableHomeRoots ?? []));
        }

        BuildSandboxException exception = Assert.IsType<BuildSandboxException>(refusal);
        AssertRefusedAsARepointableHomeLink(exception.Message, spelledHome);
    }

    // #1456: the refusal SandboxHomeGuards.ResolveHome gives the $HOME `spelledHome` spelled through the link <root>/alias
    // -> <root>/real, in full except the first writable folder above the link, which is the host's (/tmp, or the fixture
    // root itself): it must be the fixture root or a folder above it.
    private void AssertRefusedAsARepointableHomeLink(string message, string spelledHome)
    {
        string prefix = $"$HOME ({spelledHome}) is spelled through the link {Path.Combine(_root, "alias")}, which lies under ";
        string suffix = ", a folder the gate's account can write or make writable; sandboxed code could repoint it and plant another $HOME for the next run; "
            + $"set HOME to its real path {Path.Combine(_root, "real", "home")} (decision 0009, #1456)";
        Assert.StartsWith(prefix, message, StringComparison.Ordinal);
        Assert.EndsWith(suffix, message, StringComparison.Ordinal);
        string writable = message[prefix.Length..^suffix.Length];
        string writableFolder = Path.EndsInDirectorySeparator(writable) ? writable : writable + "/";
        Assert.True(
            string.Equals(writable, _root, StringComparison.Ordinal) || _root.StartsWith(writableFolder, StringComparison.Ordinal),
            $"the writable folder {writable} is neither the fixture root {_root} nor above it");
    }

    // #1379: a $HOME spelled through a link above it - <root>/alias/home, alias -> real - with its real tree at
    // <root>/real/home. Returns the spelled home; the real one is Path.Combine(_root, "real", "home").
    private string AliasedHome()
    {
        _ = Directory.CreateDirectory(Path.Combine(_root, "real", "home"));
        return Path.Combine(Directory.CreateSymbolicLink(Path.Combine(_root, "alias"), Path.Combine(_root, "real")).FullName, "home");
    }

    // A link to itself at the path - one that cannot be resolved; returns the path.
    private static string LinkLoop(string path)
    {
        _ = Directory.CreateSymbolicLink(path, path);
        return path;
    }

    // #1379: Prepare under the given $HOME refuses the request with SY-SANDBOX; the message is returned for the row's
    // own asserts. The writable home roots of an accepted plan are named in the failure.
    private BuildSandboxException RefusedUnder(string home, BuildRequest request, string? tempRoot = null, string? xdgCacheHome = null, string? runDirectory = null)
    {
        using EnvironmentScope scope = new(("HOME", home), ("XDG_CACHE_HOME", xdgCacheHome), ("XDG_RUNTIME_DIR", null));

        RestoreHome? plan = null;
        Exception? refusal = Record.Exception(() => plan = RestoreHomeBinds.Prepare(request, tempRoot ?? _runDirectory, runDirectory));

        if (refusal is null)
        {
            Assert.Fail("not refused; the writable home roots: " + string.Join(", ", plan?.WritableHomeRoots ?? []));
        }

        return Assert.IsType<BuildSandboxException>(refusal);
    }

    // #1379: a protected path spelled by its real name - the repository, or a read-only path of the plan (the SDK root) -
    // and the packages root spelled under the aliased $HOME over it. The spelled paths never meet; the real ones do, so
    // the writable root would cover the protected path. Since #1456 the aliased $HOME is refused before the #1379 guard is
    // reached (its link lies in the account's own fixture root, so sandboxed code could repoint it), and no link above a
    // $HOME the #1456 rules accept can be planted without root, so the row pins the refusal that now comes first.
    [Theory]
    [InlineData("repository")]
    [InlineData("sdk")]
    public void APackagesRootUnderAnAliasedHomeOverARealProtectedPath_IsRefusedAsARepointableHomeLink(string kind)
    {
        RequireLinux();
        string home = AliasedHome();
        string protectedPath = Directory.CreateDirectory(Path.Combine(_root, "real", "home", "work", kind)).FullName;
        string candidate = Path.Combine(home, "work");
        BuildRequest request = kind is "repository" ? Request(candidate, repository: protectedPath) : Request(candidate, netCoreRoot: protectedPath);

        BuildSandboxException exception = RefusedUnder(home, request);

        AssertRefusedAsARepointableHomeLink(exception.Message, home);
    }

    // #1379: ~/.config is a link into ~/dots/config, so a packages root over ~/dots contains the executed-state directory,
    // and one under ~/dots/config lies under it - only the real paths say so.
    [Theory]
    [InlineData("dots")]
    [InlineData("dots/config/x")]
    public void APackagesRootOverOrUnderTheTargetOfALinkedConfig_IsRefusedAsAnExecutedStateDirectory(string relative)
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_home, "dots", "config")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(_home, ".config"), target);
        string candidate = Path.Combine(_home, relative);

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate));

        Assert.Contains($"{candidate} is, contains or lies under the executed-state directory {Path.Combine(_home, ".config")},", exception.Message, StringComparison.Ordinal);
    }

    // #1379, then #1415: the temp root the plan is handed is a link into $HOME, so the restore's throwaway root under it
    // really lies at ~/t/restore-home; a packages root there would make the run's own throwaway tree writable. Since #1415
    // Prepare refuses the linked temp root first, before the throwaway tree is made and before the writable home roots are
    // classified, naming the throwaway root's spelling. (A throwaway path of $HOME itself cannot be reached through a
    // link: the throwaway walk refuses a linked ~/.nuget first.)
    [Fact]
    public void APackagesRootAtTheRealThrowawayRootOfALinkedTempRoot_IsRefusedAndNamesTheThrowawayRoot()
    {
        RequireLinux();
        string realTempRoot = Directory.CreateDirectory(Path.Combine(_home, "t")).FullName;
        string tempRoot = Directory.CreateSymbolicLink(Path.Combine(_root, "temp-link"), realTempRoot).FullName;
        string candidate = Path.Combine(realTempRoot, "restore-home");

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate), tempRoot);

        AssertThrowawayRefusal(
            exception,
            $"{ThrowawayRootWhat} {Path.Combine(tempRoot, "restore-home")} resolves to {Path.Combine(PathHelper.ResolveFinal(realTempRoot)!, "restore-home")}, not to its own spelling",
            root: true,
            planTime: true);
        Assert.False(Directory.Exists(candidate), "the throwaway tree was made before the refusal");
    }

    // #1379's real-path throwaway-root refusal (RequireNotOverTheThrowawayState) behind a linked temp root, kept reachable
    // now that #1415 refuses a linked temp root before the writable home roots: the outside-$HOME packages root's
    // refusals (#1389) run in Prepare BEFORE the #1415 check, and hold such a root to the same writable-home-root
    // refusals. <root>/pk is a link to ~/t/restore-home, the real throwaway root of the linked temp root, so the
    // spelled paths never meet and only the real paths say the root covers the run's own throwaway tree.
    [Fact]
    public void AnOutsidePackagesRootAtTheRealThrowawayRootOfALinkedTempRoot_IsRefusedAndNamesTheThrowawayRoot()
    {
        RequireLinux();
        string realTempRoot = Directory.CreateDirectory(Path.Combine(_home, "t")).FullName;
        string tempRoot = Directory.CreateSymbolicLink(Path.Combine(_root, "temp-link"), realTempRoot).FullName;
        string candidate = Directory.CreateSymbolicLink(Path.Combine(_root, "pk"), Path.Combine(realTempRoot, "restore-home")).FullName;

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate), tempRoot);

        Assert.StartsWith($"the packages root {candidate} is spelled outside $HOME {_home} but resolves to ", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"{candidate} is or contains the restore's throwaway root {Path.Combine(tempRoot, "restore-home")};", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("#1415", exception.Message, StringComparison.Ordinal);
    }

    // #1379: an executed-state directory that cannot be resolved (~/.config a link loop) refuses the run, fail closed:
    // the gate does not know what the writable root would cover.
    [Fact]
    public void AnUnresolvableExecutedStateDirectory_IsRefusedAndNamesIt()
    {
        RequireLinux();
        string config = LinkLoop(Path.Combine(_home, ".config"));

        BuildSandboxException exception = RefusedUnder(_home, Request(Path.Combine(_home, "ci", "feed-packages")));

        Assert.StartsWith($"an executed-state directory {config}, which the restore sandbox's writable root under $HOME is checked against, cannot be resolved (", exception.Message, StringComparison.Ordinal);
    }

    // #1379: a packages root under $HOME that cannot be resolved (a link loop) is refused naming it, even when no probe
    // chain lies under $HOME (the cache root elsewhere) - the real-path comparison no longer rides the chain's.
    [Fact]
    public void AnUnresolvablePackagesRootWithNoProbeChainUnderTheHome_IsRefusedAndNamesIt()
    {
        RequireLinux();
        string candidate = LinkLoop(Path.Combine(_home, "loop"));

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate), xdgCacheHome: Directory.CreateDirectory(Path.Combine(_root, "cache")).FullName);

        Assert.StartsWith($"the restore sandbox's writable root under $HOME {candidate} (the packages root) cannot be resolved (", exception.Message, StringComparison.Ordinal);
    }

    // #1379 probe: the graph read hands Prepare a sub-root of the run's temp root (Trust.RunTempRoot). A packages root
    // under $HOME strictly inside the run's temp root, outside that sub-root, would bind part of the gate's own run tree
    // writable, so it must be refused all the same.
    [Fact]
    public void APackagesRootInsideTheRunTempRootButOutsideTheTempRootArgument_IsRefused()
    {
        RequireLinux();
        string runTempRoot = Directory.CreateDirectory(Path.Combine(_home, "tmp", "sy11a-lint-run")).FullName;
        string graphRoot = Directory.CreateDirectory(Path.Combine(runTempRoot, "graph")).FullName;
        string candidate = Path.Combine(runTempRoot, "x");
        BuildRequest request = RequestWithRunTempRoot(candidate, runTempRoot);

        BuildSandboxException exception = RefusedUnder(_home, request, graphRoot);

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains(runTempRoot, exception.Message, StringComparison.Ordinal);
    }

    // #1379, then #1415: the temp root is spelled ~/pkgs/t, t a link out of $HOME, so the real paths of the packages root
    // ~/pkgs and the temp root never meet; the writable bind covers the spelling, and the link inside it could be
    // repointed from the sandbox to a forged run tree. Since #1415 Prepare refuses the linked temp root first, before the
    // throwaway tree is made, naming the throwaway root's spelling and where it resolves.
    [Fact]
    public void APackagesRootOverTheSpellingOfALinkedTempRoot_IsRefusedAndNamesTheTempRoot()
    {
        RequireLinux();
        string candidate = Directory.CreateDirectory(Path.Combine(_home, "pkgs")).FullName;
        string tempRoot = LinkOut(candidate, "t");

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate), tempRoot);

        AssertThrowawayRefusal(
            exception,
            $"{ThrowawayRootWhat} {Path.Combine(tempRoot, "restore-home")} resolves to {Path.Combine(PathHelper.ResolveFinal(tempRoot)!, "restore-home")}, not to its own spelling",
            root: true,
            planTime: true);
        Assert.False(Directory.Exists(Path.Combine(tempRoot, "restore-home")), "the throwaway tree was made before the refusal");
    }

    // #1379: ~/.config/k is a link out of $HOME, so the packages root spelled there really lies outside every executed-state
    // directory; the writable bind covers the spelling under ~/.config, and only the spelled comparison says so. (A root
    // that CONTAINS a linked executed-state directory - ~/.local over a linked ~/.local/bin - is refused first as the
    // container of the throwaway path ~/.local/share/NuGet, so that shape does not reach the executed-state refusal.)
    [Fact]
    public void APackagesRootSpelledUnderAnExecutedStateDirectoryThroughALinkOut_IsRefusedAsAnExecutedStateDirectory()
    {
        RequireLinux();
        string config = Directory.CreateDirectory(Path.Combine(_home, ".config")).FullName;
        string candidate = LinkOut(config, "k");

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate));

        Assert.Contains($"{candidate} is, contains or lies under the executed-state directory {config},", exception.Message, StringComparison.Ordinal);
    }

    // #1379: the graph read hands Prepare a temp root OUTSIDE the packages root while the run's own temp root
    // (Trust.RunTempRoot) lies under it; the packages root is refused naming the run's temp root.
    [Fact]
    public void APackagesRootContainingTheRunTempRootButNotTheTempRootArgument_IsRefusedNamingTheRunTempRoot()
    {
        RequireLinux();
        string candidate = Path.Combine(_home, "work");
        string runTempRoot = Directory.CreateDirectory(Path.Combine(candidate, "sy11a-lint-run")).FullName;
        BuildRequest request = RequestWithRunTempRoot(candidate, runTempRoot);

        BuildSandboxException exception = RefusedUnder(_home, request);

        Assert.Contains($"{candidate} is or contains the run's temp root {runTempRoot}, the gate's own run tree", exception.Message, StringComparison.Ordinal);
        Assert.Contains("#1379)", exception.Message, StringComparison.Ordinal);
    }

    // #1379: with no Trust.RunTempRoot the temp root the plan was handed is the run tree: a packages root strictly inside
    // it, outside the restore's throwaway root, is refused naming that temp root - a caller without a RunTempRoot cannot
    // fail open.
    [Fact]
    public void APackagesRootInsideTheTempRootArgumentWithNoRunTempRoot_IsRefusedNamingTheTempRoot()
    {
        RequireLinux();
        string tempRoot = Directory.CreateDirectory(Path.Combine(_home, "tmp", "sy11a-lint-run")).FullName;
        string candidate = Directory.CreateDirectory(Path.Combine(tempRoot, "x")).FullName;

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate), tempRoot);

        Assert.Contains($"{candidate} lies inside the run's temp root {tempRoot}, the gate's own run tree", exception.Message, StringComparison.Ordinal);
    }

    // ---- #1389: a packages root spelled outside $HOME whose real path is at, under or over the real $HOME ----

    // The restore plan binds such a root writable as spelled, so the kernel binds the real home state behind it: it meets the
    // writable-home-root refusals (prefixed with both spellings), and a real path inside a throwaway path is refused too.
    // `target` is the link's target under $HOME (empty: $HOME itself); `expected` is the part of the message after the prefix.
    [Theory]
    [InlineData(".local", ": ")]
    [InlineData(".nuget/packages", ": it lies inside the throwaway path {home}/.nuget (")]
    [InlineData("", ": ")]
    public void APackagesRootSpelledOutsideTheHomeResolvingIntoIt_IsRefusedWithBothSpellings(string target, string expected)
    {
        RequireLinux();
        _ = Directory.CreateDirectory(Path.Combine(_home, ".local", "bin"));
        _ = Directory.CreateDirectory(Path.Combine(_home, Nuget, "packages"));
        string realHome = PathHelper.ResolveFinal(_home)!;
        string realTarget = Path.Combine(realHome, target).TrimEnd(Path.DirectorySeparatorChar);
        string candidate = Directory.CreateSymbolicLink(Path.Combine(_root, "pk"), Path.Combine(_home, target)).FullName;

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate));

        string prefix = $"the packages root {candidate} is spelled outside $HOME {_home} but resolves to {realTarget}, at, under or over the real $HOME {realHome}; the restore sandbox binds it writable as spelled, so its real tree is held to the writable-home-root refusals";
        Assert.StartsWith(prefix + expected.Replace("{home}", realHome, StringComparison.Ordinal), exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("#1389)", exception.Message, StringComparison.Ordinal);
    }

    // The regressions of #1389: a link outside $HOME to a directory outside it, and one to a plain directory under $HOME that
    // no home-state refusal names, are no home-state refusal and never become a writable home root of the plan. Since #1426
    // Prepare holds every outside-$HOME root to its spelling first (#1409), so both links are the spelling refusal, naming
    // the real path and the fix, and not the #1389 home-state wording.
    [Theory]
    [InlineData("outside")]
    [InlineData("home")]
    public void APackagesRootSpelledOutsideTheHomeThroughALinkOverNoProtectedState_IsOnlyTheSpellingRefusal(string where)
    {
        RequireLinux();
        string target = Directory.CreateDirectory(where is "home" ? Path.Combine(_home, "pkgcache") : Path.Combine(_root, "outside-real")).FullName;
        string candidate = Directory.CreateSymbolicLink(Path.Combine(_root, "pk"), target).FullName;

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate));

        Assert.StartsWith($"the packages root {candidate} resolves to {PathHelper.ResolveFinal(target)}, not to its own spelling;", exception.Message, StringComparison.Ordinal);
        Assert.Contains("point NUGET_PACKAGES at that real path (#1409)", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("at, under or over the real $HOME", exception.Message, StringComparison.Ordinal);
    }

    // #1389: a packages root outside $HOME that cannot be resolved (a link loop) is refused, fail closed, naming it. The
    // temp-root placement check (#1379) runs first in Prepare and is the wording that applies: it cannot tell whether the
    // root covers the run's temp root.
    [Fact]
    public void AnUnresolvablePackagesRootOutsideTheHome_IsRefusedAndNamesIt()
    {
        RequireLinux();
        string candidate = LinkLoop(Path.Combine(_root, "pk"));

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate));

        Assert.StartsWith($"the packages root {candidate} cannot be resolved (", exception.Message, StringComparison.Ordinal);
        Assert.Contains("so it refuses the run;", exception.Message, StringComparison.Ordinal);
    }

    // ---- #1389 (the Opus review's MAJOR): an outside-$HOME packages root reached through a writable root of the restore ----

    // The restore binds the root by its spelling on every attempt, so a root whose real path (`real`: <root>/pk) or a link on
    // its resolution (`hop`: <root>/l -> outside) lies at or under the repository, the build working directory or the run
    // directory could be swapped by one attempt's repository code. Refused, naming the root, before any throwaway exists.
    [Theory]
    [InlineData("repository", "real")]
    [InlineData("repository", "hop")]
    [InlineData("build working directory", "real")]
    [InlineData("build working directory", "hop")]
    [InlineData("run directory", "real")]
    [InlineData("run directory", "hop")]
    public void AnOutsidePackagesRootThroughAWritableRootOfTheRestore_IsRefusedBeforeTheThrowawayTreeExists(string what, string shape)
    {
        RequireLinux();
        string writableRoot = what is "repository" ? _repository : Directory.CreateDirectory(Path.Combine(_root, what.Replace(' ', '-'))).FullName;
        string realWritableRoot = PathHelper.ResolveFinal(writableRoot)!;
        string linkTarget = shape is "real"
            ? Directory.CreateDirectory(Path.Combine(writableRoot, "pk")).FullName
            : Path.Combine(Directory.CreateSymbolicLink(Path.Combine(writableRoot, "l"), Directory.CreateDirectory(Path.Combine(_root, "outside-l")).FullName).FullName, "pk");
        _ = Directory.CreateDirectory(Path.Combine(_root, "outside-l", "pk"));
        string candidate = Directory.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "x")).FullName, "pk"), linkTarget).FullName;
        BuildRequest request = Request(candidate, workingDirectory: what is "build working directory" ? writableRoot : null);

        BuildSandboxException exception = RefusedUnder(_home, request, runDirectory: what is "run directory" ? writableRoot : null);

        string through = shape is "real" ? $"resolves to {PathHelper.ResolveFinal(candidate)}" : $"resolves through the link {Path.Combine(realWritableRoot, "l")}";
        Assert.StartsWith(
            $"the packages root {candidate} is spelled outside $HOME but {through}, which is or lies under the {what} {writableRoot}, a root the restore sandbox binds writable;",
            exception.Message,
            StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1389)", exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_runDirectory, "restore-home")), "the throwaway tree was created under a refused packages root");
    }

    // #1389 ordering: the home-state refusal of an outside-$HOME root (<root>/pk -> $HOME/.local) runs before the throwaways
    // of a cold home are seeded, so a refused run leaves no restore-home tree behind.
    [Fact]
    public void AnOutsidePackagesRootResolvingIntoTheHome_IsRefusedBeforeTheThrowawayTreeExists()
    {
        RequireLinux();
        _ = Directory.CreateDirectory(Path.Combine(_home, ".local", "bin"));
        string candidate = Directory.CreateSymbolicLink(Path.Combine(_root, "pk"), Path.Combine(_home, ".local")).FullName;

        BuildSandboxException exception = RefusedUnder(_home, Request(candidate));

        Assert.StartsWith($"the packages root {candidate} is spelled outside $HOME {_home} but resolves to ", exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_runDirectory, "restore-home")), "the throwaway tree was created before the refusal");
    }

    [Theory]
    [InlineData("work")]
    [InlineData("work/repo")]
    public void APackagesRootContainingTheRepository_IsRefusedAndNamesTheRepository(string relative)
    {
        RequireLinux();
        string repository = Directory.CreateDirectory(Path.Combine(_home, "work", "repo")).FullName;
        string candidate = Path.Combine(_home, relative);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate, repository), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("is or contains the repository " + repository, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APackagesRootContainingAReadOnlyPathOfThePlan_IsRefusedAndNamesThePath()
    {
        RequireLinux();
        string sdk = Directory.CreateDirectory(Path.Combine(_home, "tools", "sdk")).FullName;
        string candidate = Path.Combine(_home, "tools");
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate, netCoreRoot: sdk), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("the plan's read-only path " + sdk, exception.Message, StringComparison.Ordinal);
    }

    // The link walk: a link on a component below $HOME, and the root itself being a link, both refuse.
    [Theory]
    [InlineData("component")]
    [InlineData("entry")]
    public void APackagesRootThroughALink_IsRefusedAndNamesThePath(string where)
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "link-target", "packages")).FullName;
        string candidate;
        if (where is "component")
        {
            _ = Directory.CreateSymbolicLink(Path.Combine(_home, "linked"), Path.GetDirectoryName(target)!);
            candidate = Path.Combine(_home, "linked", "packages");
        }
        else
        {
            candidate = Path.Combine(_home, "packages-link");
            _ = Directory.CreateSymbolicLink(candidate, target);
        }

        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(where is "component" ? Path.Combine(_home, "linked") : candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("link", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APackagesRootThatIsAUnixSocket_IsRefusedAndNamesThePath()
    {
        RequireLinux();
        string candidate = Path.Combine(_home, "packages.sock");
        using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(candidate));
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("socket, FIFO or device", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APackagesRootThatIsAFifo_IsRefusedAndNamesThePath()
    {
        RequireLinux();
        string candidate = Path.Combine(_home, "packages.fifo");
        MakeFifo(candidate);
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("socket, FIFO or device", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APackagesRootThatIsARegularFile_IsRefusedAndNamesThePath()
    {
        RequireLinux();
        string candidate = Path.Combine(_home, "packages.txt");
        WriteFile(candidate, "not a directory");
        using EnvironmentScope scope = new(("HOME", _home));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => RestoreHomeBinds.Prepare(Request(candidate), _runDirectory));

        Assert.Contains(candidate, exception.Message, StringComparison.Ordinal);
        Assert.Contains("is not a directory", exception.Message, StringComparison.Ordinal);
    }

    // ---- #1033, R2 amended by R2': the warm HTTP cache gets a per-run private view - the OVERLAY of the real cache
    // (nothing copied) or, on the fallback, an EMPTY unseeded throwaway - never a writable bind and never a seed copy ----

    private void SeedTheRealHttpCache()
    {
        WriteFile(Path.Combine(_home, HttpCache, "http-cache", "source-a", "list.dat"), "cached list");
        WriteFile(Path.Combine(_home, HttpCache, "http-cache", "top.dat"), "top");
        WriteFile(Path.Combine(_home, HttpCache, "Migrations", "marker"), "1");
    }

    // R2' (#1033), the OVERLAY shape on this host (bwrap 0.11.0): the warm http-cache gets the overlay argument pair's
    // decision record - Source and Destination both the REAL cache, the read-only lower layer - and NO throwaway: nothing
    // under the run directory, nothing seeded, no link-through copy, not even the restore-home tree (a fully warm run has
    // nothing to throw away). The real cache is untouched, its link still a link.
    [Fact]
    public void AWarmHttpCache_GetsTheOverlayAtItsOwnPathAndNothingIsSeededAnywhere()
    {
        RequireLinux();
        WarmAll();
        SeedTheRealHttpCache();
        string target = Path.Combine(_root, "link-target.dat");
        File.WriteAllText(target, "through a link");
        string link = Path.Combine(_home, HttpCache, "http-cache", "linked.dat");
        _ = File.CreateSymbolicLink(link, target);
        string realCache = Path.Combine(_home, HttpCache, "http-cache");
        string bubblewrap = RequireOverlayCapableBubblewrap(realCache);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory, runDirectory: null, bubblewrap);

        ThrowawayBind overlay = Assert.IsType<ThrowawayBind>(home.HttpCacheOverlay);
        Assert.Equal(realCache, overlay.Source);
        Assert.Equal(realCache, overlay.Destination);
        Assert.Null(home.HttpCacheThrowaway);
        Assert.Empty(home.ThrowawayBinds);
        Assert.Null(home.ThrowawayRoot);
        Assert.False(Directory.Exists(Path.Combine(_runDirectory, "restore-home")), "the warm overlay run created a throwaway tree.");
        Assert.Equal("cached list", File.ReadAllText(Path.Combine(realCache, "source-a", "list.dat")));
        Assert.Equal("top", File.ReadAllText(Path.Combine(realCache, "top.dat")));
        Assert.Equal("through a link", File.ReadAllText(Path.Combine(realCache, "linked.dat")));
        Assert.Equal(target, new FileInfo(link).LinkTarget);
        Assert.Empty(home.WritableHomeRoots ?? []);
    }

    // NO COPY, ever (R2', finding 1 of the delta review): on a warm overlay run no byte of the real cache lands under the
    // run's temp root. The cold paths keep their own throwaways, so the restore-home tree exists - and it holds no
    // http-cache spelling and no cache byte: the cache's bytes stay in the real cache, the overlay's read-only lower
    // layer.
    [Fact]
    public void OnAWarmOverlayRun_TheTempRootHoldsNoHttpCacheBytes()
    {
        RequireLinux();
        WarmDotnet();
        WarmHttpCache();
        SeedTheRealHttpCache();
        string realCache = Path.Combine(_home, HttpCache, "http-cache");
        string bubblewrap = RequireOverlayCapableBubblewrap(realCache);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory, runDirectory: null, bubblewrap);

        Assert.NotNull(home.HttpCacheOverlay);
        Assert.Null(home.HttpCacheThrowaway);
        Assert.NotNull(home.ThrowawayRoot);
        string[] entries = [.. Directory.GetFileSystemEntries(_runDirectory, "*", SearchOption.AllDirectories)];
        Assert.Contains(entries, entry => entry.EndsWith(Path.Combine("restore-home", Nuget), StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.EndsWith("http-cache", StringComparison.Ordinal));
        foreach (string file in entries.Where(entry => File.Exists(entry)))
        {
            Assert.DoesNotContain("cached list", File.ReadAllText(file), StringComparison.Ordinal);
            Assert.DoesNotContain("top", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    // The R2' FALLBACK (the review's second row): the version gate closed - an older resolved bwrap - or the overlay
    // mount failed its setup probe, and the warm cache gets the EMPTY, unseeded throwaway at its own path: nothing is
    // copied from the real cache (the seed copy is deleted), the overlay field stays null, the fallback throwaway counts
    // for the ThrowawayRoot, and the real cache keeps its bytes. The older-or-failing bwrap is simulated through the
    // seam production itself uses - the resolved decision path (bubblewrapPath), here pointed at a script answering
    // what the row needs; the gate starts exactly the program it is given.
    [Theory]
    [InlineData("echo 'Bubble wrap 0.10.0'")]
    [InlineData("if [ \"$1\" = '--version' ]; then echo 'Bubble wrap 0.11.0'; exit 0; fi\nexit 7")]
    public void AWarmHttpCacheOnAFallbackHost_GetsAnEmptyUnseededThrowaway(string body)
    {
        RequireLinux();
        WarmAll();
        SeedTheRealHttpCache();
        string fake = FakeBwrap(body);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory, runDirectory: null, fake);

        ThrowawayBind throwaway = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);
        Assert.StartsWith(Path.Combine(_runDirectory, "restore-home") + Path.DirectorySeparatorChar, throwaway.Source, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_home, HttpCache, "http-cache"), throwaway.Destination);
        Assert.Empty(Directory.GetFileSystemEntries(throwaway.Source, "*", SearchOption.AllDirectories));
        Assert.Null(home.HttpCacheOverlay);
        Assert.Equal(Path.Combine(_runDirectory, "restore-home"), home.ThrowawayRoot);
        Assert.Equal("cached list", File.ReadAllText(Path.Combine(_home, HttpCache, "http-cache", "source-a", "list.dat")));
        Assert.Equal("top", File.ReadAllText(Path.Combine(_home, HttpCache, "http-cache", "top.dat")));
    }

    // The version half of the R2' gate, pinned directly on injected answers (the seam is the resolved path itself -
    // the helper starts exactly the program it is given): the first parseable token of `bwrap --version` decides,
    // 0.11.0 included; a start failure, a nonzero exit or an unparseable line answers false - the fallback - and never
    // an exception.
    [Theory]
    [InlineData("echo 'Bubble wrap 0.10.0'", false)]
    [InlineData("echo 'Bubble wrap 0.11.0'", true)]
    [InlineData("echo 'Bubble wrap 0.12.1'", true)]
    [InlineData("echo 'Bubble wrap nine twelve'", false)]
    [InlineData("exit 1", false)]
    [InlineData(null, false)]
    public void TheTmpOverlayVersionGate_ParsesTheResolvedBwrapsVersionLine(string? body, bool supported)
    {
        RequireLinux();

        // A null body is the start failure: the resolved path names a program that does not exist at all.
        string program = body is null ? Path.Combine(_root, "no-such-bwrap", "bwrap") : FakeBwrap(body);

        Assert.Equal(supported, BuildSandboxProbe.SupportsTmpOverlay(program));
    }

    // The start-failure half of the R2' mount probe's never-throw law (R2', #1065): a resolved path whose program
    // cannot start at all - here the fake bwrap written through the seam with its execute bit revoked, so the start
    // itself fails - answers false, the EMPTY fallback the run takes, never an exception out of the gate. The
    // fake-bwrap seam is the one the overlay rows use: the gate starts exactly the program it is given.
    [Fact]
    public void ABwrapThatFailsToStartInTheMountProbe_AnswersFalseNeverAThrow()
    {
        RequireLinux();
        WarmHttpCache();
        string overlayDirectory = Path.Combine(_home, HttpCache, "http-cache");
        string cannotStart = FakeBwrap("exit 0");
        RestoreMode(cannotStart, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using EnvironmentScope scope = new(("HOME", _home));

        Assert.False(BuildSandboxProbe.TmpOverlayProbeSucceeds(cannotStart, overlayDirectory));
    }

    // #1065 item 2 (the never-throw wrapper), the overlay-directory arm: the cache is gone, so Build refuses with the
    // BuildSandboxException; the probe answers false (the fallback) instead of letting it out. The fake bwrap exits 0,
    // so the only way to a false is the refusal path - without the wrapper this row throws. Seam: the public
    // BuildSandboxProbe.TmpOverlayProbeSucceeds itself (the same call RestoreHomeBinds makes).
    [Fact]
    public void TheMountProbe_OnAMissingOverlayDirectory_AnswersFalseNeverAThrow()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        Assert.False(BuildSandboxProbe.TmpOverlayProbeSucceeds(FakeBwrap("exit 0"), Path.Combine(_home, HttpCache, "gone")));
    }

    // #1065 item 2, the $HOME arm: a HOME gone since the plan resolved it makes Build refuse the read-only $HOME bind.
    [Fact]
    public void TheMountProbe_OnAMissingHome_AnswersFalseNeverAThrow()
    {
        RequireLinux();
        WarmHttpCache();
        string overlayDirectory = Path.Combine(_home, HttpCache, "http-cache");
        using EnvironmentScope scope = new(("HOME", Path.Combine(_root, "no-such-home")));

        Assert.False(BuildSandboxProbe.TmpOverlayProbeSucceeds(FakeBwrap("exit 0"), overlayDirectory));
    }

    // The plan-home arm of the same seam: the probe binds the PLAN's own resolved $HOME - the very bind the real restore
    // mounts - not a second spelling read from the environment. The ambient $HOME here is GONE (so the fallback arm would
    // refuse the read-only bind and answer false) while the plan's home is there (so the bind succeeds and the fake
    // bwrap's exit 0 answers true). A probe that ignored the plan's home and read the environment instead answers false
    // here, so the row fails when the plan-home arm is reverted.
    [Fact]
    public void TheMountProbe_BindsThePlansHomeAndNotTheAmbientOne()
    {
        RequireLinux();
        WarmHttpCache();
        string overlayDirectory = Path.Combine(_home, HttpCache, "http-cache");
        using EnvironmentScope scope = new(("HOME", Path.Combine(_root, "no-such-home")));

        Assert.True(BuildSandboxProbe.TmpOverlayProbeSucceeds(FakeBwrap("exit 0"), overlayDirectory, _home));
    }

    // #1065 item 3: the probe tests the REAL mount shape. The fake bwrap says yes only when the argument list carries
    // --die-with-parent and then the read-only `--ro-bind <home> <home>` BEFORE `--overlay-src`; master's hand-written
    // list had neither the base shape nor the $HOME bind, so it would answer false here.
    [Fact]
    public void TheMountProbe_RunsTheRealMountShape_DieWithParentAndTheReadOnlyHomeBeforeTheOverlay()
    {
        RequireLinux();
        WarmHttpCache();
        string overlayDirectory = Path.Combine(_home, HttpCache, "http-cache");
        string fake = FakeBwrap(
            $"case \"$*\" in\n*--die-with-parent*\"--ro-bind {_home} {_home}\"*\"--overlay-src {overlayDirectory} --tmp-overlay {overlayDirectory}\"*) exit 0;;\nesac\nexit 1");
        using EnvironmentScope scope = new(("HOME", _home));

        Assert.True(BuildSandboxProbe.TmpOverlayProbeSucceeds(fake, overlayDirectory));
    }

    // #1065 item 1: a bwrap that exits 0 but leaves a grandchild holding the probe's pipes is answered by the 30 s cap
    // (false), not waited on for the grandchild's 120 s. Takes about 30 s: the cap is a private static readonly
    // (BuildSandboxProbe._probeTimeout) with no seam - no override, no clock - so a test cannot shrink it, and a
    // shortened grandchild would close the pipes early and answer TRUE (exit 0), no longer proving the cap. The row keeps
    // the real cap; its cleanup kills the grandchild (the fake records its pid) so no orphan outlives the row.
    [Fact]
    public void TheMountProbe_OnAGrandchildHoldingThePipes_AnswersFalseWithinTheCap()
    {
        RequireLinux();
        WarmHttpCache();
        string overlayDirectory = Path.Combine(_home, HttpCache, "http-cache");
        string pidFile = Path.Combine(_root, "grandchild.pid");
        string fake = FakeBwrap($"sleep 120 &\necho $! > '{pidFile}'\nexit 0");
        using EnvironmentScope scope = new(("HOME", _home));

        try
        {
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            bool answer = BuildSandboxProbe.TmpOverlayProbeSucceeds(fake, overlayDirectory);

            Assert.False(answer);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(100), $"the probe took {clock.Elapsed}, past the cap");
        }
        finally
        {
            KillRecordedProcess(pidFile);
        }
    }

    private static void KillRecordedProcess(string pidFile)
    {
        if (!File.Exists(pidFile)
            || !int.TryParse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture, out int pid))
        {
            return;
        }

        try
        {
            using System.Diagnostics.Process orphan = System.Diagnostics.Process.GetProcessById(pid);
            orphan.Kill(entireProcessTree: true);
        }
        catch (ArgumentException)
        {
            // already gone
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }

    // #1073 m8: the warm http-cache cover is driven by the PATH (.local/share/NuGet), not by the path's seed kind. The
    // table's third entry is rebuilt through reflection with a DIFFERENT seed kind (FirstUseSentinels); the cover must
    // still apply. A check reverted to `path.Seed == SeedKind.MigrationsMarker` leaves the path uncovered here (no
    // HttpCacheThrowaway) and this row fails. The class is a serial collection, and the table is restored in `finally`.
    [Fact]
    public void TheWarmHttpCacheCover_IsDrivenByThePath_NotByTheSeedKind()
    {
        RequireLinux();
        WarmAll();
        SeedTheRealHttpCache();
        string fake = FakeBwrap("echo 'Bubble wrap 0.10.0'");
        using EnvironmentScope scope = new(("HOME", _home));
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        Type pathType = typeof(RestoreHomeBinds).GetNestedType("HomePath", all)!;
        Type seedType = typeof(RestoreHomeBinds).GetNestedType("SeedKind", all)!;
        Array paths = (Array)typeof(RestoreHomeBinds).GetField("_paths", all)!.GetValue(null)!;
        object original = paths.GetValue(2)!;
        object other = Enum.ToObject(seedType, 0);
        Assert.NotEqual(pathType.GetProperty("Seed", all)!.GetValue(original), other);
        object rebuilt = Activator.CreateInstance(
            pathType,
            all,
            binder: null,
            [
                pathType.GetProperty("Relative", all)!.GetValue(original),
                pathType.GetProperty("What", all)!.GetValue(original),
                pathType.GetProperty("Warm", all)!.GetValue(original),
                other,
            ],
            culture: null)!;

        try
        {
            paths.SetValue(rebuilt, 2);

            RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory, runDirectory: null, fake);

            ThrowawayBind throwaway = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);
            Assert.Equal(Path.Combine(_home, HttpCache, "http-cache"), throwaway.Destination);
        }
        finally
        {
            paths.SetValue(original, 2);
        }
    }

    // #1065 item 4: the overlay is an IDENTITY mount; a differing pair is refused fail closed, naming both paths.
    [Fact]
    public void BuildingAnOverlayWhoseSourceAndDestinationDiffer_ThrowsNamingBoth()
    {
        RequireLinux();
        string lower = Directory.CreateDirectory(Path.Combine(_root, "overlay-a")).FullName;
        string upper = Directory.CreateDirectory(Path.Combine(_root, "overlay-b")).FullName;
        BuildSandbox sandbox = new([], [], "/usr/bin/bwrap", RestoreHome: new RestoreHome(_home, [], HttpCacheOverlay: new ThrowawayBind(lower, upper)));

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(sandbox, "/", "/usr/bin/true", []));

        Assert.Contains(lower, exception.Message, StringComparison.Ordinal);
        Assert.Contains(upper, exception.Message, StringComparison.Ordinal);
    }

    // The migrations marker is NOT covered: it stays on the real read-only tree, so the throwaway holds only the cache.
    [Fact]
    public void AWarmHttpCacheThrowaway_DoesNotCoverTheMigrationsMarker()
    {
        RequireLinux();
        WarmAll();
        SeedTheRealHttpCache();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        ThrowawayBind cache = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);
        Assert.False(Directory.Exists(Path.Combine(cache.Source, "Migrations")));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(cache.Source)!, "Migrations")));
        Assert.True(File.Exists(Path.Combine(_home, HttpCache, "Migrations", "marker")), "the real marker stays where it was.");
        Assert.Equal("cached list", File.ReadAllText(Path.Combine(_home, HttpCache, "http-cache", "source-a", "list.dat")));
    }

    // A cold host: the parent's throwaway covers everything, and no second mount exists.
    [Fact]
    public void AColdHost_HasNoSeparateHttpCacheThrowaway()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Null(home.HttpCacheThrowaway);
        Assert.Equal([Dotnet, Nuget, HttpCache], RelativePaths(home));
    }

    // A host whose HTTP cache is missing is the same: the .local throwaway covers it, no second mount.
    [Fact]
    public void AMissingHttpCache_HasNoSeparateHttpCacheThrowaway()
    {
        RequireLinux();
        WarmDotnet();
        WarmNuget();
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        Assert.Null(home.HttpCacheThrowaway);
        Assert.Equal([HttpCache], RelativePaths(home));
    }

    // The warm cache's FIFO (R2'): the seed-sources type walk is gone with the seed copy - the gate opens NOTHING in
    // the real cache in either shape - so the cache itself refuses nothing any more. The fallback shape (this row: no
    // resolved bwrap, what a pre-0.11 host answers, on every host) covers the cache with an EMPTY throwaway the FIFO
    // is not in; the run goes on and the real FIFO is untouched.
    [Fact]
    public void AFifoInTheWarmHttpCache_IsNeitherOpenedNorRefused()
    {
        RequireLinux();
        WarmAll();
        string fifo = Path.Combine(_home, HttpCache, "http-cache", "peer.fifo");
        MakeFifo(fifo);
        using EnvironmentScope scope = new(("HOME", _home));

        RestoreHome home = RestoreHomeBinds.Prepare(Request(), _runDirectory);

        ThrowawayBind throwaway = Assert.IsType<ThrowawayBind>(home.HttpCacheThrowaway);
        Assert.Empty(Directory.GetFileSystemEntries(throwaway.Source, "*", SearchOption.AllDirectories));
        Assert.Null(home.HttpCacheOverlay);
        Assert.True(File.Exists(fifo), "the gate removed or replaced the real FIFO.");
    }

    // The same warm cache with the same FIFO on the OVERLAY shape (the second half of the row above's ruling, on a
    // host whose resolved bwrap can mount it): no refusal either, the overlay pair names the real cache twice, and the
    // FIFO rides the read-only lower layer, where a restore that needs it fails read-only, visibly.
    [Fact]
    public void AFifoInTheWarmHttpCache_RidesTheReadOnlyLowerLayerOnAnOverlayHost()
    {
        RequireLinux();
        WarmAll();
        string fifo = Path.Combine(_home, HttpCache, "http-cache", "peer.fifo");
        MakeFifo(fifo);
        string realCache = Path.Combine(_home, HttpCache, "http-cache");
        string bubblewrap = RequireOverlayCapableBubblewrap(realCache);
        string overlayRunRoot = Directory.CreateTempSubdirectory("sy11a-restorehome-fifo-").FullName;
        try
        {
            using EnvironmentScope scope = new(("HOME", _home));

            RestoreHome home = RestoreHomeBinds.Prepare(Request(), overlayRunRoot, runDirectory: null, bubblewrap);

            Assert.Null(home.HttpCacheThrowaway);
            ThrowawayBind pair = Assert.IsType<ThrowawayBind>(home.HttpCacheOverlay);
            Assert.Equal(realCache, pair.Source);
            Assert.Equal(pair.Source, pair.Destination);
            Assert.True(File.Exists(fifo), "the gate removed or replaced the real FIFO.");
        }
        finally
        {
            Directory.Delete(overlayRunRoot, recursive: true);
        }
    }

    // The paths of the plan, relative to $HOME, in the decision's order.
    private static string[] RelativePaths(RestoreHome home) =>
        [.. home.ThrowawayBinds.Select(bind => Path.GetRelativePath(home.Home, bind.Destination))];

    // The entries of one seeded throwaway, by name.
    private static string[] SeededEntries(ThrowawayBind bind) =>
        [.. Directory.GetFileSystemEntries(bind.Source).Select(entry => Path.GetFileName(entry) ?? entry)];

    // The throwaway of the $HOME/.nuget path, the one the seed of the user NuGet.Config lands in.
    private static ThrowawayBind NuGetThrowaway(RestoreHome home) =>
        Assert.Single(home.ThrowawayBinds, bind => bind.Destination.EndsWith(Nuget, StringComparison.Ordinal));

    // The user NuGet.Config of the real $HOME, as a link to the given target.
    private void LinkTheUserNuGetConfig(string target)
    {
        string config = Path.Combine(_home, Nuget, "NuGet", "NuGet.Config");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        _ = File.CreateSymbolicLink(config, target);
    }

    private BuildRequest Request(
        string? packagesRoot = null,
        string? repository = null,
        string? netCoreRoot = null,
        string? workingDirectory = null,
        string? tempRoot = null) =>
        RestoreRequest(repository ?? _repository, packagesRoot ?? _packages, netCoreRoot, workingDirectory, tempRoot);

    // The restore request of these rows over `repository` and `packagesRoot`, with the host's real dotnet (shared with
    // RestoreHomeRecheckTests).
    internal static BuildRequest RestoreRequest(string repository, string packagesRoot, string? netCoreRoot = null, string? workingDirectory = null, string? tempRoot = null)
    {
        string dotnet = RealPackages.RealDotnet();
        return BuildRequestBuilder.Full(
            repository,
            dotnet,
            new TrustRoots(packagesRoot, netCoreRoot ?? Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repository),
            tempRoot: tempRoot,
            workingDirectory: workingDirectory);
    }

    // #1379: the request with the run's own temp root (Trust.RunTempRoot) set, the way the graph read hands Prepare a
    // sub-root of it.
    private BuildRequest RequestWithRunTempRoot(string packagesRoot, string runTempRoot)
    {
        string dotnet = RealPackages.RealDotnet();
        return BuildRequestBuilder.Full(
            _repository,
            dotnet,
            new TrustRoots(packagesRoot, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, _repository) { RunTempRoot = runTempRoot });
    }

    // #1379: a link parent/name to a directory outside $HOME (<root>/outside-name); returns the link's path.
    private string LinkOut(string parent, string name) =>
        Directory.CreateSymbolicLink(Path.Combine(parent, name), Directory.CreateDirectory(Path.Combine(_root, "outside-" + name)).FullName).FullName;

    internal static void WriteFile(string path, string content)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("the path has no directory: " + path);
        _ = Directory.CreateDirectory(directory);
        File.WriteAllText(path, content);
    }

    private static void MakeFifo(string path)
    {
        System.Diagnostics.ProcessStartInfo startInfo = new("mkfifo") { UseShellExecute = false };
        startInfo.ArgumentList.Add(path);
        using System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("mkfifo did not start.");
        mkfifo.WaitForExit();
        Assert.Equal(0, mkfifo.ExitCode);
    }

    // The resolved bwrap of this host, when it carries the R2' overlay: the same resolved decision path production
    // feeds the plan (#951), gated on the version half (`bwrap --version` >= 0.11.0) and the setup probe of the
    // directory the row will overlay. Where either half answers no, the run takes the empty-throwaway fallback - the
    // overlay rows say nothing there and skip with the reason named.
    private string RequireOverlayCapableBubblewrap(string overlayDirectory)
    {
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(_repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host.");
        string bubblewrap = resolution.Path;
        Assert.SkipUnless(
            BuildSandboxProbe.SupportsTmpOverlay(bubblewrap) && BuildSandboxProbe.TmpOverlayProbeSucceeds(bubblewrap, overlayDirectory),
            "this host's bwrap predates the http-cache overlay (0.11.0) or fails its setup probe; the run takes the empty-throwaway fallback.");
        return bubblewrap;
    }

    // A fake bwrap the R2' gates start exactly where production would start the resolved decision path: a script that
    // answers `bwrap --version` - or fails the probe - as the row needs, written once before any child starts.
    private string FakeBwrap(string body)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "bwrap-" + Guid.NewGuid().ToString("N"))).FullName;
        string path = Path.Combine(directory, "bwrap");
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private static void RestoreMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, mode);
    }

    // The socket rows bind Unix sockets under the fixture home, and a socket path caps at 107 bytes (sun_path): under a
    // long TMPDIR the bind fails before the row tests anything. On Linux the fixture root therefore sits directly under
    // /tmp, owner-only, with a fresh name; Dispose removes it as before.
    internal static string ShortRoot()
    {
        if (!OperatingSystem.IsLinux())
        {
            return Directory.CreateTempSubdirectory("sy11a-restorehome-").FullName;
        }

        return Directory.CreateDirectory(
            Path.Combine("/tmp", "sy11a-rh-" + Guid.NewGuid().ToString("N")),
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
    }

    // The #1415 refusal: `resolves` names the spelling and its real path; the root is worded apart from the sources (it is
    // never bound itself), and plan time names its own remedy apart from the rechecks'.
    internal static void AssertThrowawayRefusal(BuildSandboxException exception, string resolves, bool root, bool planTime)
    {
        Assert.Contains(resolves + "; " + (root ? ThrowawayRootUse : ThrowawaySourceUse) + ", ", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(root ? ThrowawaySourceUse : ThrowawayRootUse, exception.Message, StringComparison.Ordinal);
        Assert.Contains(planTime ? PlanTimeRemedy : RecheckRemedy, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(planTime ? RecheckRemedy : PlanTimeRemedy, exception.Message, StringComparison.Ordinal);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox's $HOME and the validator's type walk are Linux only.");
}
