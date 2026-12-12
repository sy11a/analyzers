using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The security check on the sandbox's extra read-only binds (decision 0009): only paths strictly below the tmpfs mounts are
/// kept, a path that is not plausible NuGet input, a link, a host Unix socket or an uninspectable path is a sandbox problem. Real directories under /tmp; Linux only,
/// because the mounts and /proc/net/unix are.
/// </summary>
public sealed class SandboxBindValidatorTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-bindval-" + Guid.NewGuid().ToString("N"));

    public SandboxBindValidatorTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void PathOutsideTheMounts_IsDropped()
    {
        RequireLinux();

        IReadOnlyList<string> kept = SandboxBindValidator.Validate(["/usr/lib", "/tmpfoo/x", "/var/tmp/x", "/runx/y", "/run-x/user/y"]);

        Assert.Empty(kept);
    }

    [Fact]
    public void TheMountItself_IsDropped()
    {
        RequireLinux();

        IReadOnlyList<string> kept = SandboxBindValidator.Validate(["/tmp", "/tmp/", "/run", "/run/"]);

        Assert.Empty(kept);
    }

    // #1465: the closed tmpfs covers all of /run, so a candidate anywhere under it is refused, existing or not (the Docker,
    // libvirt and system D-Bus sockets sit there, never NuGet input) - with the /run wording outside /run/user ...
    [Theory]
    [InlineData("/run/docker")]
    [InlineData("/run/docker.sock")]
    [InlineData("/run/libvirt/feed")]
    [InlineData("/run/user")]
    [InlineData("/run/userx/y")]
    [InlineData("/run/systemd/resolve/../../dbus")]
    public void ACandidateUnderRunOutsideRunUser_IsRefusedAsTheHostsRuntimeState(string candidate)
    {
        RequireLinux();
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([candidate]));

        Assert.Equal(
            $"sandbox read-only path {full} is under /run, which holds the host's runtime state (Docker, libvirt, system D-Bus sockets), not NuGet input (decision 0009, #1465)",
            ex.Message);
    }

    // ... and the /run/user wording byte for byte under /run/user (the refusal before #1465).
    [Theory]
    [InlineData("/run/user/1000/feed")]
    [InlineData("/run/user/0/NuGet.config")]
    public void ACandidateUnderRunUser_KeepsTheRunUserRefusal(string candidate)
    {
        RequireLinux();

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([candidate]));

        Assert.Equal($"sandbox read-only path {candidate} is under /run/user, which holds per-user runtime state, not NuGet input", ex.Message);
    }

    [Fact]
    public void CleanDirectoryUnderTmp_IsKept()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        File.WriteAllText(Path.Combine(feed, "a.nupkg"), "x");
        string config = Path.Combine(_root, "NuGet.config");
        File.WriteAllText(config, "<configuration />");

        IReadOnlyList<string> kept = SandboxBindValidator.Validate(["/usr/lib", feed, config]);

        Assert.Equal([feed, config], kept);
    }

    [Fact]
    public void RelativeSegmentsAreResolvedBeforeTheMountTest()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;

        IReadOnlyList<string> kept = SandboxBindValidator.Validate([Path.Combine(_root, "other", "..", "feed"), "/tmp/../usr/lib"]);

        Assert.Equal([feed], kept);
    }

    [Fact]
    public void DirectoryThatIsALink_Throws()
    {
        RequireLinux();
        string real = Directory.CreateDirectory(Path.Combine(_root, "real")).FullName;
        string link = Path.Combine(_root, "link");
        _ = Directory.CreateSymbolicLink(link, real);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([link]));

        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
        Assert.Contains(link, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PathPassingThroughALinkedDirectory_Throws()
    {
        RequireLinux();
        string real = Directory.CreateDirectory(Path.Combine(_root, "real", "feed")).FullName;
        string link = Path.Combine(_root, "link");
        _ = Directory.CreateSymbolicLink(link, Path.GetDirectoryName(real)!);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([Path.Combine(link, "feed")]));

        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FileThatIsALink_Throws()
    {
        RequireLinux();
        string real = Path.Combine(_root, "real.config");
        File.WriteAllText(real, "<configuration />");
        string link = Path.Combine(_root, "NuGet.config");
        _ = File.CreateSymbolicLink(link, real);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([link]));

        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KnownBuildFileUnderTmp_IsKept()
    {
        RequireLinux();
        string props = Path.Combine(_root, "Directory.Build.props");
        File.WriteAllText(props, "<Project />");

        IReadOnlyList<string> kept = SandboxBindValidator.Validate([props]);

        Assert.Equal([props], kept);
    }

    [Theory]
    [InlineData("krb5cc_1000")]
    [InlineData("auth.json")]
    [InlineData("nuget.config.bak")]
    public void RegularFileUnderTmpWithAnotherName_Throws(string name)
    {
        RequireLinux();
        string file = Path.Combine(_root, name);
        File.WriteAllText(file, "secret");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([file]));

        Assert.Contains("not a NuGet feed directory", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingPathUnderTmp_IsDroppedWithoutThrowing()
    {
        RequireLinux();

        IReadOnlyList<string> kept = SandboxBindValidator.Validate([Path.Combine(_root, "missing-feed"), Path.Combine(_root, "NuGet.config")]);

        Assert.Empty(kept);
    }

    // #486-4 / #550-1: a directory on the path, or the entry itself, that any account can write to is planted-input
    // territory and refused (SY-SANDBOX); the sticky /tmp itself is never judged.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public void FeedOrFileThatEveryAccountCanWrite_Throws(bool directory)
    {
        RequireLinux();
        string entry = directory
            ? Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName
            : Path.Combine(_root, "NuGet.config");
        if (!directory)
        {
            File.WriteAllText(entry, "<configuration />");
        }

        File.SetUnixFileMode(entry, EveryAccountCanWrite);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([entry]));

        Assert.Contains("writable by every account", ex.Message, StringComparison.Ordinal);
        Assert.Contains(entry, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void DirectoryOnThePathThatEveryAccountCanWrite_ThrowsNamingTheDirectory()
    {
        RequireLinux();
        string open = Directory.CreateDirectory(Path.Combine(_root, "open")).FullName;
        string feed = Directory.CreateDirectory(Path.Combine(open, "feed")).FullName;
        File.SetUnixFileMode(open, EveryAccountCanWrite);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([feed]));

        Assert.Contains($"(the directory {open})", ex.Message, StringComparison.Ordinal);
        Assert.Contains("writable by every account", ex.Message, StringComparison.Ordinal);
    }

    // The tool-created policy binds (#550-4): same checks without the plausibility rule.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ToolCreatedPathThatEveryAccountCanWrite_Throws()
    {
        RequireLinux();
        string directory = Directory.CreateDirectory(Path.Combine(_root, "profile")).FullName;
        File.SetUnixFileMode(directory, EveryAccountCanWrite);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.ValidateToolCreated([directory]));

        Assert.Contains("writable by every account", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolCreatedPathThatIsALink_Throws()
    {
        RequireLinux();
        string real = Directory.CreateDirectory(Path.Combine(_root, "real")).FullName;
        string link = Path.Combine(_root, "link");
        _ = Directory.CreateSymbolicLink(link, real);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.ValidateToolCreated([link]));

        Assert.Contains("link", ex.Message, StringComparison.Ordinal);
    }

    // An inject file has no build-input name: the plausibility rule does not apply, a clean file passes.
    [Fact]
    public void ToolCreatedCleanFileWithAnyName_PassesAndMissingOrOutsidePathsAreLeftAlone()
    {
        RequireLinux();
        string inject = Path.Combine(_root, "inject-4f2a.props");
        File.WriteAllText(inject, "<Project />");

        SandboxBindValidator.ValidateToolCreated([inject, Path.Combine(_root, "missing"), "/usr/lib"]);
    }

    // #1220 item 2: the ownership rule reaches inside a bound feed, not only down to it.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void FeedHoldingASubdirectoryEveryAccountCanWrite_ThrowsNamingTheEntry()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        string sub = Directory.CreateDirectory(Path.Combine(feed, "sub")).FullName;
        File.SetUnixFileMode(sub, EveryAccountCanWrite);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([feed]));

        Assert.Contains("holds an entry another account owns or can write to", ex.Message, StringComparison.Ordinal);
        Assert.Contains(sub, ex.Message, StringComparison.Ordinal);
    }

    // N13 slice E: the entry name in the refusal is attacker-chosen, so a backtick (it would close an inline code span) and a
    // bidi override (it would reorder the text) are written as \uXXXX, never raw. (A newline cannot get through: the refusal
    // names the first line of the find output, and the line split cuts there.)
    [Theory]
    [InlineData("bad`name", "bad\\u0060name")]
    [InlineData("bad\u202Ename", "bad\\u202Ename")]
    [UnsupportedOSPlatform("windows")]
    public void FeedHoldingAnEntryWithAHostileName_ThrowsNamingItEscaped(string name, string escaped)
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        string sub = Directory.CreateDirectory(Path.Combine(feed, name)).FullName;
        File.SetUnixFileMode(sub, EveryAccountCanWrite);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([feed]));

        Assert.Contains(Path.Combine(feed, escaped), ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(name, ex.Message, StringComparison.Ordinal);
    }

    // The type walk's find cannot read a directory of the feed (no permission at all) and exits nonzero with no match: the
    // fail-closed "cannot be inspected" carries find's stderr, whose path is attacker-chosen, so its backtick is written as
    // \u0060, never raw.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void FeedHoldingADirectoryFindCannotRead_ThrowsCarryingFindsStderrEscaped()
    {
        RequireLinux();
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process reads a directory whatever its mode");
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        string sealedDirectory = Directory.CreateDirectory(Path.Combine(feed, "seal`ed")).FullName;
        File.SetUnixFileMode(sealedDirectory, UnixFileMode.None);
        try
        {
            BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([feed]));

            Assert.StartsWith($"sandbox read-only path {feed} cannot be inspected: find exited 1: ", ex.Message, StringComparison.Ordinal);
            Assert.Contains("seal\\u0060ed", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("seal`ed", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(sealedDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void FeedHoldingADeepFileEveryAccountCanWrite_Throws()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(feed, "a", "b")).FullName;
        string package = Path.Combine(nested, "x.nupkg");
        File.WriteAllText(package, "x");
        File.SetUnixFileMode(package, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.ValidateToolCreated([feed]));

        Assert.Contains(package, ex.Message, StringComparison.Ordinal);
    }

    // A link's own mode is always 0777: only its owner counts, so a link inside a feed is no ownership finding.
    [Fact]
    public void FeedHoldingALink_IsKept()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        _ = File.CreateSymbolicLink(Path.Combine(feed, "link.nupkg"), "/nowhere");

        Assert.Equal([feed], SandboxBindValidator.Validate([feed]));
    }

    [Fact]
    public void ContentsWalk_AllowsTheGroupWriteBitOfThePrivateGroupOnly()
    {
        IReadOnlyList<string> withGroup = TrustedFind.ContentsOwnershipArguments("/tmp/feed", 1000, 1000);
        IReadOnlyList<string> withoutGroup = TrustedFind.ContentsOwnershipArguments("/tmp/feed", 1000, privateGroupId: null);

        Assert.Equal(
            ["/tmp/feed", "-mindepth", "1", "(", "(", "!", "-uid", "1000", "!", "-uid", "0", ")", "-o",
                "(", "!", "-type", "l", "(", "-perm", "-0002", "-o", "(", "-perm", "-0020", "!", "-gid", "1000", ")", ")", ")", ")",
                "-print", "-quit",
            ],
            withGroup);
        Assert.DoesNotContain("-gid", withoutGroup, StringComparer.Ordinal);
        Assert.DoesNotContain("-user", withGroup, StringComparer.Ordinal);
        Assert.DoesNotContain("-group", withGroup, StringComparer.Ordinal);
        Assert.Contains("-0020", withoutGroup, StringComparer.Ordinal);
    }

    private const UnixFileMode EveryAccountCanWrite =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tmpfs mounts and /proc/net/unix are Linux only.");
}
