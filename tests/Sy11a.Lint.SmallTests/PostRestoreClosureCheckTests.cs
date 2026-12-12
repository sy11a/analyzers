using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The hash gate between the restore and the sandboxed build (decision 0009): a fake packages folder is checked against a
/// closure parsed from text, so every case below changes one thing in an otherwise exact tree.
/// </summary>
public sealed class PostRestoreClosureCheckTests : IDisposable
{
    private const string SyId = "sy11a.analyzers";
    private const string SyVersion = "1.0.0";
    private const string OtherVersion = "2.0.0";
    private const string GeneratedProps = "buildTransitive/Sy11a.Analyzers.Generated.props";
    private const string TasksDll = "buildTransitive/Sy11a.Analyzers.Tasks.dll";
    private const string TasksDllBytes = "precompiled task dll";
    private const string MetricsDll = "buildTransitive/Sy11a.Metrics.dll";
    private const string MetricsDllBytes = "metrics dll next to the task";
    private const string SyBuildProps = "build/Sy11a.Analyzers.props";
    private const string MezBuildProps = "build/Meziantou.Analyzer.props";
    private const string Xunit = "xunit.analyzers";
    private const string XunitOld = "2.0.0";
    private const string XunitNew = "2.1.0";
    private const string XunitDll = "analyzers/dotnet/cs/xunit.analyzers.dll";
    private const string XunitFixesDll = "analyzers/dotnet/cs/xunit.analyzers.fixes.dll";

    private static readonly string[] _ids =
    [
        SyId,
        "meziantou.analyzer",
        "microsoft.visualstudio.threading.analyzers",
        "roslynator.analyzers",
        "microsoft.codeanalysis.bannedapianalyzers",
    ];

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-closure-").FullName;
    private readonly PolicyClosure _closure;

