using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using System.Xml.Linq;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.Tests;

/// <summary>
/// <c>sy11a-lint bump &lt;version&gt; [target]</c> (R-043) through the real tool process. The install runs the trusted dotnet,
/// which is always the install running sy11a-lint (no fake can take its place), so every run is isolated instead: HOME is a
/// directory of the test (the template store is $HOME/.templateengine; DOTNET_CLI_HOME is not forwarded to the install), the
/// repository's nuget.config clears every source but a local folder, and the proxies point at nothing. The user's own
/// template store and the network are never touched.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BumpCommandTests : IDisposable
{
    private const string OldVersion = "0.1.0";
    private const string DeadProxy = "http://127.0.0.1:1";

    private readonly string _wrapper = Directory.CreateTempSubdirectory("sy11a-bump-").FullName;
    private readonly string _home;
    private readonly string _feed;
    private readonly string _packages;
    private readonly string _repo;

    public BumpCommandTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_wrapper, "home")).FullName;
        _feed = Directory.CreateDirectory(Path.Combine(_wrapper, "feed")).FullName;
        _packages = Directory.CreateDirectory(Path.Combine(_wrapper, "packages")).FullName;
        _repo = Directory.CreateDirectory(Path.Combine(_wrapper, "repo")).FullName;
        File.WriteAllText(Path.Combine(_repo, "nuget.config"), LocalFeedConfig(_feed));
    }

    // A nuget.config that clears every source but the local folder <feed>.
    private static string LocalFeedConfig(string feed)
    {
        XElement source = new("add", new XAttribute("key", "local"), new XAttribute("value", feed));
        return new XElement("configuration", new XElement("packageSources", new XElement("clear"), source)).ToString();
    }

    private static string Version => AuditedSdk.PackageVersion;

    private string PropsPath => Path.Combine(_repo, "Directory.Packages.props");

    private string InstalledPackage => StorePackage(Version);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_wrapper, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Props(string version)
    {
        return $"""
            <Project>
              <ItemGroup>
                <PackageVersion Include="Meziantou.Analyzer" Version="[2.0.1]" />
                <PackageVersion Include="Sy11a.Analyzers" Version="{version}" />
              </ItemGroup>
            </Project>

            """;
    }

    private static byte[] Encoded(string text, bool bom)
        => [.. new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom).GetPreamble(), .. Encoding.UTF8.GetBytes(text)];

    // The template package Sy11a.Templates <version> as the isolated template store holds it once installed.
    private string StorePackage(string version) => Path.Combine(_home, ".templateengine", "packages", $"Sy11a.Templates.{version}.nupkg");

    // Bumps the repository pinned at OldVersion to the tool's version when the feed lacks Sy11a.Templates <version>: the run
    // must exit 2 with dotnet new's own message and leave Directory.Packages.props byte-identical.
    private async Task<ToolRun> BumpWithFailingInstallAsync(bool bom)
    {
        byte[] before = await WritePropsAsync(bom);

        ToolRun run = await RunAsync(["bump", Version, _repo], IsolatedEnvironment());

        // The pin first: whatever else failed, Directory.Packages.props must not have changed.
        Assert.Equal(before, await File.ReadAllBytesAsync(PropsPath, TestContext.Current.CancellationToken));
        run.AssertExit(2);
        AssertDotnetNewCouldNotInstall(run.Stderr, Version);
        Assert.DoesNotContain("Sy11a.Analyzers " + OldVersion + " ->", run.Stdout, StringComparison.Ordinal);
        return run;
    }

    // dotnet new's own refusal of a package it cannot install: SDK 10 spells the package `Sy11a.Templates::<version>`, SDK 11
    // `Sy11a.Templates@<version>`.
    private static void AssertDotnetNewCouldNotInstall(string stderr, string version)
    {
        Assert.True(
            stderr.Contains($"Sy11a.Templates::{version} could not be installed", StringComparison.Ordinal)
                || stderr.Contains($"Sy11a.Templates@{version} could not be installed", StringComparison.Ordinal),
            $"dotnet new's message that Sy11a.Templates {version} could not be installed is missing from:{Environment.NewLine}{stderr}");
    }

    // Installs Sy11a.Templates <version> from the local feed into the isolated store, as a user's earlier bump would have.
    private async Task InstallFromFeedAsync(string version)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(_repo, ["new", "install", $"Sy11a.Templates@{version}"]);
        ChildProcess.SetDotnetEnvironment(startInfo, IsolatedEnvironment());
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo, "dotnet new install", TierTimeout.CommandBound, TestContext.Current.CancellationToken);
        Assert.True(exitCode is 0, $"the setup install of Sy11a.Templates {version} failed:{Environment.NewLine}{output}{error}");
    }

    private Dictionary<string, string> IsolatedEnvironment()
    {
        return new(StringComparer.Ordinal)
        {
            ["HOME"] = _home,
            ["DOTNET_CLI_HOME"] = _home,

            // #1422: the gate admits a TMPDIR at or under /tmp or $HOME only.
            ["TMPDIR"] = Directory.CreateDirectory(Path.Combine(_home, "tmp")).FullName,
            ["NUGET_PACKAGES"] = _packages,
            ["HTTPS_PROXY"] = DeadProxy,
            ["HTTP_PROXY"] = DeadProxy,
            ["https_proxy"] = DeadProxy,
            ["http_proxy"] = DeadProxy,
            ["NO_PROXY"] = "127.0.0.1,localhost",
            ["no_proxy"] = "127.0.0.1,localhost",
        };
    }

    private async Task<byte[]> WritePropsAsync(bool bom)
    {
        byte[] bytes = Encoded(Props(OldVersion), bom);
        await File.WriteAllBytesAsync(PropsPath, bytes, TestContext.Current.CancellationToken);
        return bytes;
    }

    // A minimal template package Sy11a.Templates <version> in the local feed: one item template, nothing else.
    private void WriteTemplatePackage(string version)
    {
        using ZipArchive zip = ZipFile.Open(Path.Combine(_feed, $"Sy11a.Templates.{version}.nupkg"), ZipArchiveMode.Create);
        WriteEntry(zip, "Sy11a.Templates.nuspec", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>Sy11a.Templates</id>
                <version>{version}</version>
                <authors>test</authors>
                <description>test</description>
                <packageTypes>
                  <packageType name="Template" />
                </packageTypes>
              </metadata>
            </package>
            """);
        WriteEntry(zip, "content/fake/.template.config/template.json", """
            {"author":"test","identity":"Sy11a.Tests.BumpFake","name":"bump fake","shortName":"sy11a-bump-fake","tags":{"type":"item"}}
            """);
        WriteEntry(zip, "content/fake/Fake.txt", "fake");
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        using StreamWriter writer = new(zip.CreateEntry(name).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    [Fact]
    public async Task VersionOtherThanTheToolsOwn_ExitsTwoWithTheUpdateHintAndLeavesThePinAsync()
    {
        byte[] before = await WritePropsAsync(bom: false);
        const string other = "999.0.0";

        ToolRun run = await RunAsync(["bump", other, _repo], IsolatedEnvironment());

        run.AssertExit(2);
        Assert.Contains($"this sy11a-lint is {Version}; update it to {other} first", run.Stderr, StringComparison.Ordinal);
        Assert.Contains($"dotnet tool update -g Sy11a.Lint --version {other}", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(PropsPath, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(_home, ".templateengine")), "no install may run." + Environment.NewLine + run.Describe());
    }

    [Fact]
    public async Task NoPackagesPropsAboveTheTarget_ExitsTwoAsync()
    {
        string target = Directory.CreateDirectory(Path.Combine(_repo, "src", "App")).FullName;
        for (DirectoryInfo? directory = new(target); directory is not null; directory = directory.Parent)
        {
            Assert.SkipWhen(
                File.Exists(Path.Combine(directory.FullName, "Directory.Packages.props")),
                $"the temp directory has a Directory.Packages.props above it ({directory.FullName}).");
        }

        ToolRun run = await RunAsync(["bump", Version, target], IsolatedEnvironment());

        run.AssertExit(2);
        Assert.Contains($"no Directory.Packages.props found above {target}", run.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_home, ".templateengine")), "no install may run." + Environment.NewLine + run.Describe());
    }

    [Fact]
    public async Task PropsWithoutThePin_ExitsTwoNamingTheFileAndLeavesItAsync()
    {
        const string text = "<Project><ItemGroup><PackageVersion Include=\"Meziantou.Analyzer\" Version=\"[2.0.1]\" /></ItemGroup></Project>\n";
        await File.WriteAllTextAsync(PropsPath, text, TestContext.Current.CancellationToken);

        ToolRun run = await RunAsync(["bump", Version, _repo], IsolatedEnvironment());

        run.AssertExit(2);
        Assert.Contains($"no PackageVersion or GlobalPackageReference element for Sy11a.Analyzers in {PropsPath}", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(text, await File.ReadAllTextAsync(PropsPath, TestContext.Current.CancellationToken), StringComparer.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_home, ".templateengine")), "no install may run." + Environment.NewLine + run.Describe());
    }

    [Fact]
    public async Task FailedTemplateInstallAndFailedReinstall_ExitsTwoSayingNoTemplatesAreInstalledAndLeavesThePinAsync()
    {
        // The local feed is empty, as if it were dead: neither Sy11a.Templates <version> nor the pinned one can be installed.
        ToolRun run = await BumpWithFailingInstallAsync(bom: true);

        AssertDotnetNewCouldNotInstall(run.Stderr, OldVersion);
        Assert.Contains(
            $"sy11a-lint: Sy11a.Templates {Version} could not be installed, and reinstalling {OldVersion} failed too; no Sy11a templates are installed (dotnet new install Sy11a.Templates@{OldVersion})",
            run.Stderr,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedTemplateInstall_ReinstallsThePinnedTemplatesAndLeavesThePinAsync()
    {
        // The store has the pinned templates; the feed has them too, but not Sy11a.Templates <version>.
        WriteTemplatePackage(OldVersion);
        await InstallFromFeedAsync(OldVersion);

        ToolRun run = await BumpWithFailingInstallAsync(bom: false);

        Assert.Contains(
            $"sy11a-lint: Sy11a.Templates {Version} could not be installed; reinstalled Sy11a.Templates {OldVersion}, the version Directory.Packages.props still pins",
            run.Stderr,
            StringComparison.Ordinal);
        Assert.DoesNotContain("failed too", run.Stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(StorePackage(OldVersion)), $"Sy11a.Templates {OldVersion} is not in the isolated template store again." + Environment.NewLine + run.Describe());
        Assert.False(File.Exists(InstalledPackage), $"Sy11a.Templates {Version} is in the isolated template store." + Environment.NewLine + run.Describe());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SuccessfulTemplateInstall_RewritesThePinKeepingTheBomAndInstallsTheTemplatesAsync(bool bom)
    {
        WriteTemplatePackage(Version);
        _ = await WritePropsAsync(bom);
        string target = Directory.CreateDirectory(Path.Combine(_repo, "src")).FullName;

        ToolRun run = await RunAsync(["bump", Version, target], IsolatedEnvironment());

        // The final check --full of the project-less repository is not asserted here: the bump is done once the pin is
        // written, and what the check reports for an empty repository is the check command's business.
        byte[] actual = await File.ReadAllBytesAsync(PropsPath, TestContext.Current.CancellationToken);
        Assert.True(
            Encoded(Props(Version), bom).SequenceEqual(actual),
            "Directory.Packages.props is not the old text with only the pin changed." + Environment.NewLine + run.Describe());
        Assert.Contains($"sy11a-lint: Sy11a.Analyzers {OldVersion} -> {Version} in {PropsPath}", run.Stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(InstalledPackage), $"Sy11a.Templates {Version} is not in the isolated template store." + Environment.NewLine + run.Describe());
    }

    // #880's review: the rewritten pin goes through the shared link-safe
    // write, and the walk of the way refuses a link at the props file
    // itself — the bump ends with exit 2 and the one wording of every
    // gate, and the file the link names is left as it was: the pin of the
    // original is not rewritten through the link.
    [Fact]
    public async Task APropsFileThatIsALink_IsRefusedAndTheOriginalIsUntouchedAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");
        WriteTemplatePackage(Version);
        string original = Path.Combine(_wrapper, "original-props.xml");
        byte[] before = Encoded(Props(OldVersion), bom: false);
        await File.WriteAllBytesAsync(original, before, TestContext.Current.CancellationToken);
        _ = File.CreateSymbolicLink(PropsPath, original);

        ToolRun run = await RunAsync(["bump", Version, _repo], IsolatedEnvironment());

        // #1220: the link is refused already by the link-safe READ, before any install runs, so the target is never read
        // through the link either.
        run.AssertExit(2);
        Assert.Contains($"could not read {PropsPath}: {PropsPath} is a symbolic link", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(original, TestContext.Current.CancellationToken));
        Assert.NotNull(new FileInfo(PropsPath).LinkTarget);
        Assert.False(Directory.Exists(Path.Combine(_home, ".templateengine")), "no install may run." + Environment.NewLine + run.Describe());
    }

    // #1220 item 10: a FIFO planted at Directory.Packages.props used to block the bump in its first read, before any
    // refusal. The link-safe read refuses it by its kind without opening it: exit 2 naming the file, no install, no hang
    // (the tool run's own time bound is the hang's failure).
    [Fact]
    public async Task APropsFileThatIsAFifo_IsRefusedWithoutBlockingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The FIFO row needs Linux's mkfifo.");
        await SelectionRunDirectoryLinkTests.MakeFifoAsync(PropsPath);

        ToolRun run = await RunAsync(["bump", Version, _repo], IsolatedEnvironment());

        run.AssertExit(2);
        Assert.Contains($"could not read {PropsPath}: it is a FIFO, not a regular file", run.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_home, ".templateengine")), "no install may run." + Environment.NewLine + run.Describe());
    }
}
