using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The profile package (0006 step 4 plan items 10 to 15, S3h): restored into a fresh &lt;tempRoot&gt;/profile on every run,
/// then the manifest, the policy version and the guard. The `dotnet` is a fake whose restore copies a local "feed" folder
/// into the -p:RestorePackagesPath the gate passes, so nothing touches the network or the user's packages folder.
/// </summary>
[Collection(InjectPackagesRestoreTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class ProfilePackageTests : IDisposable
{
    private const string Id = "Acme.Profile";

    private const string Version = "1.2.3";

    private const string Reason = "# house: why";

    private const string ValidConfig = Reason + "\ndotnet_diagnostic.IDE0008.severity = none\n" + Reason + "\ndotnet_diagnostic.CA2100.severity = error\ncsharp_style_var_elsewhere = true\n";

    private const string PolicyConfig = "is_global = true\nglobal_level = 100\ndotnet_analyzer_diagnostic.severity = error\ndotnet_diagnostic.CA2100.severity = error\n";

    private static readonly WorkspaceProfile _profile = new(Id, Version);

    private readonly InjectLayout _layout = new("sy11a-profilepkg-");

    private readonly string _feed;

    private readonly string _fakeDirectory;

    private readonly string _dotnet;

    private readonly string _policyPath;

    public ProfilePackageTests()
    {
        _feed = Directory.CreateDirectory(Path.Combine(_layout.Base, "feed")).FullName;
        _fakeDirectory = Directory.CreateDirectory(Path.Combine(_layout.Base, "fakebin")).FullName;
        _policyPath = Path.Combine(_layout.Base, "Sy11a.Analyzers.globalconfig");
        File.WriteAllText(_policyPath, PolicyConfig);
        _dotnet = FakeDotnets.Install(_fakeDirectory, $$"""
            if [ "$1" = restore ]; then
              echo "args=$* " >> "${0%/*}/restore.log"
              echo "http=$NUGET_HTTP_CACHE_PATH" >> "${0%/*}/restore.log"
              echo "plugins=$NUGET_PLUGINS_CACHE_PATH" >> "${0%/*}/restore.log"
              cp "${2%/*}/nuget.config" "${0%/*}/nuget.config.seen"
              cp "${2%/*}/sy11a-restore.csproj" "${0%/*}/restore.csproj.seen"
              [ -f "${0%/*}/restore-fails" ] && { echo "error NU1101: fake"; exit 1; }
              [ -f "${0%/*}/restore-produces-nothing" ] && exit 0
              for a in "$@"; do case "$a" in -p:RestorePackagesPath=*) root="${a#-p:RestorePackagesPath=}";; esac; done
              v=$(sed -n 's/.*Version="\[\(.*\)\]".*/\1/p' "${2%/*}/sy11a-restore.csproj" | tr 'A-Z' 'a-z')
              [ -f "${0%/*}/restore-plants-overlay-dir" ] && mkdir -p "$root/sy11a.profile.globalconfig"
              if [ -f "${0%/*}/restore-through-link" ]; then
                mkdir -p "$root/acme.profile/elsewhere"
                cp -R "{{_feed}}/." "$root/acme.profile/elsewhere/"
                ln -s elsewhere "$root/acme.profile/$v"
                exit 0
              fi
              mkdir -p "$root/acme.profile/$v"
              cp -R "{{_feed}}/." "$root/acme.profile/$v/"
            fi
            exit 0
            """);
        WriteFeed(Manifest(ProfileManifestVersion.MinimumPolicyVersion), ValidConfig);
    }

    private string PackagesRoot => Path.Combine(_layout.TempRoot, "profile");

    private string PackageDir => Path.Combine(PackagesRoot, "acme.profile", Version);

    private bool Restored => File.Exists(Path.Combine(_fakeDirectory, "restore.log"));

    public void Dispose() => _layout.Dispose();

    private static string Manifest(string policyVersion) => "{\"schemaVersion\":1,\"policyVersion\":\"" + policyVersion + "\"}";

    private void WriteFeed(string? manifest, string? globalConfig)
    {
        WriteOrDelete(Path.Combine(_feed, "sy11a-profile.json"), manifest);
        WriteOrDelete(Path.Combine(_feed, "profile.globalconfig"), globalConfig);
    }

    private static void WriteOrDelete(string path, string? content)
    {
        if (content is null)
        {
            File.Delete(path);
            return;
        }

        File.WriteAllText(path, content);
    }

    private async Task<(ProfilePackageFiles? Files, List<ToolProblem> Problems)> RunAsync(WorkspaceProfile? profile = null, string? packagesRoot = null)
    {
        List<ToolProblem> problems = [];
        string restoreDir = Directory.CreateDirectory(Path.Combine(_layout.TempRoot, "sy11a-profile-restore")).FullName;
        ProfilePackageFiles? files = await ProfilePackage.RestoreAndCheckAsync(
            profile ?? _profile,
            _policyPath,
            packagesRoot ?? PackagesRoot,
            _dotnet,
            restoreDir,
            ProfileManifestVersion.MinimumPolicyVersion,
            problems,
            TestContext.Current.CancellationToken);
        return (files, problems);
    }

    private async Task<ToolProblem> RefusedAsync(string id = ProfileProblemIds.Profile)
    {
        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync();

        Assert.Null(files);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal(id, problem.Id);
        return problem;
    }

    [Fact]
    public async Task AValidProfile_IsRestoredIntoTheRunsProfileFolderAndCheckedAsync()
    {
        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync();

        Assert.Empty(problems);
        Assert.NotNull(files);
        Assert.Equal(PackageDir, files.PackageDir);
        Assert.Equal(ValidConfig, files.GlobalConfigText);
    }

    [Fact]
    public async Task TheRestore_TargetsTheRunsProfileFolderAndMapsTheExactIdToTheSy11aFeedAsync()
    {
        _ = await RunAsync();

        string[] log = await File.ReadAllLinesAsync(Path.Combine(_fakeDirectory, "restore.log"), TestContext.Current.CancellationToken);
        Assert.Equal(3, log.Length);
        Assert.Contains("-p:RestorePackagesPath=" + PathHelper.ResolveFinal(PackagesRoot) + " ", log[0], StringComparison.Ordinal);
        Assert.Contains(" -p:RestoreNoHttpCache=true ", log[0], StringComparison.Ordinal);
        Assert.Contains(" -p:RestoreForce=true ", log[0], StringComparison.Ordinal);
        string restoreDir = Path.Combine(_layout.TempRoot, "sy11a-profile-restore") + Path.DirectorySeparatorChar;
        Assert.StartsWith("http=" + restoreDir, log[1], StringComparison.Ordinal);
        Assert.StartsWith("plugins=" + restoreDir, log[2], StringComparison.Ordinal);
        XElement config = XDocument.Load(Path.Combine(_fakeDirectory, "nuget.config.seen")).Root!;
        XElement[] mapped = [.. TrustedNuGetConfig.Section(config, "packageSourceMapping").Elements("packageSource")];
        Assert.Equal(["*"], Patterns(mapped, "nuget.org"));
        Assert.Equal([TrustedSources.Sy11aAnalyzersPackageId, Id], Patterns(mapped, "sy11a"));
        string project = await File.ReadAllTextAsync(Path.Combine(_fakeDirectory, "restore.csproj.seen"), TestContext.Current.CancellationToken);
        Assert.Contains("""<PackageDownload Include="Acme.Profile" Version="[1.2.3]" />""", project, StringComparison.Ordinal);
    }

    // NuGet versions are case-insensitive and NuGet lays the package out under the lowercased version: restore, package
    // folder and shape check all use that one lowercased form, so an uppercase prerelease is not refused.
    [Fact]
    public async Task AnUppercasePrerelease_IsRestoredAndCheckedUnderTheLowercasedVersionAsync()
    {
        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync(new WorkspaceProfile(Id, "1.0.0-Beta"));

        Assert.Empty(problems);
        Assert.NotNull(files);
        Assert.Equal(Path.Combine(PackagesRoot, "acme.profile", "1.0.0-beta"), files.PackageDir);
        Assert.Equal(ValidConfig, files.GlobalConfigText);
        string project = await File.ReadAllTextAsync(Path.Combine(_fakeDirectory, "restore.csproj.seen"), TestContext.Current.CancellationToken);
        Assert.Contains("""<PackageDownload Include="Acme.Profile" Version="[1.0.0-beta]" />""", project, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APackagesRootSpelledThroughALinkCycle_IsRefusedAsUnresolvableAndNothingIsRestoredAsync()
    {
        _ = LinkCycle.In(_layout.Base);

        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync(packagesRoot: Path.Combine(_layout.Base, "a", "profile"));

        Assert.Null(files);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-PACKAGES", problem.Id);
        Assert.Contains("cannot be resolved", problem.Message, StringComparison.Ordinal);
        Assert.False(Restored, "the restore must not run into an unresolved root.");
    }

    [Fact]
    public async Task APackageAlreadyInTheProfileFolder_IsRefusedWithoutARestoreAsync()
    {
        WriteFile(Path.Combine(PackageDir, "profile.globalconfig"), ValidConfig);

        ToolProblem problem = await RefusedAsync();

        Assert.Contains("has a pre-existing entry", problem.Message, StringComparison.Ordinal);
        Assert.False(Restored, "the restore must not run over a foreign entry.");
    }

    [Fact]
    public async Task AnyForeignFileInTheProfileFolder_IsRefusedAsync()
    {
        WriteFile(Path.Combine(PackagesRoot, "planted.txt"), "x");

        ToolProblem problem = await RefusedAsync();

        Assert.Contains("planted.txt", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheOverlayFileAloneInTheProfileFolder_IsToleratedAsync()
    {
        WriteFile(Path.Combine(PackagesRoot, ProfileOverlayWriter.OverlayFileName), "is_global = true\n");

        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync();

        Assert.Empty(problems);
        Assert.NotNull(files);
    }

    [Fact]
    public async Task ADirectoryWithTheOverlayName_IsRefusedWithoutARestoreAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(PackagesRoot, ProfileOverlayWriter.OverlayFileName));

        ToolProblem problem = await RefusedAsync();

        Assert.Contains("at the overlay name that is not a regular file", problem.Message, StringComparison.Ordinal);
        Assert.Contains(ProfileOverlayWriter.OverlayFileName, problem.Message, StringComparison.Ordinal);
        Assert.False(Restored, "the restore must not run over a planted overlay directory.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASymbolicLinkWithTheOverlayName_IsRefusedWithoutARestoreAsync(bool targetExists)
    {
        string target = Path.Combine(_layout.Base, "elsewhere.globalconfig");
        if (targetExists)
        {
            await File.WriteAllTextAsync(target, "is_global = true\n", TestContext.Current.CancellationToken);
        }

        _ = Directory.CreateDirectory(PackagesRoot);
        _ = File.CreateSymbolicLink(Path.Combine(PackagesRoot, ProfileOverlayWriter.OverlayFileName), target);

        ToolProblem problem = await RefusedAsync();

        Assert.Contains("at the overlay name that is not a regular file", problem.Message, StringComparison.Ordinal);
        Assert.Contains(ProfileOverlayWriter.OverlayFileName, problem.Message, StringComparison.Ordinal);
        Assert.False(Restored, "the restore must not run over a planted overlay link.");
    }

    // maintainer 2026-10-19: a copy planted in a packages folder outside the run's fresh profile folder (here the trust
    // packages root of the layout) is never read: a restore that leaves nothing is a packages problem, not a fallback.
    [Fact]
    public async Task APlantedCopyOutsideTheRunsProfileFolder_IsNeverReadAsync()
    {
        string planted = Path.Combine(_layout.Trust().PackagesRoot, "acme.profile", Version);
        WriteFile(Path.Combine(planted, "sy11a-profile.json"), Manifest(ProfileManifestVersion.MinimumPolicyVersion));
        WriteFile(Path.Combine(planted, "profile.globalconfig"), Reason + "\ndotnet_diagnostic.IDE0011.severity = none\n");
        await File.WriteAllTextAsync(Path.Combine(_fakeDirectory, "restore-produces-nothing"), string.Empty, TestContext.Current.CancellationToken);

        ToolProblem problem = await RefusedAsync("SY-PACKAGES");

        Assert.Contains("restore produced no package directory at " + PackageDir, problem.Message, StringComparison.Ordinal);
        Assert.True(Restored);
    }

    // #516 item 1: a folder planted in the shared (trust) packages folder with another profile is not used even though the
    // restore succeeds: the checked text is the feed's, and the restore target lies under the run's temp root, not the shared
    // folder.
    [Fact]
    public async Task APlantedFolderInTheSharedPackagesFolder_IsNotUsed_TheRunRestoresFromTheFeedIntoTheTempRootAsync()
    {
        string trustRoot = _layout.Trust().PackagesRoot;
        string planted = Path.Combine(trustRoot, "acme.profile", Version);
        WriteFile(Path.Combine(planted, "sy11a-profile.json"), Manifest(ProfileManifestVersion.MinimumPolicyVersion));
        WriteFile(Path.Combine(planted, "profile.globalconfig"), Reason + "\ndotnet_diagnostic.IDE0011.severity = none\n");

        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync();

        Assert.Empty(problems);
        Assert.NotNull(files);
        Assert.True(Restored, "the run did not restore from the feed");
        Assert.Equal(ValidConfig, files.GlobalConfigText);
        Assert.Equal(PackageDir, files.PackageDir);
        string[] log = await File.ReadAllLinesAsync(Path.Combine(_fakeDirectory, "restore.log"), TestContext.Current.CancellationToken);
        string target = PathHelper.ResolveFinal(PackagesRoot)!;
        Assert.Contains("-p:RestorePackagesPath=" + target + " ", log[0], StringComparison.Ordinal);
        Assert.True(TrustRoots.IsAtOrUnder(target, PathHelper.ResolveFinal(_layout.TempRoot)!), "the restore target is not under the temp root: " + target);
        Assert.DoesNotContain(PathHelper.ResolveFinal(trustRoot)!, log[0], StringComparison.Ordinal);
    }

    // #516 item 1: the restored folder lives under the run's temp root, so the teardown of the temp root (ProfileBuild's
    // finally) leaves no restored profile behind.
    [Fact]
    public async Task TheRestoredFolder_IsGoneOnceTheRunsTempRootIsDeletedAsync()
    {
        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync();
        Assert.Empty(problems);
        Assert.True(Directory.Exists(files!.PackageDir), "the restore left no package folder");

        WorkspaceTempRoot.Delete(_layout.TempRoot);

        Assert.False(Directory.Exists(files.PackageDir), "the restored folder survived the temp root's deletion");
        Assert.False(Directory.Exists(PackagesRoot), "the profile packages root survived the temp root's deletion");
    }

    [Fact]
    public async Task AFailedRestore_IsAPackagesProblemAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_fakeDirectory, "restore-fails"), string.Empty, TestContext.Current.CancellationToken);

        ToolProblem problem = await RefusedAsync("SY-PACKAGES");

        Assert.Contains("Acme.Profile 1.2.3", problem.Message, StringComparison.Ordinal);
        Assert.Contains("restore failed", problem.Message, StringComparison.Ordinal);
    }

    // The packages problem names the version as gate.json wrote it, not the lowercased form the restore uses.
    [Fact]
    public async Task AFailedRestore_NamesTheVersionAsGateJsonWroteItAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_fakeDirectory, "restore-fails"), string.Empty, TestContext.Current.CancellationToken);

        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync(new WorkspaceProfile(Id, "1.0.0-Beta"));

        Assert.Null(files);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-PACKAGES", problem.Id);
        Assert.StartsWith("Acme.Profile 1.0.0-Beta: ", problem.Message, StringComparison.Ordinal);
    }

    // A restored package whose folder is a link to another folder inside the profile folder passes the foreign-dir check
    // but misses the pinned shape: that is a trust problem (SY-TRUST), not a profile the operator can fix.
    [Fact]
    public async Task ARestoredPackageOffThePinnedShape_IsATrustProblemAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_fakeDirectory, "restore-through-link"), string.Empty, TestContext.Current.CancellationToken);

        ToolProblem problem = await RefusedAsync("SY-TRUST");

        Assert.Contains("is not the pinned location", problem.Message, StringComparison.Ordinal);
        Assert.True(Restored);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\"b")]
    public async Task AnIdOutsideTheGrammar_IsRefusedBeforeAnyRestoreAsync(string id)
    {
        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync(new WorkspaceProfile(id, Version));

        Assert.Null(files);
        Assert.Equal(ProfileProblemIds.Profile, Assert.Single(problems).Id);
        Assert.False(Restored);
    }

    // The maintainer's swap: whatever the feed now serves is restored and checked fresh, so a loosening profile is refused.
    [Theory]
    [InlineData(Reason + "\ndotnet_diagnostic.CA2100.severity = none\n", 2, "cannot change its severity from error to none")]
    [InlineData(Reason + "\ndotnet_diagnostic.CA1001.severity = warning\n", 2, "cannot change its severity from error to warning")]
    [InlineData("csharp_style_var_elsewhere = true\n[*.cs]\n", 2, "section headers")]
    [InlineData(Reason + "\ndotnet_analyzer_diagnostic.severity = none\n", 2, "bulk and category")]
    [InlineData("is_global = true\n", 1, "set by the gate")]
    [InlineData(Reason + "\ndotnet_diagnostic.ZZ9999.severity = none\n", 2, "has no line in the kinds file")]
    [InlineData("dotnet_code_quality.CA1062.null_check_validation_methods = M\n", 1, "not on the profile option list")]
    [InlineData("dotnet_diagnostic.IDE0008.severity = none\n", 1, "has no # reason")]
    [InlineData("# a\rdotnet_diagnostic.CA2100.severity = none\n", 1, "U+000D")]
    public async Task ALoosenedOrMalformedProfile_IsRefusedNamingTheFileAndTheLineAsync(string globalConfig, int line, string detail)
    {
        WriteFeed(Manifest(ProfileManifestVersion.MinimumPolicyVersion), globalConfig);

        ToolProblem problem = await RefusedAsync();

        Assert.StartsWith(Path.Combine(PackageDir, "profile.globalconfig") + ":" + line.ToString(CultureInfo.InvariantCulture) + ": ", problem.Message, StringComparison.Ordinal);
        Assert.Contains(detail, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryRefusedLine_IsItsOwnProblemAsync()
    {
        WriteFeed(Manifest(ProfileManifestVersion.MinimumPolicyVersion), "is_global = true\n" + ValidConfig + "global_level = 1\n");

        (ProfilePackageFiles? files, List<ToolProblem> problems) = await RunAsync();

        Assert.Null(files);
        Assert.Equal(2, problems.Count);
        Assert.All(problems, p => Assert.Equal(ProfileProblemIds.Profile, p.Id));
    }

    [Fact]
    public async Task ATooNewPolicyVersion_SaysUpdateTheToolAsync()
    {
        WriteFeed(Manifest("99.0.0"), ValidConfig);

        ToolProblem problem = await RefusedAsync();

        Assert.StartsWith(Path.Combine(PackageDir, "sy11a-profile.json") + ": ", problem.Message, StringComparison.Ordinal);
        Assert.Contains("update sy11a-lint", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATooOldPolicyVersion_SaysRegenerateAsync()
    {
        WriteFeed(Manifest("0.0.1"), ValidConfig);

        ToolProblem problem = await RefusedAsync();

        Assert.Contains("regenerate the profile from a census", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2,\"policyVersion\":\"0.26.0\"}", "schemaVersion must be 1")]
    [InlineData("{\"schemaVersion\":1,\"policyVersion\":\"0.26.0\",\"build\":\"x\"}", "unknown key 'build'")]
    [InlineData("not json", "is not valid JSON")]
    public async Task AnInvalidManifest_IsRefusedNamingTheManifestAsync(string manifest, string detail)
    {
        WriteFeed(manifest, ValidConfig);

        ToolProblem problem = await RefusedAsync();

        Assert.StartsWith(Path.Combine(PackageDir, "sy11a-profile.json") + ": ", problem.Message, StringComparison.Ordinal);
        Assert.Contains(detail, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sy11a-profile.json")]
    [InlineData("profile.globalconfig")]
    public async Task AMissingFile_IsRefusedNamingItAsync(string fileName)
    {
        File.Delete(Path.Combine(_feed, fileName));

        ToolProblem problem = await RefusedAsync();

        Assert.Equal(fileName + ": file is missing from the restored profile package", problem.Message);
    }

    [Theory]
    [InlineData("sy11a-profile.json")]
    [InlineData("profile.globalconfig")]
    public async Task ADirectoryInPlaceOfAFile_IsRefusedNamingItAsync(string fileName)
    {
        File.Delete(Path.Combine(_feed, fileName));
        _ = Directory.CreateDirectory(Path.Combine(_feed, fileName));

        ToolProblem problem = await RefusedAsync();

        Assert.Equal(fileName + ": not a regular file (directory)", problem.Message);
    }

    // A link to a directory is named a symbolic link, not a directory (Directory.Exists follows the link).
    [Theory]
    [InlineData("sy11a-profile.json")]
    [InlineData("profile.globalconfig")]
    public async Task ASymbolicLinkToADirectory_IsRefusedAsASymbolicLinkAsync(string fileName)
    {
        string target = Directory.CreateDirectory(Path.Combine(_layout.Base, "elsewhere-" + fileName)).FullName;
        File.Delete(Path.Combine(_feed, fileName));
        _ = Directory.CreateSymbolicLink(Path.Combine(_feed, fileName), target);

        ToolProblem problem = await RefusedAsync();

        Assert.Equal(fileName + ": not a regular file (symbolic link)", problem.Message);
    }

    [Fact]
    public async Task InvalidUtf8_IsRefusedAsync()
    {
        await File.WriteAllBytesAsync(Path.Combine(_feed, "profile.globalconfig"), [(byte)'#', (byte)' ', 0xC3, 0x28, (byte)'\n'], TestContext.Current.CancellationToken);

        ToolProblem problem = await RefusedAsync();

        Assert.StartsWith("profile.globalconfig: invalid UTF-8", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileLargerThanOneMebibyte_IsRefusedAsync()
    {
        WriteFeed(Manifest(ProfileManifestVersion.MinimumPolicyVersion), "#" + new string('x', 1024 * 1024) + "\n");

        ToolProblem problem = await RefusedAsync();

        Assert.Equal("profile.globalconfig: file is larger than 1 MiB", problem.Message);
    }

    [Fact]
    public async Task ASymbolicLink_IsRefusedAsync()
    {
        string target = Path.Combine(_layout.Base, "elsewhere.globalconfig");
        await File.WriteAllTextAsync(target, ValidConfig, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(_feed, "profile.globalconfig"));
        _ = File.CreateSymbolicLink(Path.Combine(_feed, "profile.globalconfig"), target);

        ToolProblem problem = await RefusedAsync();

        Assert.Equal("profile.globalconfig: not a regular file (symbolic link)", problem.Message);
    }

    [Fact]
    public async Task AnUnreadablePolicyGlobalConfig_IsRefusedAsync()
    {
        File.Delete(_policyPath);

        ToolProblem problem = await RefusedAsync();

        Assert.Equal("cannot read the policy globalconfig", problem.Message);
    }

    [Fact]
    public async Task TheCheckedText_IsWhatTheRestoreDelivered_NotWhatTheFolderHoldsLaterAsync()
    {
        (ProfilePackageFiles? files, _) = await RunAsync();
        await File.WriteAllTextAsync(Path.Combine(PackageDir, "profile.globalconfig"), Reason + "\ndotnet_diagnostic.CA2100.severity = none\n", TestContext.Current.CancellationToken);

        Assert.Equal(ValidConfig, files!.GlobalConfigText);
    }

    // ---- ProfileOverlayStep ----

    private async Task<ProfileOverlayOutcome> PrepareAsync(WorkspaceProfile? profile)
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        await File.WriteAllTextAsync(sy11a.BuildTransitiveFiles[2], PolicyConfig, TestContext.Current.CancellationToken);

        return await ProfileOverlayStep.PrepareAsync(
            profile, _layout.Resolution, _layout.TempRoot, _dotnet, ProfileManifestVersion.MinimumPolicyVersion, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task OverlayStep_WithoutAProfile_DoesNothingAsync()
    {
        ProfileOverlayOutcome outcome = await PrepareAsync(profile: null);

        Assert.Null(outcome.Path);
        Assert.Null(outcome.Hash);
        Assert.Empty(outcome.Problems);
        Assert.Null(outcome.Severities);
        Assert.False(Directory.Exists(PackagesRoot));
        Assert.False(Restored);
    }

    // A profile named like a closure package would share its <id lower>/<version> folder and its feed mapping; the
    // comparison ignores case, the way NuGet ids do.
    [Theory]
    [InlineData(InjectLayout.Sy11aId)]
    [InlineData("SY11A.Analyzers")]
    public async Task OverlayStep_AProfileIdThatIsAPolicyPackageId_IsRefusedWithoutARestoreAsync(string id)
    {
        ProfileOverlayOutcome outcome = await PrepareAsync(new WorkspaceProfile(id, Version));

        ToolProblem problem = Assert.Single(outcome.Problems);
        Assert.Equal(ProfileProblemIds.Profile, problem.Id);
        Assert.Equal("profile id " + id + " is a policy package id; name the profile package something else", problem.Message);
        Assert.Null(outcome.Path);
        Assert.Null(outcome.Hash);
        Assert.False(Restored);
    }

    [Fact]
    public async Task OverlayStep_AnOverlayThatCannotBeWritten_IsAProfileProblemAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_fakeDirectory, "restore-plants-overlay-dir"), string.Empty, TestContext.Current.CancellationToken);

        ProfileOverlayOutcome outcome = await PrepareAsync(_profile);

        ToolProblem problem = Assert.Single(outcome.Problems);
        Assert.Equal(ProfileProblemIds.Profile, problem.Id);
        Assert.StartsWith("could not write the profile overlay: ", problem.Message, StringComparison.Ordinal);
        Assert.Null(outcome.Path);
        Assert.Null(outcome.Hash);
        Assert.Null(outcome.Severities);
        Assert.True(Directory.Exists(Path.Combine(_layout.TempRoot, "profile", ProfileOverlayWriter.OverlayFileName)));
    }

    [Fact]
    public async Task OverlayStep_AValidProfile_WritesTheDemotedOverlayAndReturnsTheOriginalSeveritiesAsync()
    {
        WriteFeed(Manifest(ProfileManifestVersion.MinimumPolicyVersion), ValidConfig + Reason + "\ndotnet_diagnostic.IDE0011.severity = error\n");

        ProfileOverlayOutcome outcome = await PrepareAsync(_profile);

        Assert.Empty(outcome.Problems);
        Assert.Equal(Path.Combine(_layout.TempRoot, "profile", "sy11a.profile.globalconfig"), outcome.Path);
        byte[] bytes = await File.ReadAllBytesAsync(outcome.Path!, TestContext.Current.CancellationToken);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), outcome.Hash);
        string overlay = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("is_global = true\nglobal_level = 150\n", overlay, StringComparison.Ordinal);
        Assert.Contains("dotnet_diagnostic.IDE0011.severity = warning", overlay, StringComparison.Ordinal);
        Assert.Contains("dotnet_diagnostic.IDE0008.severity = none", overlay, StringComparison.Ordinal);
        Assert.Equal("error", outcome.Severities!["IDE0011"]);
        Assert.Equal("none", outcome.Severities["IDE0008"]);
    }

    [Fact]
    public async Task OverlayStep_ARefusedProfile_WritesNoOverlayAsync()
    {
        WriteFeed(Manifest(ProfileManifestVersion.MinimumPolicyVersion), Reason + "\ndotnet_diagnostic.CA2100.severity = none\n");

        ProfileOverlayOutcome outcome = await PrepareAsync(_profile);

        Assert.Equal(ProfileProblemIds.Profile, Assert.Single(outcome.Problems).Id);
        Assert.Null(outcome.Path);
        Assert.Null(outcome.Hash);
        Assert.False(File.Exists(Path.Combine(_layout.TempRoot, "profile", "sy11a.profile.globalconfig")));
    }

    private static string[] Patterns(XElement[] mapped, string key)
    {
        XElement source = Assert.Single(mapped, s => (string)s.Attribute("key")! == key);
        return [.. source.Elements("package").Select(p => (string)p.Attribute("pattern")!)];
    }

    private static void WriteFile(string path, string content)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