    public PostRestoreClosureCheckTests()
    {
        // Written once per test: one dll per package, the three buildTransitive files of sy11a.analyzers (the "file" keys),
        // one build/ file of sy11a.analyzers and of meziantou.analyzer (the "msbuild" tag), and the scope-2 trusted pairs
        // xunit.analyzers 2.0.0 (one dll) and 2.1.0 (two dlls) under their "<id>/<version>" keys.
        StringBuilder text = new();
        foreach (string id in _ids)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"package {id} {(id is SyId ? SyVersion : OtherVersion)}\n");
        }

        foreach (string id in _ids)
        {
            string relative = DllRelative(id);
            Write(id, relative, "dll of " + id);
            _ = text.Append(CultureInfo.InvariantCulture, $"dll {id} {relative} {Hash("dll of " + id)}\n");
        }

        Write(SyId, GeneratedProps, "generated props");
        _ = text.Append(CultureInfo.InvariantCulture, $"file {SyId} {GeneratedProps} {Hash("generated props")}\n");

        // #1368 C1: the precompiled Sy11aComputeGeneratedCodeLines ships in buildTransitive next to the targets that load it,
        // and the closure hashes it as one more "file" line.
        WriteListed(text, SyId, TasksDll, TasksDllBytes, "file");
        WriteListed(text, SyId, MetricsDll, MetricsDllBytes, "file");

        WriteListed(text, SyId, SyBuildProps, "sy props", "msbuild");
        WriteListed(text, "meziantou.analyzer", MezBuildProps, "mez props", "msbuild");

        _ = text.Append(CultureInfo.InvariantCulture, $"trusted {Xunit} {XunitOld}\ntrusted {Xunit} {XunitNew}\n");
        WriteTrustedListed(text, XunitOld, XunitDll);
        WriteTrustedListed(text, XunitNew, XunitDll);
        WriteTrustedListed(text, XunitNew, XunitFixesDll);

        using StringReader reader = new(text.ToString());
        _closure = PolicyClosure.Parse(reader, SyVersion)!;
    }

    private void WriteListed(StringBuilder text, string id, string relative, string content, string tag)
    {
        Write(id, relative, content);
        _ = text.Append(CultureInfo.InvariantCulture, $"{tag} {id} {relative} {Hash(content)}\n");
    }

    private void WriteTrustedListed(StringBuilder text, string version, string relative)
    {
        string content = $"{relative} of {Xunit} {version}";
        WriteTrusted(version, relative, content);
        _ = text.Append(CultureInfo.InvariantCulture, $"dll {Xunit}/{version} {relative} {Hash(content)}\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ExactTree_Passes() =>
        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: false));

    [Fact]
    public void IncompleteFolder_WithoutNupkgMetadata_IsOneLineNamingIdAndVersion()
    {
        File.Delete(PathOf("meziantou.analyzer", ".nupkg.metadata"));
        File.Delete(PathOf("meziantou.analyzer", DllRelative("meziantou.analyzer")));
        File.Delete(PathOf("meziantou.analyzer", MezBuildProps));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.StartsWith("1 policy-closure file(s)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("meziantou.analyzer 2.0.0 is incomplete in the packages folder (no .nupkg.metadata)", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(" missing", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IncompleteTrustedFolder_WithoutNupkgMetadata_IsOneLine()
    {
        File.Delete(Path.Combine(_root, Xunit, XunitNew, ".nupkg.metadata"));
        File.Delete(TrustedPathOf(XunitNew, XunitDll));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.StartsWith("1 policy-closure file(s)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("xunit.analyzers 2.1.0 is incomplete in the packages folder", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IncompleteFolder_ThatIsAlsoTampered_StillFailsClosed()
    {
        File.Delete(PathOf("meziantou.analyzer", ".nupkg.metadata"));
        File.WriteAllText(PathOf("meziantou.analyzer", DllRelative("meziantou.analyzer")), "tampered");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("meziantou.analyzer 2.0.0 is incomplete", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompleteFolder_WithMissingFile_KeepsThePerFileLine()
    {
        File.Delete(PathOf("meziantou.analyzer", MezBuildProps));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild meziantou.analyzer 2.0.0 build/Meziantou.Analyzer.props missing", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("incomplete", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingListedFile_IsATrustProblemNamingIt()
    {
        File.Delete(PathOf("meziantou.analyzer", DllRelative("meziantou.analyzer")));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("dll meziantou.analyzer 2.0.0 analyzers/dotnet/cs/meziantou.analyzer.dll missing", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ListedFileWithOtherBytes_IsHashDiffers()
    {
        Write("roslynator.analyzers", DllRelative("roslynator.analyzers"), "swapped");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("dll roslynator.analyzers 2.0.0 analyzers/dotnet/cs/roslynator.analyzers.dll hash differs", problem.Message, StringComparison.Ordinal);
    }

    // #1417, the Opus review's MAJOR: a listed analyzer DLL with a second name outside its package folder, on the same file
    // system - the link a sandbox that reached the packages root writable leaves behind. The bytes are still the listed ones,
    // so the hash alone passes; a later build target writes through the other name under the build's read-only bind of the
    // root. Refused before the hash, naming the file, the count, the package directory and the clear command.
    [Fact]
    public void AListedDllWithASecondNameOutsideItsPackageFolder_IsATrustProblemNamingTheCountAndTheRemedy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hard-link count is read by lstat, Unix only");
        string dll = PathOf("roslynator.analyzers", DllRelative("roslynator.analyzers"));
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: false));
        _ = File.CreateHardLink(Path.Combine(elsewhere, "hl.dll"), dll);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.StartsWith("1 policy-closure file(s)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("dll roslynator.analyzers 2.0.0 analyzers/dotnet/cs/roslynator.analyzers.dll has 2 hard links", problem.Message, StringComparison.Ordinal);
        Assert.Contains("#1417", problem.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_root, "roslynator.analyzers", OtherVersion), problem.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget locals global-packages --clear", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hash differs", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraDllUnderAnalyzers_IsNotInTheEmbeddedSet()
    {
        Write("meziantou.analyzer", "analyzers/dotnet/cs/Evil.dll", "planted");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("dll meziantou.analyzer 2.0.0 analyzers/dotnet/cs/Evil.dll not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraFileUnderBuildTransitive_OfThePackageWithFileKeys_IsNotInTheEmbeddedSet()
    {
        Write(SyId, "buildTransitive/Planted.globalconfig", "is_global = true");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("file sy11a.analyzers 1.0.0 buildTransitive/Planted.globalconfig not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    // #1368 C1: the precompiled task dll MSBuild loads from buildTransitive, and the Sy11a.Metrics.dll MSBuild resolves the
    // task's dependency from next to it, are gated like the policy's other files there: each change below is SY-TRUST naming
    // the dll, and (as for every file of the gate's own package) the in-tree self-policy run skips it.
    [Theory]
    [InlineData(TasksDll, TasksDllBytes, "tampered", "Sy11a.Analyzers.Tasks.dll hash differs")]
    [InlineData(TasksDll, TasksDllBytes, "missing", "Sy11a.Analyzers.Tasks.dll missing")]
    [InlineData(TasksDll, TasksDllBytes, "second dll", "Sy11a.Analyzers.Tasks.Evil.dll not in the embedded set")]
    [InlineData(TasksDll, TasksDllBytes, "symlink with the right bytes", "Sy11a.Analyzers.Tasks.dll is a link")]
    [InlineData(MetricsDll, MetricsDllBytes, "tampered", "Sy11a.Metrics.dll hash differs")]
    [InlineData(MetricsDll, MetricsDllBytes, "missing", "Sy11a.Metrics.dll missing")]
    [InlineData(MetricsDll, MetricsDllBytes, "symlink with the right bytes", "Sy11a.Metrics.dll is a link")]
    public void AChangedTaskOrMetricsDll_IsATrustProblemNamingIt(string relative, string bytes, string change, string expected)
    {
        string file = PathOf(SyId, relative);
        if (change is "tampered")
        {
            File.WriteAllText(file, "tampered " + bytes);
        }
        else if (change is "missing")
        {
            File.Delete(file);
        }
        else if (change is "second dll")
        {
            Write(SyId, "buildTransitive/Sy11a.Analyzers.Tasks.Evil.dll", "planted task dll");
        }
        else
        {
            string target = Path.Combine(_root, "elsewhere-" + Path.GetFileName(file));
            File.WriteAllText(target, bytes);
            File.Delete(file);
            _ = File.CreateSymbolicLink(file, target);
        }

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains($"file {SyId} {SyVersion} buildTransitive/{expected}", problem.Message, StringComparison.Ordinal);
        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: true));
    }

    // #472 (decision 0009): every build*/ folder of every package is scanned, not only the buildTransitive/ of the package with
    // "file" keys. Before, a third-party package's buildTransitive/ was out of scope and this case passed; the planted props
    // file is now MSBuild input the build would import, so it is a mismatch under the "msbuild" tag.
    [Fact]
    public void ExtraFileUnderBuildTransitive_OfAPackageWithoutFileKeys_IsNotInTheEmbeddedSet()
    {
        Write("meziantou.analyzer", "buildTransitive/Other.props", "<Project />");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild meziantou.analyzer 2.0.0 buildTransitive/Other.props not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SwappedBuildFile_OfAThirdPartyPackage_IsHashDiffers()
    {
        Write("meziantou.analyzer", MezBuildProps, "<Project><Evil /></Project>");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("msbuild meziantou.analyzer 2.0.0 build/Meziantou.Analyzer.props hash differs", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SwappedBuildFile_OfTheGateOwnPackage_IsHashDiffers()
    {
        Write(SyId, SyBuildProps, "<Project><Evil /></Project>");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild sy11a.analyzers 1.0.0 build/Sy11a.Analyzers.props hash differs", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingBuildFile_IsATrustProblemNamingIt()
    {
        File.Delete(PathOf("meziantou.analyzer", MezBuildProps));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild meziantou.analyzer 2.0.0 build/Meziantou.Analyzer.props missing", problem.Message, StringComparison.Ordinal);
    }

    // build/, buildMultiTargeting/ and buildCrossTargeting/ are the folders NuGet imports from; every build*/ folder is scanned,
    // so a name the closure never listed (a made-up buildFoo/ too) cannot hold a file that is not in the embedded set.
    [Theory]
    [InlineData("meziantou.analyzer", "build/Planted.targets")]
    [InlineData("meziantou.analyzer", "buildMultiTargeting/Planted.props")]
    [InlineData("meziantou.analyzer", "buildCrossTargeting/Planted.props")]
    [InlineData("meziantou.analyzer", "buildFoo/Planted.props")]
    [InlineData("meziantou.analyzer", "buildMultiTargeting/nested/deeper/Planted.props")]
    [InlineData("roslynator.analyzers", "buildMultiTargeting/Roslynator.Analyzers.props")]
    [InlineData("sy11a.analyzers", "build/Planted.targets")]
    [InlineData("sy11a.analyzers", "buildMultiTargeting/Planted.props")]
    [InlineData("sy11a.analyzers", "buildCrossTargeting/Planted.props")]
    public void PlantedFileInABuildFolder_IsNotInTheEmbeddedSetUnderTheMsbuildTag(string id, string relative)
    {
        Write(id, relative, "<Project />");

        ToolProblem problem = Fails(selfPolicy: false);

        string version = id is SyId ? SyVersion : OtherVersion;
        Assert.Contains($"msbuild {id} {version} {relative} not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    // The folder match is case-insensitive on "build": a differently cased name is still an MSBuild import candidate on a
    // case-insensitive file system.
    [Fact]
    public void PlantedFileInAFolderNamedBuildInOtherCase_IsNotInTheEmbeddedSet()
    {
        Write("meziantou.analyzer", "BuildTransitive/Planted.props", "<Project />");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild meziantou.analyzer 2.0.0 BuildTransitive/Planted.props not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    // Folders that do not start with "build" (tools/, content/) are out of scope.
    [Fact]
    public void PlantedFileOutsideAnalyzersAndBuildFolders_Passes()
    {
        Write("meziantou.analyzer", "tools/Planted.ps1", "x");
        Write("meziantou.analyzer", "lib/Planted.dll", "x");

        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: false));
    }

    // sy11a.analyzers keeps the "file" tag for buildTransitive/ (unchanged by #472); the other build*/ folders are "msbuild".
    [Fact]
    public void PlantedFileInBuildTransitive_OfTheGateOwnPackage_StaysUnderTheFileTag()
    {
        Write(SyId, "buildTransitive/Planted.props", "<Project />");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("file sy11a.analyzers 1.0.0 buildTransitive/Planted.props not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("msbuild sy11a.analyzers 1.0.0 buildTransitive", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedBuildDirectory_IsALinkProblemEvenWithTheRightBytes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string build = PathOf("meziantou.analyzer", "build");
        string real = Path.Combine(_root, "elsewhere");
        Directory.Move(build, real);
        _ = Directory.CreateSymbolicLink(build, real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild meziantou.analyzer 2.0.0 build/Meziantou.Analyzer.props is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedBuildMultiTargetingDirectoryHoldingAFile_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string real = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(real, "Planted.props"), "<Project />");
        _ = Directory.CreateSymbolicLink(PathOf("roslynator.analyzers", "buildMultiTargeting"), real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild roslynator.analyzers 2.0.0 buildMultiTargeting/Planted.props is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedDirectoryBelowBuild_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string real = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        _ = Directory.CreateSymbolicLink(PathOf("meziantou.analyzer", "build/linked"), real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild meziantou.analyzer 2.0.0 build/linked is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedBuildFile_IsALinkProblemEvenWithTheRightBytes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string file = PathOf(SyId, SyBuildProps);
        string target = Path.Combine(_root, "same-bytes.props");
        File.Move(file, target);
        _ = File.CreateSymbolicLink(file, target);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("msbuild sy11a.analyzers 1.0.0 build/Sy11a.Analyzers.props is a link", problem.Message, StringComparison.Ordinal);
    }

    // Under --self-policy the gate's own package comes from the in-tree build, so its build/ is skipped with the rest of it.
    [Fact]
    public void SelfPolicy_SkipsTheBuildFolderOfTheGateOwnPackageOnly()
    {
        Write(SyId, SyBuildProps, "in-tree props");
        Write(SyId, "build/Extra.targets", "in-tree");

        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: true));

        Write("meziantou.analyzer", MezBuildProps, "swapped");
        ToolProblem problem = Assert.IsType<ToolProblem>(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: true));
        Assert.Contains("meziantou.analyzer", problem.Message, StringComparison.Ordinal);
    }

    // Scope-2 trusted pairs (decision 0009, #472): each (id, version) directory is checked against its own "<id>/<version>" keys.
    [Fact]
    public void TrustedPair_WithTheListedBytes_Passes() =>
        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: false));

    [Fact]
    public void SwappedDllInATrustedPair_IsHashDiffersNamingThePairAndThePath()
    {
        WriteTrusted(XunitNew, XunitDll, "swapped");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("xunit.analyzers/2.1.0", problem.Message, StringComparison.Ordinal);
        Assert.Contains("analyzers/dotnet/cs/xunit.analyzers.dll hash differs", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("xunit.analyzers/2.0.0", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingDllInATrustedPair_IsATrustProblem()
    {
        File.Delete(TrustedPathOf(XunitOld, XunitDll));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("xunit.analyzers/2.0.0", problem.Message, StringComparison.Ordinal);
        Assert.Contains("analyzers/dotnet/cs/xunit.analyzers.dll missing", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraDllInATrustedPair_IsNotInTheEmbeddedSet()
    {
        WriteTrusted(XunitOld, "analyzers/dotnet/cs/Evil.dll", "planted");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("analyzers/dotnet/cs/Evil.dll not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.Contains("xunit.analyzers/2.0.0", problem.Message, StringComparison.Ordinal);
    }

    // The entries of 2.1.0 are not entries of 2.0.0: a file listed only under one version's key is unlisted in the other.
    [Fact]
    public void DllListedOnlyForTheOtherVersionOfATrustedId_IsNotInTheEmbeddedSet()
    {
        WriteTrusted(XunitOld, XunitFixesDll, "copied from the other version");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("xunit.analyzers/2.0.0", problem.Message, StringComparison.Ordinal);
        Assert.Contains("analyzers/dotnet/cs/xunit.analyzers.fixes.dll not in the embedded set", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraFileInABuildFolderOfATrustedPair_IsNotInTheEmbeddedSet()
    {
        WriteTrusted(XunitNew, "buildTransitive/Planted.props", "<Project />");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("buildTransitive/Planted.props not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.Contains("msbuild", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TrustedPairWhoseDirectoryDoesNotExist_IsSkipped()
    {
        Directory.Delete(Path.Combine(_root, Xunit, XunitNew), recursive: true);

        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: false));
    }

    // The trusted pairs are third-party, so --self-policy (which skips only the gate's own package) still checks them.
    [Fact]
    public void SelfPolicy_StillChecksTheTrustedPairs()
    {
        WriteTrusted(XunitOld, XunitDll, "swapped");

        ToolProblem problem = Assert.IsType<ToolProblem>(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: true));

        Assert.Contains("xunit.analyzers/2.0.0", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedTrustedPairDirectory_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string package = Path.Combine(_root, Xunit, XunitNew);
        string real = Path.Combine(_root, "elsewhere");
        Directory.Move(package, real);
        _ = Directory.CreateSymbolicLink(package, real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("xunit.analyzers 2.1.0 package directory is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedDllInATrustedPair_IsALinkProblemEvenWithTheRightBytes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string dll = TrustedPathOf(XunitNew, XunitDll);
        string target = Path.Combine(_root, "same-bytes.dll");
        File.Move(dll, target);
        _ = File.CreateSymbolicLink(dll, target);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("analyzers/dotnet/cs/xunit.analyzers.dll is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedPackageDirectory_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string real = Path.Combine(_root, "elsewhere");
        string package = Path.Combine(_root, "meziantou.analyzer", OtherVersion);
        Directory.Move(package, real);
        _ = Directory.CreateSymbolicLink(package, real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("meziantou.analyzer 2.0.0 package directory is a link", problem.Message, StringComparison.Ordinal);
    }

    // The link points at the very bytes the closure lists, so a hash check alone would pass it.
    [Fact]
    public void SymlinkedAnalyzerFile_IsALinkProblemEvenWithTheRightBytes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string dllPath = PathOf("microsoft.visualstudio.threading.analyzers", DllRelative("microsoft.visualstudio.threading.analyzers"));
        string target = Path.Combine(_root, "same-bytes.dll");
        File.Move(dllPath, target);
        _ = File.CreateSymbolicLink(dllPath, target);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("dll microsoft.visualstudio.threading.analyzers 2.0.0 analyzers/dotnet/cs/microsoft.visualstudio.threading.analyzers.dll is a link", problem.Message, StringComparison.Ordinal);
    }

    // Link rule: any symlink BELOW the packages root on the path of a checked directory or file is refused. The id
    // directory, the analyzers/ subdirectory and the listed file itself are each such a link; the root may be one.
    [Fact]
    public void SymlinkedIdDirectory_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string id = Path.Combine(_root, "meziantou.analyzer");
        string real = Path.Combine(_root, "elsewhere");
        Directory.Move(id, real);
        _ = Directory.CreateSymbolicLink(id, real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("is a link", problem.Message, StringComparison.Ordinal);
        Assert.Contains("meziantou.analyzer", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedAnalyzersSubdirectory_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string analyzers = Path.Combine(_root, "roslynator.analyzers", OtherVersion, "analyzers");
        string real = Path.Combine(_root, "elsewhere");
        Directory.Move(analyzers, real);
        _ = Directory.CreateSymbolicLink(analyzers, real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("is a link", problem.Message, StringComparison.Ordinal);
        Assert.Contains("roslynator.analyzers", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedListedBuildTransitiveFile_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string file = PathOf(SyId, GeneratedProps);
        string target = Path.Combine(_root, "same-bytes.props");
        File.Move(file, target);
        _ = File.CreateSymbolicLink(file, target);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("is a link", problem.Message, StringComparison.Ordinal);
        Assert.Contains("Sy11a.Analyzers.Generated.props", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedPackagesRoot_StillPasses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string linkedRoot = Path.Combine(Directory.CreateTempSubdirectory("sy11a-closure-link-").FullName, "packages");
        _ = Directory.CreateSymbolicLink(linkedRoot, _root);
        try
        {
            Assert.Null(PostRestoreClosureCheck.Verify(_closure, linkedRoot, selfPolicy: false));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(linkedRoot)!, recursive: true);
        }
    }

    // Parser differential: the link's target string passes through another link plus "..", so it resolves back to the
    // expected path lexically (hop/.. cancels) but not on disk (hop leads elsewhere). A string compare of the resolved
    // target with the expected path would accept it; the per-component link walk does not.
    [Fact]
    public void AnalyzersLinkWhoseTargetGoesThroughALinkAndDotDot_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string package = Path.Combine(_root, "meziantou.analyzer", OtherVersion);
        string analyzers = Path.Combine(package, "analyzers");
        string lexicalTarget = Path.Combine(package, "real-analyzers");
        Directory.Move(analyzers, lexicalTarget);
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "deep", "nested")).FullName;
        string hop = Path.Combine(_root, "hop");
        _ = Directory.CreateSymbolicLink(hop, elsewhere);
        _ = Directory.CreateSymbolicLink(analyzers, Path.Combine(hop, "..", "meziantou.analyzer", OtherVersion, "real-analyzers"));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("meziantou.analyzer", problem.Message, StringComparison.Ordinal);
        Assert.Contains("is a link", problem.Message, StringComparison.Ordinal);
    }

    // The simpler shape a resolved-target compare would also have passed: a relative link to a sibling folder that
    // holds exactly the listed bytes.
    [Fact]
    public void AnalyzersLinkWithARelativeTargetToASiblingFolder_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string package = Path.Combine(_root, "roslynator.analyzers", OtherVersion);
        string analyzers = Path.Combine(package, "analyzers");
        Directory.Move(analyzers, Path.Combine(package, "real-analyzers"));
        _ = Directory.CreateSymbolicLink(analyzers, "real-analyzers");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("roslynator.analyzers", problem.Message, StringComparison.Ordinal);
        Assert.Contains("is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DanglingSymlinkUnderAnalyzers_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string dangling = PathOf("meziantou.analyzer", "analyzers/dotnet/cs/Dangling.dll");
        _ = File.CreateSymbolicLink(dangling, Path.Combine(_root, "does-not-exist.dll"));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("dll meziantou.analyzer 2.0.0 analyzers/dotnet/cs/Dangling.dll is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DanglingSymlinkInPlaceOfAListedFile_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string dllPath = PathOf("roslynator.analyzers", DllRelative("roslynator.analyzers"));
        File.Delete(dllPath);
        _ = File.CreateSymbolicLink(dllPath, Path.Combine(_root, "does-not-exist.dll"));

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("dll roslynator.analyzers 2.0.0 analyzers/dotnet/cs/roslynator.analyzers.dll is a link", problem.Message, StringComparison.Ordinal);
    }

    // A name with a literal backslash is one file on Linux, but the closure keys use '/' only: it would be read as a
    // nested path after a Replace('\\', '/'), so it fails closed instead.
    // Production commit 5ca6e4d: the unlisted-file scan also enumerates directories. A linked directory below the scan root
    // is reported like a linked file, even when it points at an empty folder (so no file behind it is found by the file scan).
    [Fact]
    public void SymlinkedDirectoryBelowAnalyzers_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string real = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        _ = Directory.CreateSymbolicLink(PathOf("meziantou.analyzer", "analyzers/dotnet/linked"), real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("dll meziantou.analyzer 2.0.0 analyzers/dotnet/linked is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkedDirectoryBelowBuildTransitive_IsALinkProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs symbolic links, which an unprivileged Windows account cannot create.");

        string real = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        _ = Directory.CreateSymbolicLink(PathOf(SyId, "buildTransitive/linked"), real);

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("file sy11a.analyzers 1.0.0 buildTransitive/linked is a link", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FileWithABackslashInItsNameUnderAnalyzers_IsABackslashProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A backslash is a path separator on Windows, not part of a name.");

        string planted = Path.Combine(PathOf("meziantou.analyzer", "analyzers"), "dotnet\\cs\\x.dll");
        File.WriteAllText(planted, "planted");

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("meziantou.analyzer 2.0.0", problem.Message, StringComparison.Ordinal);
        Assert.Contains("has a backslash in a name", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageDirectoryThatDoesNotExist_IsSkipped()
    {
        Directory.Delete(Path.Combine(_root, "roslynator.analyzers"), recursive: true);

        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: false));
    }

    [Fact]
    public void TamperedGateOwnPackage_IsSkippedUnderSelfPolicyOnly()
    {
        Write(SyId, DllRelative(SyId), "the in-tree build");
        Write(SyId, "analyzers/dotnet/cs/Extra.dll", "also in-tree");

        Assert.Null(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: true));
        Assert.Equal("SY-TRUST", Fails(selfPolicy: false).Id);
    }

    [Fact]
    public void SelfPolicy_StillChecksTheOtherPackages()
    {
        Write("meziantou.analyzer", DllRelative("meziantou.analyzer"), "swapped");

        ToolProblem problem = Assert.IsType<ToolProblem>(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy: true));

        Assert.Contains("meziantou.analyzer", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SeveralMismatches_AreCountedAndOnlyTheFirstFiveListed()
    {
        for (int i = 0; i < 7; i++)
        {
            Write("meziantou.analyzer", $"analyzers/dotnet/cs/Extra{i.ToString(CultureInfo.InvariantCulture)}.dll", "planted");
        }

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.StartsWith("7 policy-closure file(s) do not match the embedded closure: ", problem.Message, StringComparison.Ordinal);
        Assert.Equal(5, problem.Message.Split("not in the embedded set").Length - 1);
    }

    [Fact]
    public void SeveralMismatches_ListTheFirstFiveInOrdinalOrderAndCountTheRest()
    {
        // Written in reverse so the listing order cannot be the creation order.
        for (int i = 6; i >= 0; i--)
        {
            Write("meziantou.analyzer", $"analyzers/dotnet/cs/Extra{i.ToString(CultureInfo.InvariantCulture)}.dll", "planted");
        }

        ToolProblem problem = Fails(selfPolicy: false);

        string firstFive = string.Join("; ", Enumerable.Range(0, 5).Select(i => $"dll meziantou.analyzer 2.0.0 analyzers/dotnet/cs/Extra{i.ToString(CultureInfo.InvariantCulture)}.dll not in the embedded set"));
        Assert.Contains(firstFive + " (+2 more) (checked after the restore", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Extra5.dll", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Extra6.dll", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExactlyFiveMismatches_HaveNoMoreSuffix()
    {
        for (int i = 0; i < 5; i++)
        {
            Write("meziantou.analyzer", $"analyzers/dotnet/cs/Extra{i.ToString(CultureInfo.InvariantCulture)}.dll", "planted");
        }

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.StartsWith("5 policy-closure file(s) do not match", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("more)", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SixMismatches_HaveAPlusOneMoreSuffix()
    {
        for (int i = 0; i < 6; i++)
        {
            Write("meziantou.analyzer", $"analyzers/dotnet/cs/Extra{i.ToString(CultureInfo.InvariantCulture)}.dll", "planted");
        }

        ToolProblem problem = Fails(selfPolicy: false);

        Assert.Contains("(+1 more)", problem.Message, StringComparison.Ordinal);
    }

    // The list is sorted, so the same tree always gives the same message whatever order the packages were visited in: "dll" sorts
    // before "msbuild", and within a tag the id decides.
    [Fact]
    public void MismatchesAcrossPackagesAndTags_AreListedSortedNotInVisitOrder()
    {
        Write("roslynator.analyzers", "analyzers/dotnet/cs/Zed.dll", "planted");
        Write("meziantou.analyzer", "build/Planted.props", "<Project />");
        Write("meziantou.analyzer", "analyzers/dotnet/cs/Alpha.dll", "planted");
        WriteTrusted(XunitNew, "analyzers/dotnet/cs/Evil.dll", "planted");

        string message = Fails(selfPolicy: false).Message;

        int[] positions =
        [
            message.IndexOf("dll meziantou.analyzer 2.0.0 analyzers/dotnet/cs/Alpha.dll", StringComparison.Ordinal),
            message.IndexOf("dll roslynator.analyzers 2.0.0 analyzers/dotnet/cs/Zed.dll", StringComparison.Ordinal),
            message.IndexOf("dll xunit.analyzers/2.1.0", StringComparison.Ordinal),
            message.IndexOf("msbuild meziantou.analyzer 2.0.0 build/Planted.props", StringComparison.Ordinal),
        ];
        Assert.All(positions, position => Assert.True(position >= 0, message));
        Assert.Equal(positions.Order(), positions);
    }

    private ToolProblem Fails(bool selfPolicy)
        => Assert.IsType<ToolProblem>(PostRestoreClosureCheck.Verify(_closure, _root, selfPolicy));

    private static string DllRelative(string id) => $"analyzers/dotnet/cs/{id}.dll";

    private string PathOf(string id, string relative)
        => Path.Combine(_root, id, id is SyId ? SyVersion : OtherVersion, relative.Replace('/', Path.DirectorySeparatorChar));

    private string TrustedPathOf(string version, string relative)
        => Path.Combine(_root, Xunit, version, relative.Replace('/', Path.DirectorySeparatorChar));

    private void WriteTrusted(string version, string relative, string content)
    {
        string path = TrustedPathOf(version, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.WriteAllText(Path.Combine(_root, Xunit, version, ".nupkg.metadata"), "{}");
    }

    private void Write(string id, string relative, string content)
    {
        string path = PathOf(id, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.WriteAllText(Path.Combine(_root, id, id is SyId ? SyVersion : OtherVersion, ".nupkg.metadata"), "{}");
    }

    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
