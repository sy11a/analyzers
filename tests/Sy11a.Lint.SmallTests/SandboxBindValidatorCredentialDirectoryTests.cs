using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #491: a feed or config path that resolves, after links, into a well-known credential directory under $HOME is a
/// sandbox problem (SY-SANDBOX); look-alike names are not. The throwaway $HOME lives OUTSIDE the tmpfs mounts (/tmp, /run), where rule 1 drops every candidate: the refusal must therefore run before it.
/// The test gate runs the host sandboxed with a read-only $HOME, but the test project's output directory (the sandbox's working directory) is a writable tmp-overlay there, so that is the first choice;
/// when it lies under a tmpfs mount, the user's cache directory (writable outside the sandbox) takes over.
/// </summary>
public sealed class SandboxBindValidatorCredentialDirectoryTests : IDisposable
{
    private readonly string _root = Path.Combine(ParentOutsideTmpfs(), "sy11a-bindcred-" + Guid.NewGuid().ToString("N"));
    private readonly string _home;

    public SandboxBindValidatorCredentialDirectoryTests() =>
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;

    private static string ParentOutsideTmpfs()
    {
        string output = Path.GetFullPath(AppContext.BaseDirectory);
        bool underTmpfs = output.StartsWith("/tmp/", StringComparison.Ordinal)
            || output.StartsWith("/run/", StringComparison.Ordinal);
        return underTmpfs
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache")
            : output;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    public static readonly TheoryData<string> CredentialDirectories =
    [
        ".ssh",
        ".gnupg",
        ".aws",
        ".azure",
        ".kube",
        ".docker",
        ".config/gh",
    ];

    [Theory]
    [MemberData(nameof(CredentialDirectories))]
    public void FeedInACredentialDirectory_Throws(string relative)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string directory = Directory.CreateDirectory(Path.Combine(_home, relative, "feed")).FullName;

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([directory], _home));

        Assert.Contains(directory, ex.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, relative), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCredentialDirectoryItself_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string directory = Directory.CreateDirectory(Path.Combine(_home, ".ssh")).FullName;

        _ = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([directory], _home));
    }

    [Fact]
    public void ConfigFileInsideAwsDirectory_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string config = Path.Combine(Directory.CreateDirectory(Path.Combine(_home, ".aws")).FullName, "NuGet.config");
        File.WriteAllText(config, "<configuration />");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([config], _home));

        Assert.Contains(config, ex.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, ".aws"), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FeedReachingACredentialDirectoryThroughALink_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string secret = Directory.CreateDirectory(Path.Combine(_home, ".gnupg", "feed")).FullName;
        string link = Path.Combine(_root, "innocent");
        _ = Directory.CreateSymbolicLink(link, secret);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([link], _home));

        Assert.Contains("in the credential directory", ex.Message, StringComparison.Ordinal);
        Assert.Contains(link, ex.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, ".gnupg"), ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".sshx")]
    [InlineData(".config/ghx")]
    [InlineData("notes/.ssh-backup")]
    [InlineData("notes")]
    public void LookAlikeNames_AreNotRefused(string relative)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string directory = Directory.CreateDirectory(Path.Combine(_home, relative)).FullName;

        IReadOnlyList<string> kept = SandboxBindValidator.Validate([directory], _home);

        Assert.Empty(kept);
    }

    [Fact]
    public void UnresolvableFeedPath_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string a = Path.Combine(_root, "loop-a");
        string b = Path.Combine(_root, "loop-b");
        _ = Directory.CreateSymbolicLink(a, b);
        _ = Directory.CreateSymbolicLink(b, a);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([a], _home));

        Assert.Contains("cannot be resolved", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorOfACredentialDirectory_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string config = Directory.CreateDirectory(Path.Combine(_home, ".config", "gh")).Parent!.FullName;

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([config], _home));

        Assert.Contains(config, ex.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_home, ".config", "gh"), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeItself_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        _ = Directory.CreateDirectory(Path.Combine(_home, ".ssh"));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([_home], _home));

        Assert.Contains("contains the credential directory", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FilesystemRoot_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate(["/"], _home));

        Assert.Contains("filesystem root", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LinkToHome_Throws()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        _ = Directory.CreateDirectory(Path.Combine(_home, ".aws"));
        string link = Path.Combine(_root, "to-home");
        _ = Directory.CreateSymbolicLink(link, _home);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([link], _home));

        Assert.Contains("contains the credential directory", ex.Message, StringComparison.Ordinal);
        Assert.Contains(link, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LinkUnderTmpIntoACredentialDirectory_IsRefusedByTheCredentialRule()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string secret = Directory.CreateDirectory(Path.Combine(_home, ".kube", "feed")).FullName;
        string link = Path.Combine("/tmp", "sy11a-bindcred-link-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateSymbolicLink(link, secret);
        try
        {
            BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([link], _home));

            Assert.Contains("in the credential directory", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(link);
        }
    }

    [Fact]
    public void ValidateWithoutAHomeArgument_UsesTheEnvironmentHome()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        string? home = HomeCredentialDirectories.HomeFromEnvironment();
        Assert.SkipWhen(home is null, "$HOME is unset or not absolute.");
        string feed = Path.Combine(home, ".ssh", "sy11a-no-such-feed");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([feed]));

        Assert.Contains("in the credential directory", ex.Message, StringComparison.Ordinal);
        Assert.Empty(SandboxBindValidator.Validate(["/usr/lib"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative/home")]
    public void HomeThatIsUnsetOrNotAbsolute_IsNull(string? raw) => Assert.Null(HomeCredentialDirectories.HomeFrom(raw));

    [Fact]
    public void AbsoluteHome_IsNormalized() => Assert.Equal("/home/u", HomeCredentialDirectories.HomeFrom("/home/u/"));
}
